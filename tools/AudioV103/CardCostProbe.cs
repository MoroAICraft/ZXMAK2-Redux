// Synthetic, deterministic component cost matrix. Not a guest-player or live-output test.
// Run only from a private portable runtime. This harness never loads a user VMZ or medium.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Entities;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Hardware.General;
using ZXMAK2.Hardware.Spectrum;

internal static class CardCostProbe
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Field(object o, string name)
    {
        for (Type t = o.GetType(); t != null; t = t.BaseType) {
            var f = t.GetField(name, Flags | BindingFlags.DeclaredOnly);
            if (f != null) return f.GetValue(o);
        }
        throw new MissingFieldException(o.GetType().FullName, name);
    }
    static object Call(object o, string name, params object[] args) { return o.GetType().GetMethod(name, Flags).Invoke(o, args); }
    static void Set(object o, string name, object value) { o.GetType().GetProperty(name, Flags).SetValue(o, value, null); }
    static void Check(bool value, string name) { if (!value) throw new Exception(name); }

    sealed class Fixture : IDisposable
    {
        public readonly Spectrum Machine = new Spectrum();
        public readonly List<BusDeviceBase> Boards = new List<BusDeviceBase>();
        public readonly List<ISoundRenderer> Sources = new List<ISoundRenderer>();
        public readonly IMemoryDevice Memory;
        public Fixture(string kind, bool gs, bool evo, int speed, int rate)
        {
            var bus = Machine.BusManager; bus.Init(Machine, true); bus.Disconnect(); bus.Clear(); bus.SampleRate = rate;
            var mem = evo ? (BusDeviceBase)new MemoryPentEvo() : new MemorySpectrum48();
            Memory = (IMemoryDevice)mem; bus.Add(mem); bus.Add(evo ? (BusDeviceBase)new UlaPentEvo() : new UlaSpectrum48());
            switch (kind) {
                case "none": break;
                case "ay": Boards.Add(new AY8910()); break;
                case "tsfm": Boards.Add(new TurboSoundFmPro()); break;
                case "multi": Boards.Add(new ZxMultiSoundDevice()); break;
                case "max": Boards.Add(new ZxMultiSoundMaxDevice()); break;
                case "moon": Boards.Add(new ZxmMoonSoundDevice()); break;
                case "omni": Boards.Add(new ZxOmniSoundDevice()); break;
                case "extreme": Boards.Add(new ZxmSoundCardExtreme()); break;
                case "opl3": Boards.Add(new ZxOpl3Ur4qbpDevice()); break;
                case "neogs": Boards.Add(new NeoGsDevice()); break;
                case "pair": Boards.Add(new ZxMultiSoundDevice()); Boards.Add(new ZxOpl3Ur4qbpDevice()); break;
                default: throw new ArgumentException("Unknown card: " + kind);
            }
            foreach (var board in Boards) {
                var multi = board as ZxMultiSoundCore;
                if (multi != null) { multi.AutomaticConfiguration = false; multi.GeneralSoundEnabled = gs && !(board is ZxOmniSoundDevice); }
                bus.Add(board);
            }
            Check(bus.Connect(), "bus connect " + kind); Machine.DebugReset();
            var em = mem as MemoryPentEvo;
            if (em != null) {
                em.ResetState(); em.SHADOW = true;
                Machine.CPU.WRPORT(0xFF77, (byte)(speed == 4 ? 0xAB : 0xA3));
                em.TURBO = speed == 1; em.LatchClockAtRefresh(); Check(em.CpuClockMultiplier == speed, "clock selection");
            }
            foreach (var page in Memory.RamPages) Array.Clear(page, 0, page.Length);
            Memory.WRMEM_DBG(0x4000, 0xF3); Memory.WRMEM_DBG(0x4001, 0x18); Memory.WRMEM_DBG(0x4002, 0xFE);
            Machine.CPU.regs.PC = 0x4000; Machine.CPU.RDMEM(0x4000);
            foreach (var board in Boards) {
                AddSource(board as ISoundRenderer);
                var composite = board as IAdditionalSoundRenderers;
                if (composite != null) foreach (var renderer in composite.SoundRenderers) AddSource(renderer);
            }
            foreach (var source in Sources) source.Volume = 100;
        }
        void AddSource(ISoundRenderer source) { if (source != null && !Sources.Any(s => Object.ReferenceEquals(s, source))) Sources.Add(source); }
        public void Port(int p, int v) { Machine.CPU.WRPORT((ushort)p, (byte)v); }
        public void OplReg(int r, int v) { Port(0xC4 + (r >> 8) * 2, r); Port(0xC5 + (r >> 8) * 2, v); }
        public void WaveReg(int r, int v) { Port(0x7E, r); Port(0x7F, v); }
        public uint[] Frame() { Machine.ExecuteFrame(); return Machine.BusManager.SoundFrame.GetBuffer(); }
        public void Dispose() { Machine.BusManager.Disconnect(); Machine.Dispose(); }
    }

    static void Psg(object source, bool noise)
    {
        Action<int, int> reg = (r, v) => Call(source, "SetReg", r, (byte)v);
        reg(0, 97); reg(1, 0); reg(2, 149); reg(3, 0); reg(4, 211); reg(5, 0);
        reg(6, 1); reg(7, noise ? 0 : 0x38); reg(8, 15); reg(9, 12); reg(10, 9);
    }
    static void Fm(object source)
    {
        Set(source, "Enabled", true);
        for (int chip = 0; chip < 2; chip++) for (int ch = 0; ch < 3; ch++) {
            Action<int, int> reg = (r, v) => Call(source, "SetRegister", chip, r, (byte)v);
            foreach (int op in new[] {0, 4, 8, 12}) {
                reg(0x30 + op + ch, 1 + op / 4); reg(0x40 + op + ch, 40);
                reg(0x50 + op + ch, 31); reg(0x60 + op + ch, 0); reg(0x70 + op + ch, 0); reg(0x80 + op + ch, 15);
            }
            reg(0xA4 + ch, 0x22); reg(0xA0 + ch, 0x69 + ch * 7); reg(0xB0 + ch, 0x3F); reg(0x28, 0xF0 | ch);
        }
    }
    static void Saa(object source)
    {
        for (int ch = 0; ch < 6; ch++) { Call(source, "SetReg", ch, (byte)0xAA); Call(source, "SetReg", 8 + ch, (byte)(80 + ch * 17)); }
        for (int j = 0; j < 3; j++) Call(source, "SetReg", 0x10 + j, (byte)0x44);
        Call(source, "SetReg", 0x14, (byte)0x3F); Call(source, "SetReg", 0x1C, (byte)1);
    }
    static void MidiByte(object source, byte data)
    {
        Call(source, "WritePortA", 0, (byte)0);
        for (int bit = 0; bit < 8; bit++) Call(source, "WritePortA", 0, (byte)(((data >> bit) & 1) * 4));
        Call(source, "WritePortA", 0, (byte)4);
    }
    static void Opl(Fixture f)
    {
        f.OplReg(0x105, 1);
        for (int channel = 0; channel < 18; channel++) {
            int bank = channel / 9 * 256, ch = channel % 9, op = ch / 3 * 8 + ch % 3;
            foreach (int slot in new[] {op, op + 3}) {
                f.OplReg(bank + 0x20 + slot, 0x21); f.OplReg(bank + 0x40 + slot, slot == op ? 40 : 16);
                f.OplReg(bank + 0x60 + slot, 0xF0); f.OplReg(bank + 0x80 + slot, 0x0F);
            }
            f.OplReg(bank + 0xC0 + ch, 0x30); f.OplReg(bank + 0xA0 + ch, 0x44 + ch * 5); f.OplReg(bank + 0xB0 + ch, 0x32);
        }
    }
    static void Setup(Fixture f, string workload, bool saaClock)
    {
        bool all = workload == "all";
        Check(new[] {"idle", "psg", "fm", "saa", "midi", "opl", "pcm", "all"}.Contains(workload), "workload");
        bool touched = workload == "idle";
        foreach (var source in f.Sources) {
            string type = source.GetType().Name;
            if (type == "TsFmSaa1099Renderer") Set(source, "ClockEnabled", saaClock);
            if ((all || workload == "psg") && (type == "TsFmPsgRenderer" || source is AY8910)) { Psg(source, true); touched = true; }
            if ((all || workload == "fm") && type == "Ym2203FmRenderer") { Fm(source); touched = true; }
            if ((all || workload == "saa") && type == "TsFmSaa1099Renderer") { Saa(source); touched = true; }
            if ((all || workload == "midi") && type == "MidiSynthRenderer") {
                Check((bool)source.GetType().GetProperty("IsAvailable").GetValue(source, null), "MIDI bank missing");
                MidiByte(source, 0xC0); MidiByte(source, 0);
                for (int note = 48; note < 60; note++) { MidiByte(source, 0x90); MidiByte(source, (byte)note); MidiByte(source, 90); }
                touched = true;
            }
        }
        if ((all || workload == "opl") && f.Sources.Any(s => new[] {"ZxOpl3Ur4qbpDevice", "ZxMaxOpl3Renderer", "ZxmMoonSoundDevice"}.Contains(s.GetType().Name))) { Opl(f); touched = true; }
        if ((all || workload == "pcm") && f.Sources.Any(s => s is ZxmMoonSoundDevice)) {
            f.OplReg(0x105, 3); f.WaveReg(0xF9, 0);
            for (int ch = 0; ch < 12; ch++) { f.WaveReg(0x08 + ch, 0); f.WaveReg(0x20 + ch, 0xFE); f.WaveReg(0x38 + ch, 7); f.WaveReg(0x50 + ch, 17); f.WaveReg(0x68 + ch, 0x80); }
            touched = true;
        }
        // NeoGS/GS tests intentionally run their real idle firmware. No invented song is claimed.
        Check(touched || (all && f.Boards.Any(b => b is NeoGsDevice)), "workload has no matching source");
    }

    sealed class Cost { public string Name; public long Calls, Ticks, Bytes; }
    sealed class Hooks : IDisposable
    {
        readonly object events; readonly List<Action> undo = new List<Action>();
        public readonly List<Cost> Costs = new List<Cost>();
        public Hooks(Fixture f, bool enabled)
        {
            events = ((IBusManager)f.Machine.BusManager).Events;
            if (!enabled) return;
            foreach (string name in new[] {"m_beginFrame", "m_endFrame"}) {
                var field = events.GetType().GetField(name, Flags); var old = (Action)field.GetValue(events); if (old == null) continue;
                Action replacement = null; int ordinal = 0;
                foreach (Action callback in old.GetInvocationList()) {
                    Action original = callback;
                    var cost = new Cost {Name = name + ":" + ordinal++ + ":" + original.Target.GetType().Name + "." + original.Method.Name}; Costs.Add(cost);
                    replacement += delegate {
                        long bytes = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                        long start = Stopwatch.GetTimestamp(); original(); cost.Ticks += Stopwatch.GetTimestamp() - start;
                        cost.Bytes += AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - bytes; cost.Calls++;
                    };
                }
                field.SetValue(events, replacement); undo.Add(delegate {field.SetValue(events, old);});
            }
        }
        public void Dispose() { for (int i = undo.Count - 1; i >= 0; i--) undo[i](); }
    }
    static string FlagsOf(object obj)
    {
        string[] names = {"AutomaticConfiguration", "YmEnabled", "SaaEnabled", "GeneralSoundEnabled", "SoundDriveEnabled", "EffectiveYmEnabled", "EffectiveSaaEnabled", "EffectiveGeneralSoundEnabled", "EffectiveSoundDriveEnabled", "PentEvoJumperClosed", "YmPortsDisabled", "LegacySaaPorts", "TsFmSaaPortCompatibility", "ClockEnabled", "Enabled", "ChipFrequency", "InputClock", "IsAvailable", "CoreAvailable", "LoadedRomPath", "MaxOpl3Interface", "Volume"};
        var values = new List<string>();
        foreach (string name in names) { var p = obj.GetType().GetProperty(name, Flags); if (p != null) values.Add(name + "=" + Convert.ToString(p.GetValue(obj, null), CultureInfo.InvariantCulture)); }
        return String.Join(";", values);
    }
    static ulong Hash(ulong hash, uint[] data) { unchecked { foreach (uint sample in data) hash = (hash ^ sample) * 1099511628211UL; } return hash; }
    static int Main(string[] args)
    {
        try {
            PortableBootstrap.Initialize(); System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Check(args.Length == 9, "args: card workload gs saaClock mode frames warmup machine speed");
            Check((args[2] == "0" || args[2] == "1") && (args[3] == "0" || args[3] == "1"), "switches must be 0 or 1");
            string kind = args[0], workload = args[1], mode = args[4]; bool gs = args[2] == "1", saa = args[3] == "1";
            int frames = Int32.Parse(args[5]), warmup = Int32.Parse(args[6]), speed = Int32.Parse(args[8]);
            Check(frames > 0 && frames <= 1000000 && warmup >= 0 && warmup <= 10000, "bounded frame count");
            Check(mode == "perf" || mode == "profile" || mode == "hash", "mode");
            Check(args[7] == "evo" || args[7] == "spectrum48", "machine");
            Check(speed == 1 || speed == 2 || speed == 4, "speed");
            Check(args[7] == "evo" || (kind != "opl3" && kind != "pair"), "OPL3 board requires Evo; select -Machine evo");
            string affinity = Environment.GetEnvironmentVariable("ZXMAK2_BENCH_AFFINITY");
            if (!String.IsNullOrEmpty(affinity)) Process.GetCurrentProcess().ProcessorAffinity = new IntPtr(Convert.ToInt64(affinity, 16));
            AppDomain.MonitoringIsEnabled = true;
            using (var f = new Fixture(kind, gs, args[7] == "evo", speed, 44100)) {
                Setup(f, workload, saa);
                Console.WriteLine("LIMIT synthetic CPU loop + full bus/chips/mix, no guest player/tape/media/UI/DirectSound. GS/NeoGS execute idle ROM firmware. Setup may use renderer APIs; not a port-decoder test. profile hooks are inclusive/non-additive. perf has no per-source hooks or waveform hashing. Domain managed allocation counter can be quantized; native allocations are not counted. Hash-mode time is NOT a benchmark.");
                Console.WriteLine("CONFIG card={0} workload={1} gsRequested={2} saaClock={3} mode={4} frames={5} warmup={6} machine={7} actualSpeed={8} rate=44100 x86={9} priority={10} affinity={11}", kind, workload, gs, saa, mode, frames, warmup, args[7], args[7] == "evo" ? speed : 1, IntPtr.Size == 4, Process.GetCurrentProcess().PriorityClass, String.IsNullOrEmpty(affinity) ? "default" : affinity);
                foreach (var b in f.Boards) Console.WriteLine("BOARD {0} {1}", b.GetType().Name, FlagsOf(b));
                for (int i = 0; i < f.Sources.Count; i++) Console.WriteLine("SOURCE {0} {1} {2}", i, f.Sources[i].GetType().Name, FlagsOf(f.Sources[i]));
                for (int i = 0; i < warmup; i++) f.Frame();
                var hashes = Enumerable.Repeat(14695981039346656037UL, f.Sources.Count + 1).ToArray();
                var peaks = new int[f.Sources.Count + 1]; var energy = new double[f.Sources.Count + 1];
                var durations = new double[frames]; int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
                uint sink = 0; long mixTicks = 0, allocated; double wall, cpu;
                using (var hooks = new Hooks(f, mode == "profile")) {
                    var process = Process.GetCurrentProcess(); var cpuBefore = process.TotalProcessorTime;
                    long bytesBefore = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize; var watch = Stopwatch.StartNew();
                    for (int i = 0; i < frames; i++) {
                        long start = Stopwatch.GetTimestamp(); f.Machine.ExecuteFrame();
                        long mixStart = Stopwatch.GetTimestamp(); var pcm = f.Machine.BusManager.SoundFrame.GetBuffer(); mixTicks += Stopwatch.GetTimestamp() - mixStart;
                        sink ^= pcm[0]; durations[i] = (Stopwatch.GetTimestamp() - start) * 1000D / Stopwatch.Frequency;
                        if (mode == "hash") {
                            for (int j = 0; j < hashes.Length; j++) {
                                var data = j == f.Sources.Count ? pcm : f.Sources[j].AudioBuffer;
                                hashes[j] = Hash(hashes[j], data);
                                foreach (uint packed in data) { int l = (short)packed, r = (short)(packed >> 16); peaks[j] = Math.Max(peaks[j], Math.Max(Math.Abs(l), Math.Abs(r))); energy[j] += (double)l*l + (double)r*r; }
                            }
                        }
                    }
                    watch.Stop(); wall = watch.Elapsed.TotalMilliseconds; cpu = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;
                    allocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - bytesBefore;
                    foreach (var cost in hooks.Costs) Console.WriteLine("COST name={0} calls={1} wall_ms={2:F6} allocated={3}", cost.Name, cost.Calls, cost.Ticks * 1000D / Stopwatch.Frequency, cost.Bytes);
                }
                Array.Sort(durations);
                Console.WriteLine("RESULT wall_ms={0:F6} cpu_ms={1:F6} mean_ms={2:F6} p50={3:F6} p95={4:F6} p99={5:F6} max={6:F6} mix_ms={7:F6} allocated={8} gc={9}/{10}/{11} sink={12:X8}", wall, cpu, wall / frames, durations[(frames-1)/2], durations[(int)((frames-1)*.95)], durations[(int)((frames-1)*.99)], durations[frames-1], mixTicks*1000D/Stopwatch.Frequency, allocated, GC.CollectionCount(0)-gc0, GC.CollectionCount(1)-gc1, GC.CollectionCount(2)-gc2, sink);
                if (mode == "hash") {
                    for (int j = 0; j < hashes.Length; j++) Console.WriteLine("PCM source={0} hash={1:X16} peak={2} rms={3:F6}", j, hashes[j], peaks[j], Math.Sqrt(energy[j]/(frames*882D*2)));
                    string ram;
                    using (var sha = SHA256.Create()) { foreach (var page in f.Memory.RamPages) sha.TransformBlock(page,0,page.Length,page,0); sha.TransformFinalBlock(new byte[0],0,0); ram=BitConverter.ToString(sha.Hash).Replace("-",""); }
                    var r=f.Machine.CPU.regs;
                    Console.WriteLine("STATE RAM={0} Tact={1} PC={2:X4} AF={3:X4} BC={4:X4} DE={5:X4} HL={6:X4} SP={7:X4} IR={8:X4}",ram,f.Machine.CPU.Tact,r.PC,r.AF,r.BC,r.DE,r.HL,r.SP,r.IR);
                }
            }
            return 0;
        } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
