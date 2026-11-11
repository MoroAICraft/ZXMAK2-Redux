// .NET Framework 4, x86, real default DirectSound endpoint, hidden owner window.
// Emits a low-level 1-kHz tone, peak 1000/32767 (~ -30.3 dBFS), for about 8 s.
// Does not change endpoint selection, Windows volume, registry or user files.
// This is native-buffer plumbing/stability evidence, NOT an audibility,
// end-to-speaker latency, musical-fidelity or Windows 7 compatibility test.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using HostSound = ZXMAK2.Host.WinForms.Mdx.DirectSound;
using NativeBuffer = ZXMAK2.DirectX.DirectSound.SoundBuffer;
using ZXMAK2.DirectX.DirectSound;

internal static class NativePlaybackProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int SamplesPerFrame = 882;
    private const int BlockBytes = SamplesPerFrame * 4;
    private const int CapacityBytes = BlockBytes * 4;
    private static readonly FieldInfo NativeField = typeof(HostSound).GetField("_soundBuffer", Hidden);
    private static readonly FieldInfo PlayField = typeof(HostSound).GetField("_playQueue", Hidden);
    private static readonly FieldInfo FreeField = typeof(HostSound).GetField("_fillQueue", Hidden);
    private static readonly FieldInfo WorkerField = typeof(HostSound).GetField("_wavePlayThread", Hidden);
    private static readonly MethodInfo LockMethod = typeof(NativeBuffer).GetMethod("Lock", Hidden);
    private static readonly MethodInfo UnlockMethod = typeof(NativeBuffer).GetMethod("Unlock", Hidden);
    private static readonly FrameInfo Info = new FrameInfo(null, 0, 0, 44100, false);

    private sealed class Tone : IFrameSound
    {
        private readonly uint[] data = new uint[SamplesPerFrame];
        public int Reads;
        public Tone()
        {
            for (int i = 0; i < data.Length; i++)
            {
                short sample = (short)Math.Round(1000.0 * Math.Sin(2.0 * Math.PI * 1000 * i / 44100));
                data[i] = (uint)(ushort)sample | ((uint)(ushort)sample << 16);
            }
        }
        public int SampleRate { get { return 44100; } }
        public uint[] GetBuffer() { Reads++; return data; }
        public void Refresh() { }
    }

    private sealed class Meter
    {
        public int MaxQueue, MinFree = 4, Inspections, FailedInspections;
        public long NonzeroSamples, InspectedSamples;
        public int NativePeak, MinPlay = int.MaxValue, MaxPlay = -1;
        public void Queue(HostSound sound)
        {
            int queued = ((ConcurrentQueue<uint[]>)PlayField.GetValue(sound)).Count;
            int free = ((ConcurrentQueue<uint[]>)FreeField.GetValue(sound)).Count;
            // Separate snapshots can straddle an ownership transfer; don't assert
            // that their sum is four while producer/consumer are active.
            if (queued < 0 || queued > 4 || free < 0 || free > 4)
                throw new Exception("Managed audio queue exceeded its fixed four-buffer capacity");
            MaxQueue = Math.Max(MaxQueue, queued); MinFree = Math.Min(MinFree, free);
        }
    }

    private static bool WholeSegmentSafe(int offset, int play, int write)
    {
        int safeLength = (play - write + CapacityBytes) % CapacityBytes;
        int distance = (offset - write + CapacityBytes) % CapacityBytes;
        return distance + BlockBytes <= safeLength;
    }

    private static void InspectNative(HostSound sound, Meter meter)
    {
        var buffer = (NativeBuffer)NativeField.GetValue(sound);
        if (buffer == null) { meter.FailedInspections++; return; }
        int play, write;
        buffer.GetCurrentPosition(out play, out write);
        if (play < 0 || play >= CapacityBytes || write < 0 || write >= CapacityBytes)
            throw new Exception("Unexpected native cursor outside the configured 80-ms ring");
        meter.MinPlay = Math.Min(meter.MinPlay, play); meter.MaxPlay = Math.Max(meter.MaxPlay, play);
        // Pick the first whole segment beyond the driver-owned safety interval.
        // This is read-only inspection through Lock/Unlock, never a PCM rewrite.
        int first = ((write + BlockBytes - 1) / BlockBytes) % 4;
        int offset = -1;
        for (int i = 0; i < 4; i++)
        {
            int proposed = ((first + i) % 4) * BlockBytes;
            if (WholeSegmentSafe(proposed, play, write)) { offset = proposed; break; }
        }
        if (offset < 0) { meter.FailedInspections++; return; }
        object[] args = { offset, BlockBytes, IntPtr.Zero, 0, IntPtr.Zero, 0, DSBLOCK.None };
        LockMethod.Invoke(buffer, args);
        try
        {
            int bytes1 = (int)args[3], bytes2 = (int)args[5];
            if (bytes1 + bytes2 != BlockBytes || (bytes1 & 1) != 0 || (bytes2 & 1) != 0)
                throw new Exception("Unexpected DirectSound Lock region lengths");
            var samples = new short[BlockBytes / 2];
            if (bytes1 > 0) Marshal.Copy((IntPtr)args[2], samples, 0, bytes1 / 2);
            if (bytes2 > 0) Marshal.Copy((IntPtr)args[4], samples, bytes1 / 2, bytes2 / 2);
            foreach (short sample in samples)
            {
                meter.NativePeak = Math.Max(meter.NativePeak, Math.Abs((int)sample));
                if (sample != 0) meter.NonzeroSamples++;
                meter.InspectedSamples++;
            }
            meter.Inspections++;
        }
        finally
        {
            UnlockMethod.Invoke(buffer, new object[] { args[2], args[3], args[4], args[5] });
        }
    }

    private static Meter Phase(string name, HostSound sound, Tone tone, int frames, bool injectLateProducer)
    {
        var meter = new Meter();
        int beforeReads = tone.Reads;
        var process = Process.GetCurrentProcess();
        TimeSpan cpuStart = process.TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++)
        {
            // Models host scheduling/production delay; does NOT pretend to
            // benchmark guest CPU work or emulate a slower physical processor.
            Thread.Sleep(10 + (injectLateProducer && i % 12 == 11 ? 25 : 0));
            if (!sound.IsSyncSupported) throw new Exception("Default audio output became unavailable during " + name);
            meter.Queue(sound);
            sound.PushFrame(Info, tone);
            meter.Queue(sound);
            if (i % 10 == 9) InspectNative(sound, meter);
        }
        wall.Stop(); process.Refresh();
        double cpuMs = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
        int accepted = tone.Reads - beforeReads;
        if (accepted != frames) throw new Exception("A frame was dropped before publication in " + name);
        if (meter.Inspections == 0 || meter.NonzeroSamples == 0)
            throw new Exception("No nonzero PCM observed in native ring during " + name);
        if (meter.NativePeak > 1000) throw new Exception("Native ring contained PCM beyond the probe's safe tone amplitude");
        Console.WriteLine("phase={0}; push_calls={1}; published_frames={2}; wall_ms={3:F2}; process_cpu_ms={4:F2}; sampled_queue_max={5}; sampled_free_min={6}; native_reads={7}; skipped_reads={8}; native_nonzero={9}/{10}; native_peak={11}; play_cursor_range={12}..{13}",
            name, frames, accepted, wall.Elapsed.TotalMilliseconds, cpuMs, meter.MaxQueue, meter.MinFree,
            meter.Inspections, meter.FailedInspections, meter.NonzeroSamples, meter.InspectedSamples, meter.NativePeak, meter.MinPlay, meter.MaxPlay);
        return meter;
    }

    [STAThread]
    private static int Main()
    {
        using (var watchdog = new System.Threading.Timer(state =>
        {
            Console.Error.WriteLine("FAIL native playback probe exceeded 25 seconds; terminating only this test process");
            Environment.Exit(3);
        }, null, 25000, Timeout.Infinite))
        {
            try
            {
                Console.WriteLine("NativePlaybackProbe: {0}", typeof(HostSound).Assembly.Location);
                Console.WriteLine("OS={0}; CLR={1}; pointer_bits={2}; low-level 1kHz peak1000; no Windows settings changed", Environment.OSVersion, Environment.Version, IntPtr.Size * 8);
                var all = Stopwatch.StartNew();
                using (var form = new Form())
                {
                    form.ShowInTaskbar = false;
                    // Accessing Handle creates an owner HWND but never displays it.
                    IntPtr hiddenHandle = form.Handle;
                    HostSound sound = null;
                    try
                    {
                        sound = new HostSound(form, 44100, 4);
                        var ready = Stopwatch.StartNew();
                        while (!sound.IsSyncSupported && ready.ElapsedMilliseconds < 5000) Thread.Sleep(10);
                        if (!sound.IsSyncSupported) throw new Exception("No available default DirectSound output within 5 seconds");
                        sound.IsSynchronized = true;
                        var tone = new Tone();
                        Phase("normal", sound, tone, 120, false);
                        Phase("periodic_extra25ms_producer_delay", sound, tone, 120, true);
                        Thread.Sleep(250);
                        Console.WriteLine("pause_ms=250; no frames published; output_available={0}", sound.IsSyncSupported);
                        Phase("resume", sound, tone, 120, false);
                        // Allow the last queued frames/ramp to drain before teardown.
                        Thread.Sleep(150);
                        var worker = (Thread)WorkerField.GetValue(sound);
                        var close = Stopwatch.StartNew();
                        sound.Dispose(); sound = null; close.Stop();
                        if (worker.IsAlive) throw new Exception("Playback worker survived Dispose");
                        Console.WriteLine("dispose_ms={0:F2}; worker_stopped=true; total_wall_ms={1:F2}", close.Elapsed.TotalMilliseconds, all.Elapsed.TotalMilliseconds);
                    }
                    finally { if (sound != null) sound.Dispose(); }
                }
                Console.WriteLine("PASS real endpoint start/nonzero native PCM/pause/resume/bounded queue/dispose. Not audible-quality, underrun-count, speaker-latency, physical-device-loss or Windows7 certification.");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
