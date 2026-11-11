// Exercises the production DirectSound PushFrame/OnBufferRequest methods without
// creating a window, DirectSound device or touching any user configuration.
// Compile against the selected runtime assemblies. --expect-legacy characterizes
// the v98 bug; without it the completed frame must be published before waiting.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.WinForms.Mdx;

internal static class QueuePacingProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int checks;
    private static bool legacy;
    private static readonly FrameInfo Info = new FrameInfo(null, 0, 0, 44100, false);

    private static void Check(bool condition, string text)
    {
        checks++;
        if (!condition) throw new Exception(text);
    }

    private sealed class Samples : IFrameSound
    {
        public readonly uint[] Data;
        public int Reads;
        public Samples(int id)
        {
            Data = Enumerable.Range(0, 882).Select(i =>
                (uint)(ushort)(1000 + id * 100 + i % 43) |
                ((uint)(ushort)(-1000 - id * 100 - i % 31) << 16)).ToArray();
        }
        public int SampleRate { get { return 44100; } }
        public uint[] GetBuffer() { Interlocked.Increment(ref Reads); return Data; }
        public void Refresh() { }
    }

    private sealed class Push : IDisposable
    {
        private readonly Rig rig;
        public readonly Thread Thread;
        public Exception Failure;
        public volatile bool Done;
        public Push(Rig target, Samples frame)
        {
            rig = target;
            Thread = new Thread(() =>
            {
                try { rig.Sound.PushFrame(Info, frame); }
                catch (Exception e) { Failure = e; }
                finally { Done = true; }
            });
            Thread.IsBackground = true;
            Thread.Name = "AudioQueueProbeProducer";
            Thread.Start();
        }
        public void WaitBlocked()
        {
            var timer = Stopwatch.StartNew();
            while (!Done && (Thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) == 0 && timer.ElapsedMilliseconds < 1000)
                System.Threading.Thread.Yield();
            Check(!Done && (Thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0,
                "producer did not reach its bounded back-pressure wait");
        }
        public void Join()
        {
            Check(Thread.Join(1000), "producer failed to exit after consumer/cancellation");
            Check(Failure == null, "producer failed: " + Failure);
        }
        public void Dispose()
        {
            if (!Done) { rig.Sound.CancelWait(); rig.FrameEvent.Set(); }
            if (!Thread.Join(1000)) throw new Exception("probe left a producer thread running");
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly DirectSound Sound;
        public readonly ConcurrentQueue<uint[]> Free = new ConcurrentQueue<uint[]>();
        public readonly ConcurrentQueue<uint[]> Play = new ConcurrentQueue<uint[]>();
        public readonly AutoResetEvent FrameEvent = new AutoResetEvent(false);
        private readonly AutoResetEvent cancelEvent = new AutoResetEvent(false);
        private readonly AutoResetEvent fillEvent = new AutoResetEvent(false);
        private readonly ManualResetEvent stopEvent = new ManualResetEvent(false);
        private readonly List<WaitHandle> extras = new List<WaitHandle>();
        private readonly MethodInfo request = typeof(DirectSound).GetMethod("OnBufferRequest", Hidden);

        public Rig()
        {
            Sound = (DirectSound)FormatterServices.GetUninitializedObject(typeof(DirectSound));
            for (int i = 0; i < 4; i++) Free.Enqueue(new uint[882]);
            Set("_fillQueue", Free); Set("_playQueue", Play);
            Set("_frameEvent", FrameEvent); Set("_cancelEvent", cancelEvent);
            Set("_fillEvent", fillEvent); Set("_stopEvent", stopEvent);
            Set("_sampleRate", 44100); Set("_bufferSize", 882); Set("_bufferCount", 4);
            Set("_zeroValue", 0U); Set("_isAvailable", true); Set("_isFinished", false);
            // Permit a production optimization that caches the same wait handles.
            foreach (var field in typeof(DirectSound).GetFields(Hidden))
                if (field.FieldType == typeof(WaitHandle[]))
                    field.SetValue(Sound, new WaitHandle[] { FrameEvent, cancelEvent });
            Sound.IsSynchronized = true;
        }
        public void Set(string name, object value)
        {
            var field = typeof(DirectSound).GetField(name, Hidden);
            if (field == null) throw new Exception("production field not found: " + name);
            field.SetValue(Sound, value);
        }
        public void FreezeConsumerWake()
        {
            // Called only AFTER the producer entered WaitAny on FrameEvent.
            // A high-priority consumer can service consecutive notifications
            // before the producer gets CPU. Model that scheduling deterministically
            // without suspending a thread or relying on thread-priority timing.
            var blockedSignal = new AutoResetEvent(false);
            extras.Add(blockedSignal);
            Set("_frameEvent", blockedSignal);
        }
        public unsafe uint[] Consume()
        {
            var output = new uint[882];
            fixed (uint* p = output)
            {
                var result = request.Invoke(Sound, new object[] { Pointer.Box(p, typeof(uint*)), output.Length });
                Check((bool)result, "production consumer did not fill the output frame");
            }
            return output;
        }
        public void Balanced(string context)
        {
            Check(Free.Count + Play.Count == 4, "four-buffer pool unbalanced: " + context);
            Check(Free.Count <= 4 && Play.Count <= 4, "unbounded queue: " + context);
        }
        public void Dispose()
        {
            Set("_isFinished", true);
            cancelEvent.Set(); FrameEvent.Set();
            foreach (var handle in extras) handle.Dispose();
            FrameEvent.Dispose(); cancelEvent.Dispose(); fillEvent.Dispose(); stopEvent.Dispose();
            GC.SuppressFinalize(Sound); // No constructor/native resource was used.
        }
    }

    private static void DelayedConsumer()
    {
        using (var rig = new Rig())
        {
            var first = new Samples(1); var second = new Samples(2);
            rig.Sound.PushFrame(Info, first);
            using (var pending = new Push(rig, second))
            {
                pending.WaitBlocked();
                rig.FreezeConsumerWake();
                int queuedBeforeDrain = rig.Play.Count;
                int secondReadsBeforeDrain = second.Reads;
                var output1 = rig.Consume();
                var output2 = rig.Consume();
                rig.FrameEvent.Set();
                pending.Join();
                Check(first.Data.SequenceEqual(output1), "first queued frame changed");
                if (legacy)
                {
                    Check(queuedBeforeDrain == 1 && secondReadsBeforeDrain == 0,
                        "legacy reproduction expected a complete but unpublished second frame");
                    Check(!second.Data.SequenceEqual(output2) && output2[881] == 0,
                        "legacy delayed-consumer scenario did not produce the avoidable silence ramp");
                }
                else
                {
                    Check(queuedBeforeDrain == 2 && secondReadsBeforeDrain == 1,
                        "complete second frame remained unavailable while producer waited");
                    Check(second.Data.SequenceEqual(output2), "avoidable gap on coalesced two-frame consumer request");
                }
                rig.Balanced("delayed consumer");
                Console.WriteLine("delayed_consumer: queued={0}; completed_second_frame_reads={1}; second_output={2}",
                    queuedBeforeDrain, secondReadsBeforeDrain,
                    second.Data.SequenceEqual(output2) ? "exact PCM" : "underrun ramp (baseline defect)");
            }
        }
    }

    private static void NormalCadence()
    {
        using (var rig = new Rig())
        {
            var previous = new Samples(1);
            rig.Sound.PushFrame(Info, previous);
            // Logical 20-ms notifications: both implementations must emit the
            // SAME frame at each notification, with no added queue-latency slot.
            for (int id = 2; id <= 21; id++)
            {
                var next = new Samples(id);
                using (var pending = new Push(rig, next))
                {
                    pending.WaitBlocked();
                    var output = rig.Consume();
                    pending.Join();
                    Check(previous.Data.SequenceEqual(output), "normal notification order/latency changed at " + id);
                    Check(rig.Play.Count == 1, "normal producer cadence increased queue depth");
                    rig.Balanced("normal notification " + id);
                }
                previous = next;
            }
            Check(previous.Data.SequenceEqual(rig.Consume()), "last normal PCM frame changed");
            rig.Balanced("normal end");
            Console.WriteLine("normal_cadence: 21 exact frames, same consumer-notification order, same steady queue depth");
        }
    }

    private static void Cancellation()
    {
        using (var rig = new Rig())
        {
            rig.Sound.PushFrame(Info, new Samples(1));
            using (var pending = new Push(rig, new Samples(2)))
            {
                pending.WaitBlocked();
                rig.Sound.CancelWait();
                pending.Join();
                rig.Balanced("cancel");
            }
            Console.WriteLine("cancellation: bounded exit, four-buffer ownership preserved");
        }
    }

    private static void UnavailableAndFinished()
    {
        foreach (var field in new[] { "_isAvailable", "_isFinished" })
        {
            using (var rig = new Rig())
            {
                rig.Set(field, field == "_isFinished");
                var frame = new Samples(1);
                for (int i = 0; i < 20; i++) rig.Sound.PushFrame(Info, frame);
                Check(frame.Reads == 0 && rig.Play.Count == 0, "unavailable/finished backend consumed PCM");
                rig.Balanced(field);
            }
        }
        Console.WriteLine("unavailable/finished: no mixing, no enqueue, bounded storage");
    }

    private static void FullQueueAndResume()
    {
        using (var rig = new Rig())
        {
            rig.Sound.IsSynchronized = false;
            var frames = Enumerable.Range(1, 5).Select(id => new Samples(id)).ToArray();
            for (int i = 0; i < 4; i++) rig.Sound.PushFrame(Info, frames[i]);
            for (int i = 0; i < 20; i++) rig.Sound.PushFrame(Info, frames[4]);
            Check(rig.Play.Count == 4 && frames[4].Reads == 0, "full turbo queue was unbounded or mixed discarded frames");
            rig.Balanced("full turbo");
            for (int i = 0; i < 4; i++)
                Check(frames[i].Data.SequenceEqual(rig.Consume()), "full queue reordered PCM");
            rig.Sound.IsSynchronized = true;
            rig.Sound.PushFrame(Info, frames[4]);
            Check(frames[4].Data.SequenceEqual(rig.Consume()), "sync resume after full queue failed");
            rig.Balanced("full queue drained then sync resumed");
        }
        Console.WriteLine("full_queue: nonblocking turbo drops bounded; queued PCM exact; synchronous resume works");
    }

    private static void TimeoutAndRecovery()
    {
        using (var rig = new Rig())
        {
            rig.Sound.PushFrame(Info, new Samples(1));
            using (var pending = new Push(rig, new Samples(2)))
            {
                // No consumer notification: no indefinite wait, no pool leak.
                pending.Join();
                rig.Balanced("no-notification timeout");
            }
            // Models output recreation: old queued data is explicitly reclaimed.
            rig.Set("_isAvailable", false);
            uint[] stale;
            while (rig.Play.TryDequeue(out stale)) rig.Free.Enqueue(stale);
            rig.Set("_lastSample", (uint?)0U);
            rig.Set("_isAvailable", true);
            var after = new Samples(3);
            rig.Sound.PushFrame(Info, after);
            Check(after.Data.SequenceEqual(rig.Consume()), "PCM did not resume after queue reclamation");
            rig.Balanced("recovery");
        }
        Console.WriteLine("timeout/recovery: bounded wait; pool reused; new PCM exact (not a physical-device test)");
    }

    private static void SwitchFromFullTurboQueue()
    {
        using (var rig = new Rig())
        {
            rig.Sound.IsSynchronized = false;
            var frames = Enumerable.Range(1, 5).Select(id => new Samples(id)).ToArray();
            for (int i = 0; i < 4; i++) rig.Sound.PushFrame(Info, frames[i]);
            rig.Sound.IsSynchronized = true;
            using (var pending = new Push(rig, frames[4]))
            {
                pending.WaitBlocked();
                rig.FreezeConsumerWake();
                Check(frames[4].Reads == 0, "full queue mixed a frame before obtaining a free slot");
                for (int i = 0; i < 4; i++)
                    Check(frames[i].Data.SequenceEqual(rig.Consume()), "turbo-to-sync transition lost queued PCM");
                rig.FrameEvent.Set();
                pending.Join();
                Check(frames[4].Reads == 1 && rig.Play.Count == 1,
                    "turbo-to-sync transition lost or duplicated the waiting frame");
                Check(frames[4].Data.SequenceEqual(rig.Consume()), "waiting PCM corrupted after turbo-to-sync transition");
                rig.Balanced("turbo-to-sync transition");
            }
        }
        Console.WriteLine("turbo_to_sync: starts full; four old frames plus waiting frame exact, no loss/duplication");
    }

    private static int Main(string[] args)
    {
        try
        {
            legacy = args.Contains("--expect-legacy");
            Console.WriteLine("QueuePacingProbe production assembly: {0}", typeof(DirectSound).Assembly.Location);
            Console.WriteLine("expectation: {0}", legacy ? "characterize baseline defect" : "require fixed publication order");
            DelayedConsumer(); NormalCadence(); Cancellation();
            UnavailableAndFinished(); FullQueueAndResume(); SwitchFromFullTurboQueue(); TimeoutAndRecovery();
            Console.WriteLine("PASS {0} assertions; no native audio endpoint or guest execution", checks);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
