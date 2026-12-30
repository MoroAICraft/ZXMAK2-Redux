using System;
using System.Diagnostics;
using System.Threading;

namespace ZXMAK2.Host.Services
{
    /// <summary>
    /// Cumulative counters. Durations ending in Ticks use Stopwatch.Frequency,
    /// not CPU tacts or DateTime ticks. Timings may overlap (for example mixer
    /// time is included in sound push time), so they must not all be summed.
    /// </summary>
    public enum DiagnosticMetric
    {
        Frames,
        GuestWorkTicks,
        InputTicks,
        VideoPushTicks,
        TimeWaitTicks,
        SoundPushTicks,
        MixerTicks,
        SoundWaitTicks,
        SoundWaitTimeouts,
        SoundFramesQueued,
        SoundFramesConsumed,
        SoundUnderruns,
        SoundUnsafeSkips,
        SoundPoolDrops,
        SoundUnavailable,
        SoundNotifications,
        SoundNotificationTimeouts,
        SoundWriteTicks,
        SoundFailures,
        SoundRecoveries,
        FrameRefreshes,
        GuestOver20Ms,
        VideoPresents,
        VideoNewImages,
        VideoQueueDrops,
        VideoSyncTimeouts,
        VideoFallbackFrames,
    }

    /// <summary>Capture-wide minimum, maximum and latest observed values.</summary>
    public enum DiagnosticGauge
    {
        QueueDepth,
        NativeLeadBytes,
        SampleRate,
        RingBytes,
        SyncSource,
        GuestFrameTicks,
        GuestClockMultiplier,
        GuestWorkMicroseconds,
        PcmPublishGapMicroseconds,
        VideoRefreshHz,
        VideoPresentGapMicroseconds,
    }

    /// <summary>
    /// Optional diagnostic collection; no file access, timers or worker threads.
    /// The normal hot path reads Current once and does nothing when it is null.
    /// </summary>
    public static class AudioDiagnostics
    {
        public const int MetricCount = (int)DiagnosticMetric.VideoFallbackFrames + 1;
        public const int GaugeCount = (int)DiagnosticGauge.VideoPresentGapMicroseconds + 1;

        // Object permits Thread.VolatileRead on .NET 4.0 without a locked
        // CompareExchange on every off-state read or a volatile/ref warning.
        private static object _current;

        public static DiagnosticCapture Current
        {
            get { return (DiagnosticCapture)Thread.VolatileRead(ref _current); }
        }

        public static DiagnosticCapture Begin()
        {
            var capture = new DiagnosticCapture();
            if (Interlocked.CompareExchange(ref _current, capture, null) != null)
            {
                throw new InvalidOperationException("An audio diagnostic capture is already active.");
            }
            return capture;
        }

        /// <summary>
        /// Stops only the supplied current capture. Never waits for the guest
        /// or sound thread; an arithmetic update already in flight may finish
        /// just after this boundary. It cannot affect a subsequently begun
        /// capture because all counters belong to their own capture instance.
        /// </summary>
        public static void End(DiagnosticCapture capture)
        {
            if (capture != null &&
                ReferenceEquals(Interlocked.CompareExchange(ref _current, null, capture), capture))
            {
                capture.Close();
            }
        }
    }

    public sealed class DiagnosticCapture
    {
        private readonly long[] _metrics = new long[AudioDiagnostics.MetricCount];
        private readonly long[] _gaugeMin = new long[AudioDiagnostics.GaugeCount];
        private readonly long[] _gaugeMax = new long[AudioDiagnostics.GaugeCount];
        private readonly long[] _gaugeLast = new long[AudioDiagnostics.GaugeCount];
        private readonly int[] _gaugeObserved = new int[AudioDiagnostics.GaugeCount];
        private readonly long _startedTimestamp;
        private long _stoppedTimestamp;
        private int _closed;
        // Capture-wide, bounded 0.5-ms buckets; final bucket means >=64 ms.
        // The producer records once per frame, never per CPU/chip instruction.
        private readonly DurationCounter _workDuration = new DurationCounter();
        private readonly DurationCounter _publishDuration = new DurationCounter();
        // Only the VM/PCM producer accesses this field, never the sampler.
        private long _lastPublish;
        private long _lastVideoPresent;

        private sealed class DurationCounter
        {
            // 32-bit atomics avoid unaligned 64-bit array atomics in the x86
            // runtime. Saturate counts/long pauses instead of wrapping.
            private readonly int[] _buckets = new int[129];
            private int _minimum = int.MaxValue, _maximum = -1, _latest = -1;
            public void Record(long ticks)
            {
                double seconds = ticks / (double)Stopwatch.Frequency;
                int bucket = seconds >= 0.064 ? 128 : (int)(seconds * 2000);
                int count = Thread.VolatileRead(ref _buckets[bucket]);
                while (count != int.MaxValue)
                {
                    int old = Interlocked.CompareExchange(ref _buckets[bucket], count + 1, count);
                    if (old == count) break;
                    count = old;
                }
                int value = seconds >= int.MaxValue / 1000000.0 ? int.MaxValue : (int)(seconds * 1000000);
                int previous = Thread.VolatileRead(ref _minimum);
                while (value < previous)
                {
                    int old = Interlocked.CompareExchange(ref _minimum, value, previous);
                    if (old == previous) break;
                    previous = old;
                }
                previous = Thread.VolatileRead(ref _maximum);
                while (value > previous)
                {
                    int old = Interlocked.CompareExchange(ref _maximum, value, previous);
                    if (old == previous) break;
                    previous = old;
                }
                Thread.VolatileWrite(ref _latest, value);
            }
            public long[] Snapshot(int index, long[] min, long[] max, long[] last, bool[] observed)
            {
                int latest = Thread.VolatileRead(ref _latest);
                observed[index] = latest >= 0;
                min[index] = Thread.VolatileRead(ref _minimum);
                max[index] = Thread.VolatileRead(ref _maximum);
                last[index] = latest;
                var counts = new long[_buckets.Length];
                for (int i = 0; i < counts.Length; i++) counts[i] = Thread.VolatileRead(ref _buckets[i]);
                return counts;
            }
        }

        internal DiagnosticCapture()
        {
            for (var i = 0; i < _gaugeMin.Length; i++)
            {
                _gaugeMin[i] = long.MaxValue;
                _gaugeMax[i] = long.MinValue;
            }
            _startedTimestamp = Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// Adds a nonnegative cumulative count/duration. Invalid indices and
        /// negative measurements are ignored rather than throwing from the
        /// emulation or audio thread. All 64-bit accesses are atomic on x86.
        /// </summary>
        public void Add(DiagnosticMetric metric, long value = 1)
        {
            var index = (int)metric;
            if ((uint)index >= (uint)_metrics.Length || value <= 0 ||
                Thread.VolatileRead(ref _closed) != 0)
            {
                return;
            }
            Interlocked.Add(ref _metrics[index], value);
        }

        public void Observe(DiagnosticGauge gauge, long value)
        {
            var index = (int)gauge;
            if ((uint)index >= (uint)_gaugeMin.Length ||
                Thread.VolatileRead(ref _closed) != 0)
            {
                return;
            }

            var previous = Interlocked.Read(ref _gaugeMin[index]);
            while (value < previous)
            {
                var actual = Interlocked.CompareExchange(ref _gaugeMin[index], value, previous);
                if (actual == previous) break;
                previous = actual;
            }
            previous = Interlocked.Read(ref _gaugeMax[index]);
            while (value > previous)
            {
                var actual = Interlocked.CompareExchange(ref _gaugeMax[index], value, previous);
                if (actual == previous) break;
                previous = actual;
            }
            Interlocked.Exchange(ref _gaugeLast[index], value);
            Thread.VolatileWrite(ref _gaugeObserved[index], 1);
        }

        private void Duration(DurationCounter duration, long ticks)
        {
            if (ticks < 0 || Thread.VolatileRead(ref _closed) != 0) return;
            duration.Record(ticks);
        }

        public void RecordGuestWork(long ticks)
        {
            Add(DiagnosticMetric.GuestWorkTicks, ticks);
            if (ticks > Stopwatch.Frequency / 50) Add(DiagnosticMetric.GuestOver20Ms);
            Duration(_workDuration, ticks);
        }

        /// <summary>Called only by the single VM/PCM producer, never the output worker.</summary>
        public void RecordPcmPublication()
        {
            if (Thread.VolatileRead(ref _closed) != 0) return;
            long now = Stopwatch.GetTimestamp();
            long previous = _lastPublish;
            _lastPublish = now;
            if (previous != 0)
                Duration(_publishDuration, now - previous);
        }

        // Each capture owns its first timestamp. Time before the recording
        // or in a previous session is not a gap between two presentations.
        public void RecordPresentation(long timestamp, int refreshHz, bool newImage)
        {
            if (Thread.VolatileRead(ref _closed) != 0) return;
            Add(DiagnosticMetric.VideoPresents);
            if (newImage) Add(DiagnosticMetric.VideoNewImages);
            Observe(DiagnosticGauge.VideoRefreshHz, refreshHz);
            long previous = Interlocked.Exchange(ref _lastVideoPresent, timestamp);
            if (previous != 0 && timestamp >= previous)
                Observe(DiagnosticGauge.VideoPresentGapMicroseconds,
                    (long)((timestamp - previous) * (1000000.0 / Stopwatch.Frequency)));
        }

        internal void Close()
        {
            Interlocked.Exchange(ref _closed, 1);
            Interlocked.CompareExchange(ref _stoppedTimestamp, Stopwatch.GetTimestamp(), 0);
        }

        /// <summary>
        /// Allocates a detached snapshot for a slow sampler (normally 1 Hz).
        /// Individual fields are atomic; a sample is not a transaction across
        /// guest/audio threads. Min/max span the whole capture, not one second.
        /// GaugeObserved distinguishes an absent measurement from a real zero.
        /// Seconds is elapsed monotonic wall time, frozen after End returns.
        /// </summary>
        public DiagnosticSnapshot Snapshot()
        {
            var metrics = new long[_metrics.Length];
            var minimum = new long[_gaugeMin.Length];
            var maximum = new long[_gaugeMax.Length];
            var latest = new long[_gaugeLast.Length];
            var observed = new bool[_gaugeObserved.Length];
            for (var i = 0; i < metrics.Length; i++)
            {
                metrics[i] = Interlocked.Read(ref _metrics[i]);
            }
            for (var i = 0; i < minimum.Length; i++)
            {
                observed[i] = Thread.VolatileRead(ref _gaugeObserved[i]) != 0;
                minimum[i] = Interlocked.Read(ref _gaugeMin[i]);
                maximum[i] = Interlocked.Read(ref _gaugeMax[i]);
                latest[i] = Interlocked.Read(ref _gaugeLast[i]);
            }
            var stopped = Interlocked.Read(ref _stoppedTimestamp);
            var elapsed = (stopped == 0 ? Stopwatch.GetTimestamp() : stopped) - _startedTimestamp;
            var work = _workDuration.Snapshot((int)DiagnosticGauge.GuestWorkMicroseconds, minimum, maximum, latest, observed);
            var publish = _publishDuration.Snapshot((int)DiagnosticGauge.PcmPublishGapMicroseconds, minimum, maximum, latest, observed);
            return new DiagnosticSnapshot(metrics, minimum, maximum, latest, observed,
                Math.Max(0, elapsed), work, publish);
        }
    }

    public sealed class DiagnosticSnapshot
    {
        public readonly long[] Metrics;
        public readonly long[] GaugeMin;
        public readonly long[] GaugeMax;
        public readonly long[] GaugeLast;
        public readonly bool[] GaugeObserved;
        public readonly long ElapsedTicks;
        public readonly long StopwatchFrequency;
        public readonly double Seconds;
        public readonly long[] GuestWorkHistogram;
        public readonly long[] PcmPublishGapHistogram;

        internal DiagnosticSnapshot(long[] metrics, long[] minimum, long[] maximum,
            long[] latest, bool[] observed, long elapsedTicks, long[] work, long[] publish)
        {
            Metrics = metrics;
            GaugeMin = minimum;
            GaugeMax = maximum;
            GaugeLast = latest;
            GaugeObserved = observed;
            ElapsedTicks = elapsedTicks;
            StopwatchFrequency = Stopwatch.Frequency;
            Seconds = elapsedTicks / (double)StopwatchFrequency;
            GuestWorkHistogram = work;
            PcmPublishGapHistogram = publish;
        }
    }
}

