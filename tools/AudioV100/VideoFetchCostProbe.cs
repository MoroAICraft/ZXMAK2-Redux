// Standalone, pure-memory x86/.NET4 probe. No emulator/media/config access.
// Oracle is copied from accepted c453f270 MemoryPentEvo.GetVideoFetch and
// EvoRasterTiming.GetVideoFetch. Candidate methods are NOT production changes.
// Compile: csc /nologo /optimize+ /platform:x86 /out:... this-file.cs
// --test : exhaustive equality and adversarial cursor/origin tests.
// --bench [frames] : bounded paired microbenchmarks, only on an idle host.
using System;
using System.Diagnostics;
using System.Globalization;

internal static class VideoFetchCostProbe
{
    private static long checks;
    private static long sink;

    private sealed class Raster
    {
        public readonly int LineCycles, Lines, WideFirstLine, StandardFirstLine;
        public readonly int IntLine, IntHorizontal;
        public readonly byte[] FetchMasks;
        public int FrameCycles { get { return LineCycles * Lines; } }
        public int IntCycle { get { return IntLine * LineCycles + IntHorizontal; } }

        public Raster(int line, int lines, int first, int intLine, int intHorizontal)
        {
            LineCycles = line; Lines = lines; WideFirstLine = first;
            StandardFirstLine = first + 4;
            IntLine = intLine; IntHorizontal = intHorizontal;
            FetchMasks = new byte[FrameCycles];
            // Configuration-only: three gate shapes, not 8*4 mode tables.
            for (int i = 0; i < FetchMasks.Length; i++)
            {
                bool go; int bandwidth;
                Oracle(this, i, 0, 3, 0, out go, out bandwidth);
                if (go) FetchMasks[i] |= 1; // standard
                Oracle(this, i, 0, 0, 0, out go, out bandwidth);
                if (go) FetchMasks[i] |= 2; // wide graphics
                Oracle(this, i, 0, 6, 0, out go, out bandwidth);
                if (go) FetchMasks[i] |= 4; // wide text
            }
        }
    }

    private static readonly Raster[] rasters = {
        new Raster(448, 320, 76, 0, 2),
        new Raster(448, 262, 42, 0, 2),
        new Raster(448, 312, 60, 1, 126),
        new Raster(456, 311, 59, 1, 130)
    };

    // Pure old implementation; keep this deliberately unoptimized as oracle.
    private static void Oracle(Raster raster, long cycle, long origin,
        int videoMode, int pentMode, out bool go, out int bandwidth)
    {
        if (cycle < 0) throw new ArgumentOutOfRangeException("cycle");
        long relative = (cycle - origin) % raster.FrameCycles;
        if (relative < 0) relative += raster.FrameCycles;
        long position = (relative + raster.IntCycle) % raster.FrameCycles;
        int line = (int)(position / raster.LineCycles);
        int horizontal = (int)(position % raster.LineCycles);
        bool wide = videoMode == 0 || videoMode == 2 || videoMode == 6 || videoMode == 7;
        bool text = videoMode == 6 || videoMode == 7;
        bandwidth = videoMode == 3 && pentMode != 2 ? 0 : 1;
        int start = wide ? (text ? 87 : 91) : 123;
        int end = wide ? 411 : 379;
        int first = wide ? raster.WideFirstLine : raster.StandardFirstLine;
        go = line >= first && line < first + (wide ? 200 : 192) &&
            horizontal >= start && horizontal < end;
    }

    // One 64-bit modulus to reduce an arbitrary timestamp; inner geometry is
    // bounded integer arithmetic. Not preferred if immutable lookup wins.
    private static void ReducedMath(Raster raster, long cycle, long origin,
        int videoMode, int pentMode, out bool go, out int bandwidth)
    {
        if (cycle < 0) throw new ArgumentOutOfRangeException("cycle");
        int position = (int)((cycle - origin) % raster.FrameCycles);
        if (position < 0) position += raster.FrameCycles;
        position += raster.IntCycle;
        if (position >= raster.FrameCycles) position -= raster.FrameCycles;
        int line = position / raster.LineCycles;
        int horizontal = position - line * raster.LineCycles;
        bool wide = videoMode == 0 || videoMode == 2 || videoMode == 6 || videoMode == 7;
        bool text = videoMode == 6 || videoMode == 7;
        bandwidth = videoMode == 3 && pentMode != 2 ? 0 : 1;
        int start = wide ? (text ? 87 : 91) : 123;
        int end = wide ? 411 : 379;
        int first = wide ? raster.WideFirstLine : raster.StandardFirstLine;
        go = line >= first && line < first + (wide ? 200 : 192) &&
            horizontal >= start && horizontal < end;
    }

    private static byte Gate(int videoMode)
    {
        return (byte)(videoMode == 6 || videoMode == 7 ? 4 :
            videoMode == 0 || videoMode == 2 ? 2 : 1);
    }

    private static void Lookup(Raster raster, long cycle, long origin,
        int videoMode, int pentMode, out bool go, out int bandwidth)
    {
        if (cycle < 0) throw new ArgumentOutOfRangeException("cycle");
        int position = (int)((cycle - origin) % raster.FrameCycles);
        if (position < 0) position += raster.FrameCycles;
        go = (raster.FetchMasks[position] & Gate(videoMode)) != 0;
        bandwidth = videoMode == 3 && pentMode != 2 ? 0 : 1;
    }

    // No cursor state: live raster origin normally keeps the cycle in this
    // frame. Historical/backwards/overrun values keep exact modulo fallback.
    private static void BoundedLookup(Raster raster, long cycle, long origin,
        int videoMode, int pentMode, out bool go, out int bandwidth)
    {
        if (cycle < 0) throw new ArgumentOutOfRangeException("cycle");
        long relative = cycle - origin;
        int position = relative >= 0 && relative < raster.FrameCycles ?
            (int)relative : (int)(relative % raster.FrameCycles);
        if (position < 0) position += raster.FrameCycles;
        go = (raster.FetchMasks[position] & Gate(videoMode)) != 0;
        bandwidth = videoMode == 3 && pentMode != 2 ? 0 : 1;
    }

    private sealed class Cursor
    {
        private Raster raster;
        private long origin, lastCycle;
        private int position;
        private bool valid;

        public void Invalidate() { valid = false; }

        public void Read(Raster current, long cycle, long epoch,
            int videoMode, int pentMode, out bool go, out int bandwidth)
        {
            if (cycle < 0) throw new ArgumentOutOfRangeException("cycle");
            long delta = cycle - lastCycle;
            if (valid && current == raster && origin == epoch &&
                delta >= 0 && delta < current.FrameCycles)
            {
                position += (int)delta;
                if (position >= current.FrameCycles) position -= current.FrameCycles;
            }
            else
            {
                position = (int)((cycle - epoch) % current.FrameCycles);
                if (position < 0) position += current.FrameCycles;
            }
            raster = current; origin = epoch; lastCycle = cycle; valid = true;
            go = (current.FetchMasks[position] & Gate(videoMode)) != 0;
            bandwidth = videoMode == 3 && pentMode != 2 ? 0 : 1;
        }
    }

    private static void Check(Raster raster, long cycle, long origin,
        int mode, int pent, Cursor cursor)
    {
        bool expectedGo, actualGo; int expectedBandwidth, actualBandwidth;
        Oracle(raster, cycle, origin, mode, pent, out expectedGo, out expectedBandwidth);
        ReducedMath(raster, cycle, origin, mode, pent, out actualGo, out actualBandwidth);
        Equal(expectedGo, expectedBandwidth, actualGo, actualBandwidth, "reduced");
        Lookup(raster, cycle, origin, mode, pent, out actualGo, out actualBandwidth);
        Equal(expectedGo, expectedBandwidth, actualGo, actualBandwidth, "lookup");
        cursor.Read(raster, cycle, origin, mode, pent, out actualGo, out actualBandwidth);
        Equal(expectedGo, expectedBandwidth, actualGo, actualBandwidth, "cursor");
        BoundedLookup(raster, cycle, origin, mode, pent, out actualGo, out actualBandwidth);
        Equal(expectedGo, expectedBandwidth, actualGo, actualBandwidth, "bounded");
    }

    private static void Equal(bool a, int b, bool c, int d, string label)
    {
        checks++;
        if (a != c || b != d) throw new Exception("Mismatch: " + label + " at check " + checks);
    }

    private static void Test()
    {
        var cursor = new Cursor();
        for (int r = 0; r < rasters.Length; r++)
            for (int mode = 0; mode < 8; mode++)
                for (int pent = 0; pent < 4; pent++)
                {
                    cursor.Invalidate();
                    for (int cycle = 0; cycle < rasters[r].FrameCycles; cycle++)
                        Check(rasters[r], cycle, 0, mode, pent, cursor);
                }

        long[] edges = { 0, 1, 2, 87, 91, 123, 379, 411, 447, 448, 455, 456,
            117375, 117376, 139775, 139776, 141815, 141816, 143359, 143360,
            2147483647L, 2147483648L, 4294967295L, 4294967296L,
            2224947230L, (1L << 48), long.MaxValue - 143360, long.MaxValue - 1, long.MaxValue };
        for (int r = 0; r < rasters.Length; r++)
            for (int mode = 0; mode < 8; mode++)
                for (int pent = 0; pent < 4; pent++)
                    foreach (long origin in edges)
                        foreach (long cycle in edges)
                            Check(rasters[r], cycle, origin, mode, pent, cursor);

        var random = new Random(197306);
        long evolving = 0, epoch = 0;
        for (int i = 0; i < 200000; i++)
        {
            var raster = rasters[random.Next(4)];
            switch (i % 13)
            {
                case 0: evolving = 0; cursor.Invalidate(); break; // cold/reset
                case 1: epoch = (long)random.Next() * random.Next(5000); break;
                case 2: evolving = long.MaxValue - random.Next(2000000); break;
                case 3: evolving = random.Next(600000); break; // backwards load
                case 4: evolving = epoch; break;
                case 5: evolving = epoch + raster.FrameCycles; break;
                default:
                    if (evolving < long.MaxValue - 300000)
                        evolving += random.Next(300000);
                    break;
            }
            Check(raster, evolving, epoch, random.Next(8), random.Next(4), cursor);
        }

        // Dynamic mode/pent switches on sequential cycles must not use a stale gate.
        foreach (var raster in rasters)
            for (int cycle = 0; cycle < raster.FrameCycles * 3; cycle++)
                Check(raster, cycle, raster.FrameCycles + 37,
                    random.Next(8), random.Next(4), cursor);

        for (int variant = 0; variant < 5; variant++)
        {
            bool go; int bandwidth; bool threw = false;
            try
            {
                if (variant == 0) Oracle(rasters[0], -1, 0, 0, 0, out go, out bandwidth);
                if (variant == 1) ReducedMath(rasters[0], -1, 0, 0, 0, out go, out bandwidth);
                if (variant == 2) Lookup(rasters[0], -1, 0, 0, 0, out go, out bandwidth);
                if (variant == 3) cursor.Read(rasters[0], -1, 0, 0, 0, out go, out bandwidth);
                if (variant == 4) BoundedLookup(rasters[0], -1, 0, 0, 0, out go, out bandwidth);
            }
            catch (ArgumentOutOfRangeException) { threw = true; }
            if (!threw) throw new Exception("Missing negative-cycle rejection");
            checks++;
        }
        Console.WriteLine("PASS: " + checks + " exact go/bandwidth comparisons; 4 rasters, 8 modes, 4 pent modes, 64-bit cycles/origins, resets, wraps and profile switches.");
    }

    private static double Measure(int variant, int frames, int stride, out long checksum)
    {
        var raster = rasters[0];
        var cursor = new Cursor();
        long sum = 0, cycle = 2224947230L;
        long origin = cycle - 10000;
        int count = checked(frames * raster.FrameCycles);
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < count; i++, cycle += stride)
        {
            // Real frame epoch advances as the machine begins a new frame.
            if (cycle - origin >= raster.FrameCycles) origin += raster.FrameCycles;
            bool go; int bandwidth;
            // Same dispatch overhead in each benchmark; pure hot method is not reflection.
            switch (variant)
            {
                case 0: Oracle(raster, cycle, origin, 6, 0, out go, out bandwidth); break;
                case 1: ReducedMath(raster, cycle, origin, 6, 0, out go, out bandwidth); break;
                case 2: Lookup(raster, cycle, origin, 6, 0, out go, out bandwidth); break;
                case 3: cursor.Read(raster, cycle, origin, 6, 0, out go, out bandwidth); break;
                default: BoundedLookup(raster, cycle, origin, 6, 0, out go, out bandwidth); break;
            }
            sum += go ? 1 + bandwidth : bandwidth;
        }
        timer.Stop();
        checksum = sum; sink ^= sum;
        return timer.Elapsed.TotalMilliseconds / frames;
    }

    private static void Benchmark(int frames)
    {
        if (frames < 1 || frames > 1000) throw new ArgumentOutOfRangeException("frames");
        Console.WriteLine("Pure microbenchmark, not real FXM/VM speed. " + (IntPtr.Size * 8) + "-bit; freq=" + Stopwatch.Frequency);
        int bytes = 0; foreach (var raster in rasters) bytes += raster.FetchMasks.Length;
        Console.WriteLine("Immutable table payload=" + bytes + " bytes; initialization outside measurements.");
        string[] names = { "oracle", "reduced", "lookup", "cursor", "bounded" };
        long ignored;
        for (int v = 0; v < 5; v++) Measure(v, 2, 1, out ignored);
        Console.WriteLine("round,stride,variant,ms_per_143360_calls,checksum");
        for (int round = 0; round < 4; round++)
            foreach (int stride in new[] { 1, 17 })
            {
                long expected = -1;
                for (int k = 0; k < 5; k++)
                {
                    int v = (round & 1) == 0 ? k : 4 - k;
                    long sum; double value = Measure(v, frames, stride, out sum);
                    if (expected != -1 && expected != sum) throw new Exception("Benchmark checksum differs");
                    expected = sum;
                    Console.WriteLine(round + "," + stride + "," + names[v] + "," +
                        value.ToString("F6", CultureInfo.InvariantCulture) + "," + sum);
                }
            }
        GC.KeepAlive(sink);
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] == "--test") Test();
            else if (args[0] == "--bench") Benchmark(args.Length > 1 ? int.Parse(args[1]) : 32);
            else throw new ArgumentException("Use --test or --bench [frames]");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
