// Standalone read-only DLL probe. Run separately against baseline/candidate.
// No guest media, user configuration, native audio or performance measurements.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;

internal static class MemoryTimingDifferentialProbe
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly int[] Width = { 448, 448, 448, 456 };
    private static readonly int[] Height = { 320, 262, 312, 311 };
    private static readonly int[] FirstWide = { 76, 42, 60, 59 };
    private static readonly int[] IntLine = { 0, 0, 1, 1 };
    private static readonly int[] IntHorizontal = { 2, 2, 126, 130 };
    private static readonly string[] Windows = { "0000", "4000", "8000", "C000" };
    private static long checks;
    private static ulong hash;
    private static Type memoryType, rasterType;
    private delegate void FetchProc(long cycle, out bool go, out int bandwidth);
    private delegate int FrameProc(long tact);

    private static FieldInfo Field(Type type, string name)
    {
        for (; type != null; type = type.BaseType)
        {
            var field = type.GetField(name, F | BindingFlags.DeclaredOnly);
            if (field != null) return field;
        }
        throw new MissingFieldException(name);
    }
    private static void Set(object target, string name, object value)
    { Field(target.GetType(), name).SetValue(target, value); }
    private static object Get(object target, string name)
    { return Field(target.GetType(), name).GetValue(target); }
    private static MethodInfo Method(Type type, string name)
    {
        for (; type != null; type = type.BaseType)
        {
            var method = type.GetMethod(name, F | BindingFlags.DeclaredOnly);
            if (method != null) return method;
        }
        throw new MissingMethodException(name);
    }
    private static object Call(object target, string name, params object[] args)
    { return Method(target.GetType(), name).Invoke(target, args); }
    private static object Raster(int mode)
    { return rasterType.GetMethod("ForMode").Invoke(null, new object[] { mode }); }
    private static void Check(bool condition, string why)
    { checks++; if (!condition) throw new InvalidOperationException(why); }
    private static void Hash(long value)
    {
        unchecked
        {
            ulong v = (ulong)value;
            for (int i = 0; i < 8; i++) { hash ^= (byte)v; hash *= 1099511628211UL; v >>= 8; }
        }
    }
    private static void BeginHash() { hash = 14695981039346656037UL; }
    private static uint Random(ref uint state)
    { unchecked { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return state; } }
    private static void Oracle(long cycle, long origin, int raster, int video, int pent,
        out bool go, out int bandwidth)
    {
        long length = Width[raster] * (long)Height[raster];
        long relative = (cycle - origin) % length;
        if (relative < 0) relative += length;
        int position = (int)((relative + IntLine[raster] * Width[raster] + IntHorizontal[raster]) % length);
        int y = position / Width[raster], x = position % Width[raster];
        bool wide = video == 0 || video == 2 || video == 6 || video == 7;
        bool text = video == 6 || video == 7;
        int top = FirstWide[raster] + (wide ? 0 : 4);
        go = y >= top && y < top + (wide ? 200 : 192) &&
            x >= (wide ? (text ? 87 : 91) : 123) && x < (wide ? 411 : 379);
        bandwidth = video == 3 && pent != 2 ? 0 : 1;
    }
    private static FetchProc Fetch(object memory)
    { return (FetchProc)Delegate.CreateDelegate(typeof(FetchProc), memory, Method(memoryType, "GetVideoFetch")); }
    private static void FetchCheck(FetchProc fetch, long cycle, long origin, int raster, int video, int pent)
    {
        bool go, expectedGo; int bandwidth, expectedBandwidth;
        fetch(cycle, out go, out bandwidth);
        Oracle(cycle, origin, raster, video, pent, out expectedGo, out expectedBandwidth);
        checks++;
        if (go != expectedGo || bandwidth != expectedBandwidth)
            throw new InvalidOperationException(String.Format(
                "Fetch mismatch raster={0} video={1} pent={2} origin={3} cycle={4}: {5}/{6} expected {7}/{8}",
                raster, video, pent, origin, cycle, go, bandwidth, expectedGo, expectedBandwidth));
        // One compact deterministic value per fetch, without per-call output.
        unchecked { hash ^= (uint)((go ? 2 : 0) | bandwidth); hash *= 1099511628211UL; }
    }
    private static void FetchTests()
    {
        BeginHash();
        object memory = FormatterServices.GetUninitializedObject(memoryType);
        FetchProc fetch = Fetch(memory);
        // All fields, including future cache validity, start at CLR zero.
        FetchCheck(fetch, 0, 0, 0, 0, 0);
        FetchCheck(fetch, 1, 0, 0, 0, 0);
        FetchCheck(fetch, 0, 0, 0, 0, 0);
        for (int raster = 0; raster < 4; raster++)
        {
            Set(memory, "m_dramRaster", Raster(raster));
            int length = Width[raster] * Height[raster];
            for (int video = 0; video < 8; video++) for (int pent = 0; pent < 4; pent++)
            {
                Set(memory, "m_dramProfileMode", video); Set(memory, "m_dramProfilePent", pent);
                Set(memory, "m_dramRasterOrigin", 0L);
                // Exhaust every position; consecutive profile changes reuse the object/cache.
                for (int cycle = 0; cycle < length; cycle++) FetchCheck(fetch, cycle, 0, raster, video, pent);
                FetchCheck(fetch, length, 0, raster, video, pent);
                FetchCheck(fetch, length + 1L, 0, raster, video, pent);
                foreach (long origin in new long[] { 13L, length * 3L + 7, (1L << 45) + 17 })
                {
                    Set(memory, "m_dramRasterOrigin", origin);
                    foreach (long delta in new long[] { 0, 1, 1, 0, -1, -13, length - 1L, length,
                        length + 1L, -length, -length - 1L, length * 7L + 123, 2, 3, 4 })
                    {
                        long cycle = origin + delta;
                        if (cycle >= 0) FetchCheck(fetch, cycle, origin, raster, video, pent);
                    }
                    FetchCheck(fetch, 0, origin, raster, video, pent);
                    FetchCheck(fetch, 1L << 50, origin, raster, video, pent);
                    FetchCheck(fetch, 5, origin, raster, video, pent);
                }
            }
        }
        try { bool go; int bandwidth; fetch(-1, out go, out bandwidth); Check(false, "Negative cycle accepted"); }
        catch (ArgumentOutOfRangeException) { Check(true, "negative cycle rejected"); }
        Console.WriteLine("FETCH PASS checks={0} hash={1:X16}", checks, hash);
    }
    private static byte[][] Pages(int count, int salt)
    {
        var pages = new byte[count][];
        for (int page = 0; page < count; page++)
        {
            pages[page] = new byte[16384];
            for (int at = 0; at < 16384; at++) pages[page][at] = (byte)(page * 37 + at * 19 + (at >> 8) + salt);
        }
        return pages;
    }
    private static void EdgeTests(Assembly hardware)
    {
        BeginHash();
        object memory = FormatterServices.GetUninitializedObject(memoryType);
        FieldInfo pagesField = memoryType.BaseType.GetField("m_romPages", F | BindingFlags.DeclaredOnly);
        var mappedProperty = memoryType.GetProperty("IsDosRomMappedAt0000");
        MethodInfo identityMethod = memoryType.GetMethod("IsRomPage", F);
        byte[] first = { 1, 2 }, sameContents = { 1, 2 }, other = { 3, 4 };
        foreach (int length in new[] { 0, 1, 2, 32 })
        {
            var pages = new byte[length][];
            pagesField.SetValue(memory, pages);
            for (int mutation = 0; mutation < 4; mutation++)
            {
                if (length > 0) pages[0] = mutation == 0 ? null : mutation == 1 ? first : mutation == 2 ? sameContents : other;
                if (length > 1) pages[length - 1] = mutation == 0 ? first : mutation == 1 ? first : null;
                foreach (byte[] query in new[] { null, first, sameContents, other, new byte[] { 1, 2 } })
                foreach (bool dos in new[] { false, true })
                {
                    Set(memory, "MapRead0000", query); Set(memory, "m_dosen", dos);
                    bool expected = Array.IndexOf(pages, query) >= 0;
                    bool actual = (bool)mappedProperty.GetValue(memory, null);
                    Check(actual == (dos && expected), "ROM membership/identity/null-entry mismatch");
                    Hash(actual ? 1 : 0);
                    if (identityMethod != null)
                    {
                        // Optional new helper checked against the exact old library operation.
                        // Not counted/hashed so logs remain identical against older baselines.
                        if ((bool)identityMethod.Invoke(memory, new object[] { query }) != expected)
                            throw new InvalidOperationException("IsRomPage differs from Array.IndexOf");
                    }
                }
            }
        }
        // Replacing the entire ROM array must not retain stale membership.
        foreach (byte[][] pages in new[] { new[] { first }, new[] { other }, new byte[0][], new[] { first } })
        {
            pagesField.SetValue(memory, pages); Set(memory, "MapRead0000", first); Set(memory, "m_dosen", true);
            bool actual = (bool)mappedProperty.GetValue(memory, null);
            Check(actual == (Array.IndexOf(pages, first) >= 0), "Stale replaced ROM array"); Hash(actual ? 1 : 0);
        }
        Type ulaType = hardware.GetType("ZXMAK2.Hardware.Evo.UlaPentEvo", true);
        object ula = FormatterServices.GetUninitializedObject(ulaType);
        FrameProc frame = (FrameProc)Delegate.CreateDelegate(typeof(FrameProc), ula, Method(ulaType, "GetFrameTact"));
        uint random = 0x723EA15B;
        for (int raster = 0; raster < 4; raster++)
        {
            Set(ula, "m_activeRaster", raster); int period = Width[raster] * Height[raster] * 4;
            foreach (long origin in new long[] { 0, 12, period * 7L + 4, (1L << 45) + 116 })
            {
                Set(ula, "m_rasterOrigin", origin);
                foreach (long tact in new[] { 0L, 1L, origin, origin + 1, origin + period - 1,
                    origin + period, origin + period + 1, origin * 2, Int64.MaxValue })
                {
                    long elapsed = tact >= origin ? tact - origin : tact;
                    int actual = frame(tact);
                    Check(actual == (int)(elapsed % period), "Frame position boundary mismatch"); Hash(actual);
                }
                for (int i = 0; i < 1000; i++)
                {
                    long tact = i % 2 == 0 ? origin + Random(ref random) % (uint)(period * 3) : Random(ref random);
                    long elapsed = tact >= origin ? tact - origin : tact;
                    int actual = frame(tact);
                    Check(actual == (int)(elapsed % period), "Frame position arbitrary-time mismatch"); Hash(actual);
                }
            }
        }
        try { frame(-1); Check(false, "Negative frame tact accepted"); }
        catch (ArgumentOutOfRangeException) { Check(true, "negative frame tact rejected"); }
        Console.WriteLine("EDGE PASS hash={0:X16}; ROM identity/null entries/replacement and frame-position oracle", hash);
    }
    private sealed class Rig
    {
        public object Memory, Ula, Cpu;
        public byte[][] Ram, Rom;
        public byte[] Trash;
        public object[] Access;
        public MethodInfo Complete;
        public FieldInfo Tact;
    }
    private static Rig CreateRig(Assembly hardware, Assembly engine)
    {
        var rig = new Rig();
        rig.Memory = FormatterServices.GetUninitializedObject(memoryType);
        rig.Ram = Pages(256, 11); rig.Rom = Pages(32, 79); rig.Trash = new byte[16384];
        Set(rig.Memory, "m_ramPages", rig.Ram);
        // Derived class also has a legacy m_romPages; use the actual property owner.
        memoryType.BaseType.GetField("m_romPages", F | BindingFlags.DeclaredOnly).SetValue(rig.Memory, rig.Rom);
        Set(rig.Memory, "m_map48", new int[4]); Set(rig.Memory, "m_trashPage", rig.Trash);
        Set(rig.Memory, "m_ru2", new[] { 0x340, 0x340, 0x340, 0x340, 0x340, 0x340, 0x340, 0x340 });
        Set(rig.Memory, "m_romMask", 31); Set(rig.Memory, "m_ramMask", 255);
        Set(rig.Memory, "m_aFF77", 0x4100); Set(rig.Memory, "m_pFF77", 3);
        rig.Ula = Activator.CreateInstance(hardware.GetType("ZXMAK2.Hardware.Evo.UlaPentEvo", true));
        var busType = engine.GetType("ZXMAK2.Engine.BusManager", true);
        var bus = Activator.CreateInstance(busType);
        rig.Cpu = busType.GetProperty("Cpu").GetValue(bus, null);
        rig.Tact = rig.Cpu.GetType().GetField("Tact");
        Set(rig.Ula, "m_memory", rig.Memory); Set(rig.Ula, "CPU", rig.Cpu);
        Set(rig.Memory, "m_ula", rig.Ula); Set(rig.Memory, "m_ulaAtm", rig.Ula); Set(rig.Memory, "m_cpu", rig.Cpu);
        Call(rig.Memory, "UpdateMapping");
        rig.Complete = Method(memoryType, "CompleteMemoryAccess");
        var accessType = rig.Complete.GetParameters()[1].ParameterType;
        rig.Access = new[] { Enum.Parse(accessType, "Opcode"), Enum.Parse(accessType, "Read"), Enum.Parse(accessType, "Write") };
        return rig;
    }
    private static void Map(Rig rig, ref uint random)
    {
        for (int window = 0; window < 4; window++)
        {
            uint n = Random(ref random);
            bool rom = (n & 7) == 0;
            byte[] page = rom ? rig.Rom[(n >> 4) % 32] : rig.Ram[(n >> 4) % 256];
            Set(rig.Memory, "MapRead" + Windows[window], page);
            Set(rig.Memory, "MapWrite" + Windows[window], (n & 3) == 0 ? rig.Trash : page);
        }
        Call(rig.Memory, "InvalidateMemoryBuffer");
    }
    private static void State(Rig rig)
    {
        foreach (string field in new[] { "m_dramNextCycle", "m_dramLastTact", "m_dramRasterOrigin",
            "m_dramProfileMode", "m_dramProfilePent", "m_dramBufferValid", "m_dramBufferAddress",
            "m_dramBufferWord", "m_activeCpuClockMultiplier" }) Hash(Convert.ToInt64(Get(rig.Memory, field)));
        object arbiter = Get(rig.Memory, "m_dramArbiter");
        Hash(arbiter == null ? 0 : 1);
        if (arbiter != null)
            foreach (string field in new[] { "blockRemaining", "videoRemaining", "stallBlock" })
                Hash(Convert.ToInt64(Get(arbiter, field)));
    }
    private static void Port(Rig rig, string method, ushort address, byte value)
    {
        object[] args = { address, value, false }; Call(rig.Memory, method, args);
        Hash((bool)args[2] ? 1 : 0);
    }
    private static void Trajectory(Assembly hardware, Assembly engine, int initialRaster, int initialRate)
    {
        BeginHash(); var rig = CreateRig(hardware, engine);
        uint random = (uint)(0x185DC197 + initialRaster * 37 + initialRate * 131);
        long tact = 0; int raster = initialRaster;
        Call(rig.Memory, "ActivateRaster", Raster(raster), 0L);
        Set(rig.Memory, "m_activeCpuClockMultiplier", initialRate);
        Map(rig, ref random);
        for (int step = 0; step < 4096; step++)
        {
            if (step == 1536) tact /= 2; // Snapshot/backward time, with existing arbiter.
            if (step == 2048)
            {
                tact = 0; rig.Tact.SetValue(rig.Cpu, tact);
                Call(rig.Memory, "BusReset");
                Call(rig.Memory, "ActivateRaster", Raster(raster), 0L);
                Set(rig.Memory, "m_activeCpuClockMultiplier", initialRate);
                Map(rig, ref random);
            }
            tact += 1 + Random(ref random) % 63;
            rig.Tact.SetValue(rig.Cpu, tact);
            if (step % 1024 == 1023)
            {
                raster = (raster + 1) & 3;
                Call(rig.Memory, "ActivateRaster", Raster(raster), tact & ~3L);
            }
            if (step % 113 == 0)
            {
                // Real port-handler paths settle the OLD profile before changing it.
                Set(rig.Memory, "m_dosen", true); Set(rig.Memory, "m_pXXBF", (byte)0);
                byte video = (byte)(Random(ref random) & 7);
                Port(rig, "BusWritePortXX77_SYS", 0x4177, video);
                Set(rig.Memory, "m_dosen", false);
                byte pent = (byte)(Random(ref random) & 3);
                Port(rig, "BusWritePortEFF7_MOD", 0xEFF7,
                    (byte)(((pent >> 1) & 1) | ((pent & 1) << 5)));
                Set(rig.Memory, "m_activeCpuClockMultiplier", new[] { 1, 2, 4 }[(step / 113) % 3]);
                Map(rig, ref random);
            }
            if (step % 61 == 0) Map(rig, ref random);
            // Hit cached words, miss them, interleave ROM/protected writes and random pages.
            ushort address = (ushort)Random(ref random);
            if (step % 4 == 1) address = (ushort)(Convert.ToUInt16(Get(rig.Memory, "m_dramBufferAddress")) | 1);
            int access = (int)(Random(ref random) % 3);
            byte value = (byte)Random(ref random);
            if (access == 2)
            {
                byte[] page = (byte[])Get(rig.Memory, "MapWrite" + Windows[address >> 14]);
                page[address & 0x3FFF] = value; // Normal handlers write before completion.
            }
            object[] args = { address, rig.Access[access], tact, value };
            int delay = (int)rig.Complete.Invoke(rig.Memory, args);
            Check(delay >= 0, "Negative memory delay");
            Hash(step); Hash(tact); Hash(address); Hash(access); Hash(delay); Hash((byte)args[3]); State(rig);
            tact += delay;
            if (step % 29 == 0)
            {
                rig.Tact.SetValue(rig.Cpu, tact);
                foreach (ushort port in new ushort[] { 0xFFFD, 0xBFFD, 0x001F, 0x00FE, 0x01F7, 0x00EF })
                    Hash((int)Call(rig.Memory, "GetPortWait", port));
            }
        }
        foreach (byte[] page in rig.Ram) foreach (byte value in page)
            unchecked { hash ^= value; hash *= 1099511628211UL; }
        foreach (byte[] page in rig.Rom) foreach (byte value in page)
            unchecked { hash ^= value; hash *= 1099511628211UL; }
        foreach (byte value in rig.Trash) unchecked { hash ^= value; hash *= 1099511628211UL; }
        Console.WriteLine("STATE raster={0} initial-rate={1} steps=4096 hash={2:X16}", initialRaster, initialRate, hash);
    }
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length < 1 || args.Length > 2)
                throw new ArgumentException("Usage: MemoryTimingDifferentialProbe <managed-DLL-directory> [all|fetch|state|edge]");
            string directory = Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                string file = Path.Combine(directory, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            Assembly hardware = Assembly.LoadFrom(Path.Combine(directory, "ZXMAK2.Hardware.dll"));
            Assembly engine = Assembly.LoadFrom(Path.Combine(directory, "ZXMAK2.Engine.dll"));
            memoryType = hardware.GetType("ZXMAK2.Hardware.Evo.MemoryPentEvo", true);
            rasterType = hardware.GetType("ZXMAK2.Hardware.Evo.EvoRasterTiming", true);
            string mode = args.Length == 2 ? args[1] : "all";
            Check(mode == "all" || mode == "fetch" || mode == "state" || mode == "edge", "Unknown test selection");
            if (mode == "all" || mode == "fetch") FetchTests();
            if (mode == "all" || mode == "edge") EdgeTests(hardware);
            if (mode == "all" || mode == "state")
                for (int raster = 0; raster < 4; raster++) foreach (int rate in new[] { 1, 2, 4 })
                    Trajectory(hardware, engine, raster, rate);
            Console.WriteLine("PASS total-checks={0}; compare STATE hashes with exact baseline.", checks);
            Console.WriteLine("LIMIT: structural memory/arbiter differential, not actual guest execution or audio endpoint acceptance.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
