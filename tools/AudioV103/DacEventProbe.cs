using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware;
using ZXMAK2.Hardware.Circuits.Sound;
using ZXMAK2.Host.Interfaces;

// Compile twice, linking the exact baseline/candidate SoundDeviceBase.cs.
// All dependencies are loaded read-only from the supplied private v101 runtime.
// The PSG chip and its per-tick observer contract are never modified here.
internal static class DacEventProbe
{
    private static string runtime;
    private static int Main(string[] args)
    {
        if (args.Length != 4) { Console.Error.WriteLine("mode runtime trace-or-output variant"); return 2; }
        runtime = Path.GetFullPath(args[1]);
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try { return Run(args); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string file = Path.Combine(runtime, "Lib", "Managed", new AssemblyName(args.Name).Name + ".dll");
        return File.Exists(file) ? Assembly.LoadFrom(file) : null;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        if (args[0] == "correctness") return Cases.Run(args[2], args[3] == "candidate");
        if (args[0] == "bench") return Cases.Benchmark(args[2], args[3]);
        throw new ArgumentException("Unknown mode");
    }

    private sealed class Timing : IUlaDevice, IUlaFrameTiming
    {
        internal long Origin;
        internal int Length;
        public int FrameTactCount { get { return Length; } }
        public int GetFrameTact(long t) { return (int)(t - Origin); }
        public bool IsFrameComplete(long t) { return t - Origin >= Length; }
        public void BeginFrameTiming(long t) { Origin = t; }
        public IFrameVideo VideoData { get { return null; } }
        public bool IsEarlyTimings { get { return false; } }
        public byte PortFE { get; set; }
        public bool CheckInt(int t) { return false; }
        public void LoadScreenData(Stream s) { }
        public void SaveScreenData(Stream s) { }
        public void ForceRedrawFrame() { }
        public void Flush() { }
    }

    private class Dac : SoundDeviceBase
    {
        internal const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
        internal static readonly Type Base = typeof(SoundDeviceBase);
        private static readonly MethodInfo Apply = Base.GetMethod("ApplyTimings", F);
        private static readonly MethodInfo BeginMethod = Base.GetMethod("BeginFrame", F);
        private static readonly MethodInfo EndMethod = Base.GetMethod("EndFrame", F, null, Type.EmptyTypes, null);
        private static readonly MethodInfo PutMethod = Base.GetMethod("UpdateDacInt", F);
        internal readonly Action<int, ushort, ushort> Put;
        internal readonly Action Begin;
        internal readonly Action End;
        internal readonly CpuUnit Cpu = new CpuUnit();
        internal readonly Timing Ula = new Timing();
        internal Dac(int rate, int length)
        {
            SampleRate = rate; Ula.Length = length;
            Set("m_cpu", Cpu); Set("m_variableFrameTiming", Ula); Set("m_variableFrameUla", Ula);
            Set("m_frameTactCount", length);
            Apply.Invoke(this, new object[] { length * 50, rate });
            Put = (Action<int, ushort, ushort>)Delegate.CreateDelegate(typeof(Action<int, ushort, ushort>), this, PutMethod);
            Begin = (Action)Delegate.CreateDelegate(typeof(Action), this, BeginMethod);
            End = (Action)Delegate.CreateDelegate(typeof(Action), this, EndMethod);
        }
        internal void Set(string name, object value) { Base.GetField(name, F).SetValue(this, value); }
        internal object Get(string name) { return Base.GetField(name, F).GetValue(this); }
        internal void PutTime(double t, ushort l, ushort r) { UpdateDac(t, l, r); }
        internal void PutSigned(double t, short l, short r) { UpdateDac(t, l, r); }
        internal void Advance(int nextLength)
        {
            Ula.Origin += Ula.Length; Ula.Length = nextLength;
            Cpu.Tact = Ula.Origin + 7;
        }
        internal void Reapply(int length)
        {
            Apply.Invoke(this, new object[] { length * 50, SampleRate });
        }
        internal int Count(bool next)
        {
            var q = Get(next ? "m_sndQueueNext" : "m_sndQueue");
            return (int)q.GetType().GetProperty("Count").GetValue(q, null);
        }
    }
    private sealed class Pcm : Dac
    {
        internal Pcm(int rate, int length) : base(rate, length) { }
        protected override bool UsesPcmBuffer { get { return true; } }
        internal void Sample(int i, short l, short r) { WritePcmSample(i, l, r); }
    }

    private static class Cases
    {
        private static int checks;
        private static BinaryWriter trace;
        private static bool optimized;
        private static void Check(bool ok, string label)
        {
            checks++; if (!ok) throw new Exception(label);
        }
        private static string Hash(byte[] data)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(data)).Replace("-", "");
        }
        private static void Tag(string text) { trace.Write(text); }
        private static void Put(Dac d, int t, ushort l, ushort r)
        {
            d.Put(t, l, r);
            // Include the time guard after EVERY call, including discarded duplicates.
            trace.Write((int)d.Get("m_lastDacTact"));
        }
        private static void Queue(Dac d, bool next)
        {
            // Canonical baseline queue: remove only adjacent equal levels, retain
            // the first event. This is independently computed by the test.
            var entries = (IEnumerable)d.Get(next ? "m_sndQueueNext" : "m_sndQueue");
            bool first = true; uint lastL = 0, lastR = 0; int count = 0;
            foreach (var entry in entries)
            {
                Type t = entry.GetType();
                uint left = (uint)t.GetField("Left").GetValue(entry);
                uint right = (uint)t.GetField("Right").GetValue(entry);
                if (!first && left == lastL && right == lastR) continue;
                first = false; lastL = left; lastR = right; count++;
                trace.Write((int)t.GetField("Timestamp").GetValue(entry)); trace.Write(left); trace.Write(right);
            }
            trace.Write(-1234567); trace.Write(count);
        }
        private static void State(Dac d, string label)
        {
            Tag(label); Queue(d, false); Queue(d, true);
            foreach (string name in new[] { "m_mix_l", "m_mix_r", "m_s1_l", "m_s1_r", "m_s2_l", "m_s2_r", "m_tick", "m_baseTick" })
                trace.Write((uint)d.Get(name));
            trace.Write((int)d.Get("m_lastDacTact"));
            trace.Write((ulong)d.Get("m_passedClkTicks")); trace.Write((ulong)d.Get("m_passedSndTicks"));
            trace.Write((long)d.Get("m_startStamp")); trace.Write((int)d.Get("m_frameTactCount"));
            foreach (uint sample in d.AudioBuffer) trace.Write(sample);
        }
        private static void Basics(int rate, int length)
        {
            var d = new Dac(rate, length); d.Begin();
            Put(d, 0, 0, 0); Put(d, 1, 0, 0); Put(d, 2, 0, 0);
            Check(d.Count(false) == (optimized ? 1 : 3), "adjacent equal initial zero / first transition");
            Put(d, 2, 65535, 65535); // equal timestamp must remain rejected
            Put(d, 1, 32768, 32768); // reversed timestamp must remain rejected
            Check(d.Count(false) == (optimized ? 1 : 3), "time guard changed after discarded duplicate");
            Put(d, 3, 0, 1); Put(d, 4, 1, 1); Put(d, 5, 0, 0); // A-B-C-A
            Put(d, 6, 32768, 32768); Put(d, length - 1, 65535, 0);
            Put(d, length, 0, 65535); Put(d, length + 1, 0, 65535);
            Check(d.Count(true) == (optimized ? 1 : 2), "next queue coalescing");
            // Legacy normalization allows a later current-frame timestamp after
            // an overframe call. Preserve each queue independently in this case.
            Put(d, length - 2, 65535, 0); Put(d, length + 2, 1, 2);
            State(d, "basics/queued"); d.End(); State(d, "basics/end");
            d.Advance(length); d.Begin(); State(d, "basics/carried");
            Put(d, 3, 1, 2); Put(d, 4, 1, 2); Put(d, 5, 8, 9);
            d.End(); State(d, "basics/carried-end");
            // Empty queue after rendering: a stale tail must not remove the
            // first event submitted before another BeginFrame call.
            Put(d, 6, 8, 9); Check(d.Count(false) == 1, "first event after drain");
            d.Advance(length); d.Begin(); State(d, "basics/cleared"); d.End();
            d.Reapply(length); Put(d, 7, 8, 9); Check(d.Count(false) == 1, "first event after ApplyTimings");
            State(d, "basics/reapplied");
        }
        private static void Boundaries(int rate, int length)
        {
            var d = new Dac(rate, length); var rng = new Random(90271);
            var published = d.AudioBuffer;
            for (int f = 0; f < 40; f++)
            {
                d.Begin(); Check(Object.ReferenceEquals(published, d.AudioBuffer), "published identity on timing change");
                int n = d.Ula.Length, t = 0; ushort l = 0, r = 0;
                for (int i = 0; i < 150; i++)
                {
                    t += rng.Next(1, Math.Max(2, n / 160));
                    if ((i % 7) == 0) { l = (ushort)rng.Next(65536); r = (ushort)rng.Next(65536); }
                    Put(d, t, l, r);
                    if ((i % 13) == 0) Put(d, t, (ushort)(l ^ 65535), r);
                }
                Put(d, n - 1, 1234, 4321); Put(d, n, 1234, 4321);
                Put(d, n + 1, 1234, 4321); Put(d, n + 2, (ushort)f, (ushort)(65535 - f));
                State(d, "boundary/queued/" + f); d.End(); State(d, "boundary/end/" + f);
                d.Advance(f % 3 == 0 ? 573440 : f % 3 == 1 ? 69888 : 71680);
            }
        }
        private static void Psg(int rate, int length, int noise)
        {
            var d = new Dac(rate, length); var p = new PsgChip();
            p.ChipFrequency = 1750000; p.UpdateHandler = d.PutTime;
            double time = 0;
            for (int f = 0; f < 32; f++)
            {
                d.Begin();
                if (f == 2) { p.SetReg(7, 7); p.SetReg(6, (byte)noise); p.SetReg(8, 15); }
                if (f == 8) { p.SetReg(7, 0); p.SetReg(0, 21); p.SetReg(2, 37); p.SetReg(4, 59); p.SetReg(9, 12); p.SetReg(10, 10); }
                if (f == 12) { p.SetReg(8, 16); p.SetReg(11, 7); p.SetReg(13, 10); }
                if (f == 16) { time = p.Update(time, 0.37); p.ChipFrequency = 1000000; }
                if (f == 19) { time = p.Update(time, 0.61); p.Volume = 0; }
                if (f == 21) { p.Volume = 83; p.PanType = PanType.Acb; }
                if (f == 25) { time = p.Update(time, 0.4); p.Reset(); }
                if (f == 27) { p.SetReg(7, 7); p.SetReg(8, 15); p.SetReg(6, 0); }
                time = p.Update(time, 1); if (time >= 1) time -= Math.Floor(time);
                State(d, "psg/queued/" + f); d.End(); State(d, "psg/end/" + f);
                trace.Write(time);
                foreach (string name in new[] { "m_cntA", "m_cntB", "m_cntC", "m_cntN", "m_cntE", "m_seedN", "m_env", "m_denv" })
                    trace.Write((int)typeof(PsgChip).GetField(name, Dac.F).GetValue(p));
                d.Advance(length);
            }
        }
        private static void Signed(int rate, int length)
        {
            var a = new Dac(rate, length); var b = new Dac(rate, length);
            for (int f = 0; f < 5; f++)
            {
                a.Begin(); b.Begin();
                for (int i = 0; i < 100; i++)
                {
                    short l = (short)((i % 4 == 0) ? short.MinValue : i % 4 == 1 ? 0 : i % 4 == 2 ? short.MaxValue : -1);
                    short r = (short)~l; double time = i / 100D;
                    a.PutSigned(time, l, r); b.PutTime(time, (ushort)(l - short.MinValue), (ushort)(r - short.MinValue));
                }
                a.End(); b.End();
                for (int i = 0; i < a.AudioBuffer.Length; i++) Check(a.AudioBuffer[i] == b.AudioBuffer[i], "signed/unsigned conversion");
                State(a, "signed/" + f); a.Advance(length); b.Advance(length);
            }
        }
        private static void PcmPublication(int rate, int length)
        {
            var p = new Pcm(rate, length); var published = p.AudioBuffer;
            for (int f = 0; f < 4; f++)
            {
                p.Begin(); Check(Object.ReferenceEquals(published, p.AudioBuffer), "PCM public identity");
                for (int i = 0; i < published.Length; i++) p.Sample(i, (short)(f * 133 + i), (short)(-f * 733 - i));
                p.End(); State(p, "pcm/end/" + f);
                uint first = published[0], last = published[published.Length - 1];
                p.Advance(length); p.Begin(); p.Sample(0, -123, 123);
                Check(published[0] == first && published[published.Length - 1] == last, "PCM next begin/write edits previous frame");
                p.End(); State(p, "pcm/partial/" + f); p.Advance(length);
            }
        }
        private static void PoolBoundaries()
        {
            var d = new Dac(44100, 71680);
            for (int frame = 0; frame < 8; frame++)
            {
                d.Begin();
                // Exceed the retention cap, repeatedly grow/reuse the pool and
                // carry live over-frame events across timing reconfiguration.
                for (int i = 0; i < 20000; i++)
                    Put(d, i * 3, (ushort)i, (ushort)~i);
                Put(d, d.Ula.Length + 1, 123, 456);
                Put(d, d.Ula.Length + 2, 789, 321);
                State(d, "pool/queued/" + frame);
                d.End(); State(d, "pool/end/" + frame);
                var pool = typeof(SoundDeviceBase).GetField("m_sndPool", Dac.F);
                if (pool != null)
                {
                    var entries = (Array)pool.GetValue(d);
                    Check(entries.Length <= 8192, "pool cap exceeded");
                    var seen = new System.Collections.Generic.HashSet<object>();
                    foreach (object entry in entries)
                        if (entry != null) Check(seen.Add(entry), "same event pooled twice");
                }
                d.Advance(frame % 2 == 0 ? 69888 : 71680);
            }
        }
        internal static int Run(string output, bool candidate)
        {
            optimized = candidate;
            var appender = new log4net.Appender.MemoryAppender();
            log4net.Config.BasicConfigurator.Configure(appender);
            // No log files/configuration in the emulator or Windows profile.
            using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
            using (trace = new BinaryWriter(stream))
            {
                foreach (int rate in new[] { 22050, 44100, 48000, 96000 })
                foreach (int length in new[] { 69888, 71680, 573440 })
                {
                    Tag("rate/length"); trace.Write(rate); trace.Write(length);
                    Basics(rate, length); Boundaries(rate, length); Signed(rate, length);
                    foreach (int noise in new[] { 0, 1, 31 }) { Tag("noise"); trace.Write(noise); Psg(rate, length, noise); }
                    PcmPublication(rate, length);
                }
                PoolBoundaries();
                var events = appender.GetEvents(); trace.Write(events.Length); int errors = 0;
                foreach (var item in events)
                {
                    trace.Write(item.Level.Name); trace.Write(item.RenderedMessage);
                    if (item.Level.Value >= log4net.Core.Level.Error.Value) errors++;
                }
                Check(errors == 0, "unexpected rendering error logged");
                Console.WriteLine("Checks={0}; intentional time-guard warnings={1}; errors={2}", checks, events.Length, errors);
            }
            Console.WriteLine("TRACE_SHA256={0}", Hash(File.ReadAllBytes(output)));
            Console.WriteLine("PASS DAC events, timestamps, queues, variable frame lengths, PCM publication and unchanged PSG state.");
            return 0;
        }
        internal static int Benchmark(string output, string variant)
        {
            AppDomain.MonitoringIsEnabled = true;
            using (var writer = new StreamWriter(output, false))
            {
                writer.WriteLine("variant,workload,round,frames,elapsed_ms,allocated_bytes,gen0,gen1,gen2");
                foreach (string workload in new[] { "idle", "tone", "noise", "frequent" })
                {
                    var d = new Dac(44100, 71680); var p = new PsgChip(); p.UpdateHandler = d.PutTime;
                    if (workload == "tone") { p.SetReg(7, 0x3E); p.SetReg(0, 51); p.SetReg(8, 15); }
                    if (workload == "noise") { p.SetReg(7, 7); p.SetReg(6, 0); p.SetReg(8, 15); p.SetReg(9, 11); p.SetReg(10, 6); }
                    if (workload == "frequent") { p.SetReg(7, 0x38); p.SetReg(0, 1); p.SetReg(2, 1); p.SetReg(4, 1); p.SetReg(8, 15); p.SetReg(9, 15); p.SetReg(10, 15); }
                    double t = 0; Action frame = () => { d.Begin(); t = p.Update(t, 1); if (t >= 1) t -= Math.Floor(t); d.End(); d.Ula.Origin += 71680; d.Cpu.Tact = d.Ula.Origin; };
                    for (int i = 0; i < 50; i++) frame();
                    for (int r = 0; r < 3; r++)
                    {
                        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                        long bytes = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                        var sw = Stopwatch.StartNew(); for (int f = 0; f < 500; f++) frame(); sw.Stop();
                        writer.WriteLine("{0},{1},{2},500,{3:F6},{4},{5},{6},{7}", variant, workload, r, sw.Elapsed.TotalMilliseconds,
                            AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - bytes, GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
                    }
                }
            }
            Console.WriteLine("PASS component benchmark only; not a full-machine or affected-PC result."); return 0;
        }
    }
}
