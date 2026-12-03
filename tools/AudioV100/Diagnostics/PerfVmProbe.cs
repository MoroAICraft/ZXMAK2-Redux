// Whole VirtualMachine/HostService throughput probe; fake output reads final PCM.
// No real endpoint, UI, media mounts, saved configuration or global OS settings.
// Run in a disposable Clean runtime, with a copy of Test.exe.config for this exe.
// Reflection keeps the same executable usable with unmodified 0.99 Host.dll.
// Defaults: 3000 frames, 3 alternating OFF/ON rounds; optional args: frames rounds.
// PCM/RAM fingerprints are separate 200-frame runs, not in timed throughput runs.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.General;
using ZXMAK2.Hardware.Spectrum;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;

static class PerfVmProbe
{
    static readonly Type Diagnostics = typeof(HostService).Assembly.GetType("ZXMAK2.Host.Services.AudioDiagnostics");
    static readonly FieldInfo ThreadField = typeof(VirtualMachine).GetField("m_thread", BindingFlags.Instance | BindingFlags.NonPublic);
    sealed class Output : IHostSound
    {
        public VirtualMachine Machine;
        public int Frames, Target;
        public bool HashPcm;
        public ulong Hash = 14695981039346656037UL;
        public int SampleRate { get { return 44100; } }
        public bool IsSyncSupported { get { return true; } }
        public bool IsSynchronized { get; set; }
        public void PushFrame(IFrameInfo info, IFrameSound sound)
        {
            var pcm = sound.GetBuffer();
            if (HashPcm)
                unchecked { foreach (uint sample in pcm) Hash = (Hash ^ sample) * 1099511628211UL; }
            Frames++;
            if (Frames == Target) Machine.Spectrum.IsRunning = false;
        }
        public void CancelWait() { }
        public void Dispose() { }
    }
    sealed class Result
    {
        public double Wall, Cpu;
        public int Gc0, Gc1, Gc2;
        public long HeapDelta;
        public string Fingerprint;
        public long DiagnosticFrames;
    }

    static Result Run(bool recording, int frames, bool fingerprint)
    {
        if (recording && Diagnostics == null) throw new InvalidOperationException("No diagnostic API in baseline");
        var output = new Output { Target = frames, HashPcm = fingerprint };
        using (var host = new HostService(null, output, null, null, null))
        using (var vm = new VirtualMachine(host, null))
        {
            output.Machine = vm;
            host.SyncSource = SyncSource.None;
            var bus = vm.Spectrum.BusManager;
            // Connect only known in-memory devices; do not load a default VMZ,
            // which could mount media from a user's configuration.
            var memory = new MemorySpectrum48();
            bus.Add(new UlaSpectrum48()); bus.Add(memory);
            bus.Add(new AY8910()); bus.Add(new BeeperDevice());
            if (!bus.Connect()) throw new InvalidOperationException("Spectrum48 fixture did not connect");
            vm.Spectrum.DebugReset();
            foreach (var page in memory.RamPages) Array.Clear(page, 0, page.Length);
            // ROM-driven BASIC boot/idle, not a replacement CPU implementation.
            vm.CPU.regs.PC = 0;
            vm.CPU.Tact = 0;
            output.Frames = 0;
            object capture = recording ? Diagnostics.GetMethod("Begin").Invoke(null, null) : null;
            long heap = GC.GetTotalMemory(false);
            int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
            var watch = new Stopwatch();
            var result = new Result();
            using (var process = Process.GetCurrentProcess())
            {
                var cpu = process.TotalProcessorTime;
                watch.Start();
                vm.DoRun();
                var thread = (Thread)ThreadField.GetValue(vm);
                if (thread == null || !thread.Join(30000))
                {
                    vm.DoStop();
                    throw new TimeoutException("VM fixture did not complete within 30 seconds");
                }
                watch.Stop();
                result.Cpu = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            }
            result.Wall = watch.Elapsed.TotalMilliseconds;
            result.Gc0 = GC.CollectionCount(0) - gc0;
            result.Gc1 = GC.CollectionCount(1) - gc1;
            result.Gc2 = GC.CollectionCount(2) - gc2;
            result.HeapDelta = GC.GetTotalMemory(false) - heap;
            if (capture != null)
            {
                Diagnostics.GetMethod("End").Invoke(null, new[] { capture });
                object snapshot = capture.GetType().GetMethod("Snapshot").Invoke(capture, null);
                result.DiagnosticFrames = ((long[])snapshot.GetType().GetField("Metrics").GetValue(snapshot))[0];
                if (result.DiagnosticFrames != frames) throw new Exception("Not all VM frames were observed");
            }
            if (output.Frames != frames) throw new Exception("Incorrect executed frame count");
            if (fingerprint)
            {
                using (var hash = SHA256.Create())
                {
                    foreach (var page in memory.RamPages) hash.TransformBlock(page, 0, page.Length, page, 0);
                    hash.TransformFinalBlock(new byte[0], 0, 0);
                    var registers = vm.CPU.regs;
                    result.Fingerprint = "pcm=" + output.Hash.ToString("X16") +
                        " ram=" + BitConverter.ToString(hash.Hash).Replace("-", "") +
                        " tact=" + vm.CPU.Tact + " PC=" + registers.PC.ToString("X4") +
                        " AF=" + registers.AF.ToString("X4") + " BC=" + registers.BC.ToString("X4") +
                        " DE=" + registers.DE.ToString("X4") + " HL=" + registers.HL.ToString("X4") +
                        " SP=" + registers.SP.ToString("X4") + " IR=" + registers.IR.ToString("X4");
                }
            }
            return result;
        }
    }
    static void Print(string mode, int round, int frames, Result result)
    {
        Console.WriteLine("{0} round={1} frames={2} wall_ms={3:F3} cpu_ms={4:F3} gc={5}/{6}/{7} heap_delta={8} diagnostic_frames={9}",
            mode, round, frames, result.Wall, result.Cpu, result.Gc0, result.Gc1, result.Gc2, result.HeapDelta, result.DiagnosticFrames);
    }
    static int Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        int frames = args.Length > 0 ? int.Parse(args[0]) : 3000;
        int rounds = args.Length > 1 ? int.Parse(args[1]) : 3;
        try
        {
            Console.WriteLine("Whole VM + HostService fake PCM sink. Native DirectSound and report sampler/IO excluded.");
            Console.WriteLine("Host={0} Engine={1} diag_api={2}; heap_delta is NOT allocated bytes.",
                typeof(HostService).Assembly.GetName().Version, typeof(VirtualMachine).Assembly.GetName().Version, Diagnostics != null);
            var baseline = Run(false, 200, true);
            Console.WriteLine("FINGERPRINT OFF " + baseline.Fingerprint);
            if (Diagnostics != null)
            {
                var enabled = Run(true, 200, true);
                Console.WriteLine("FINGERPRINT ON  " + enabled.Fingerprint);
                if (baseline.Fingerprint != enabled.Fingerprint) throw new Exception("Capture changed CPU/RAM/PCM fingerprint");
            }
            for (int round = 0; round < rounds; round++)
            {
                // Alternate order to reduce simple warmup/order bias.
                bool onFirst = Diagnostics != null && (round & 1) != 0;
                if (onFirst) Print("ON", round, frames, Run(true, frames, false));
                Print("OFF", round, frames, Run(false, frames, false));
                if (Diagnostics != null && !onFirst) Print("ON", round, frames, Run(true, frames, false));
            }
            Console.WriteLine("PASS PerfVmProbe: bounded observations on this PC only, not a throughput guarantee for user hardware.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}

