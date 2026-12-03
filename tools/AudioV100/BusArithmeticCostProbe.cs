// Pure-memory experiment only; no product code, files, device or media access.
// x86 .NET4: csc /nologo /optimize+ /platform:x86 /out:... this-file.cs
// --test: exact reference-identity and clock arithmetic comparisons.
// --bench [iterations]: bounded paired microbenchmarks on an otherwise idle host.
using System;
using System.Diagnostics;
using System.Globalization;

internal static class BusArithmeticCostProbe
{
    private static long checks, sink;

    private static int ReferenceIndex(byte[][] array, byte[] value)
    {
        if (array == null) throw new ArgumentNullException("array");
        for (int i = 0; i < array.Length; i++)
            if (ReferenceEquals(array[i], value)) return i;
        return -1;
    }

    private sealed class State
    {
        public long Tact, Remainder;
        public int Current, Maximum;
    }

    // Accepted SynchronizeCpuClock arithmetic, including unchecked overflow.
    private static void Original(State state, long elapsed)
    {
        if (elapsed < 0) throw new InvalidOperationException("Negative elapsed");
        state.Remainder = unchecked(state.Remainder + elapsed * (state.Maximum - state.Current));
        state.Tact = unchecked(state.Tact + state.Remainder / state.Current);
        state.Remainder %= state.Current;
    }

    // Exact signed division by positive powers of two, not the incorrect
    // arithmetic-shift/floor approximation for negative accumulators.
    private static void PowerOfTwo(State state, long elapsed)
    {
        if (elapsed < 0) throw new InvalidOperationException("Negative elapsed");
        long total = unchecked(state.Remainder + elapsed * (state.Maximum - state.Current));
        long quotient;
        switch (state.Current)
        {
            case 1: quotient = total; state.Remainder = 0; break;
            case 2:
                quotient = (total + ((total >> 63) & 1)) >> 1;
                state.Remainder = unchecked(total - (quotient << 1)); break;
            case 4:
                quotient = (total + ((total >> 63) & 3)) >> 2;
                state.Remainder = unchecked(total - (quotient << 2)); break;
            case 8:
                quotient = (total + ((total >> 63) & 7)) >> 3;
                state.Remainder = unchecked(total - (quotient << 3)); break;
            case 16:
                quotient = (total + ((total >> 63) & 15)) >> 4;
                state.Remainder = unchecked(total - (quotient << 4)); break;
            default:
                quotient = total / state.Current;
                state.Remainder = total % state.Current; break;
        }
        state.Tact = unchecked(state.Tact + quotient);
    }

    // Alternative normal-Evo fast path with a deliberately narrow proof bound.
    // Original accumulator product cannot overflow for elapsed <= int.MaxValue
    // and ratios <=16. Fallback preserves all other controllers/extreme inputs.
    private static void ExactIntegralRatio(State state, long elapsed)
    {
        if (state.Remainder == 0 && elapsed >= 0 && elapsed <= int.MaxValue &&
            state.Maximum == 8)
        {
            if (state.Current == 4) { state.Tact = unchecked(state.Tact + elapsed); return; }
            if (state.Current == 2) { state.Tact = unchecked(state.Tact + elapsed * 3); return; }
            if (state.Current == 1) { state.Tact = unchecked(state.Tact + elapsed * 7); return; }
        }
        Original(state, elapsed);
    }

    private static void CheckClock(long elapsed, long remainder, long tact, int current, int maximum)
    {
        var a = new State { Tact = tact, Remainder = remainder, Current = current, Maximum = maximum };
        var b = new State { Tact = tact, Remainder = remainder, Current = current, Maximum = maximum };
        var c = new State { Tact = tact, Remainder = remainder, Current = current, Maximum = maximum };
        Original(a, elapsed); PowerOfTwo(b, elapsed); ExactIntegralRatio(c, elapsed);
        checks += 2;
        if (a.Tact != b.Tact || a.Remainder != b.Remainder || a.Tact != c.Tact || a.Remainder != c.Remainder)
            throw new Exception("Clock mismatch e=" + elapsed + " r=" + remainder + " ratio=" + current + "/" + maximum);
    }

    private static void CheckReference(byte[][] array, byte[] value)
    {
        int original = Array.IndexOf(array, value), candidate = ReferenceIndex(array, value);
        checks++;
        if (original != candidate) throw new Exception("Reference comparison mismatch");
    }

    private static long RandomBits(Random random)
    {
        return unchecked(((long)random.Next() << 33) ^ ((long)random.Next() << 2) ^ random.Next(4));
    }

    private static void Test()
    {
        var random = new Random(310019);
        foreach (int length in new[] { 0, 1, 8, 32, 65 })
        {
            var array = new byte[length][];
            for (int i = 0; i < length; i++) array[i] = new byte[] { 1, 2, 3 };
            CheckReference(array, null); CheckReference(array, new byte[] { 1, 2, 3 });
            for (int i = 0; i < length; i++) CheckReference(array, array[i]);
            for (int trial = 0; trial < 10000; trial++)
            {
                if (length != 0)
                {
                    int at = random.Next(length);
                    array[at] = random.Next(3) == 0 ? null :
                        random.Next(2) == 0 ? array[random.Next(length)] : new byte[] { 1, 2, 3 };
                }
                CheckReference(array, null); CheckReference(array, new byte[] { 1, 2, 3 });
                if (length != 0) CheckReference(array, array[random.Next(length)]);
            }
        }

        long[] edges = { 0, 1, 2, 3, 4, 7, 8, 15, 16, 31, 128, 65535, 143360,
            int.MaxValue, (long)int.MaxValue + 1, (1L << 48), long.MaxValue / 2,
            long.MaxValue / 4, long.MaxValue - 1, long.MaxValue };
        long[] remnants = { long.MinValue, long.MinValue + 1, -17, -16, -15, -4, -3, -2, -1,
            0, 1, 2, 3, 4, 15, 16, 17, long.MaxValue - 1, long.MaxValue };
        for (int maximum = 1; maximum <= 16; maximum++)
            for (int current = 1; current <= maximum; current++)
                foreach (long elapsed in edges)
                    foreach (long remainder in remnants)
                        CheckClock(elapsed, remainder, long.MaxValue - 33, current, maximum);

        for (int i = 0; i < 200000; i++)
        {
            int maximum = random.Next(1, 17), current = random.Next(1, maximum + 1);
            CheckClock(RandomBits(random) & long.MaxValue, RandomBits(random), RandomBits(random), current, maximum);
        }

        // Long stateful sequence including fractional controllers and live ratio changes.
        var a = new State(); var b = new State(); var c = new State();
        for (int i = 0; i < 500000; i++)
        {
            if (i % 91 == 0)
            {
                int maximum = random.Next(1, 17), current = random.Next(1, maximum + 1);
                a.Maximum = b.Maximum = c.Maximum = maximum;
                a.Current = b.Current = c.Current = current;
                a.Remainder = b.Remainder = c.Remainder = 0;
            }
            long elapsed = random.Next(19);
            Original(a, elapsed); PowerOfTwo(b, elapsed); ExactIntegralRatio(c, elapsed);
            checks += 2;
            if (a.Tact != b.Tact || a.Remainder != b.Remainder || a.Tact != c.Tact || a.Remainder != c.Remainder)
                throw new Exception("Stateful clock mismatch");
        }
        for (int variant = 0; variant < 3; variant++)
        {
            bool threw = false;
            try
            {
                var state = new State { Current = 4, Maximum = 8 };
                if (variant == 0) Original(state, -1);
                if (variant == 1) PowerOfTwo(state, -1);
                if (variant == 2) ExactIntegralRatio(state, -1);
            }
            catch (InvalidOperationException) { threw = true; }
            if (!threw) throw new Exception("Negative clock elapsed accepted");
            checks++;
        }
        Console.WriteLine("PASS: " + checks + " reference/clock comparisons; ratios1..16, overflow/sign/extreme cases, stateful ratio switches.");
    }

    private static double MeasureReference(bool candidate, int hit, int iterations, out long checksum)
    {
        var rom = new byte[32][];
        for (int i = 0; i < rom.Length; i++) rom[i] = new byte[16384];
        byte[] value = hit < 0 ? new byte[16384] : rom[hit];
        long sum = 0;
        var timer = Stopwatch.StartNew();
        if (candidate)
            for (int i = 0; i < iterations; i++) sum += ReferenceIndex(rom, value);
        else
            for (int i = 0; i < iterations; i++) sum += Array.IndexOf(rom, value);
        timer.Stop(); checksum = sum; sink ^= sum;
        return timer.Elapsed.TotalMilliseconds * 1000000D / iterations;
    }

    private static double MeasureClock(int variant, int current, int maximum, int iterations, out long checksum)
    {
        var state = new State { Current = current, Maximum = maximum, Tact = 2224947230L };
        var timer = Stopwatch.StartNew();
        // Realistic small elapsed deltas; include zero synchronization calls.
        for (int i = 0; i < iterations; i++)
        {
            long elapsed = i & 7;
            if (variant == 0) Original(state, elapsed);
            else if (variant == 1) PowerOfTwo(state, elapsed);
            else ExactIntegralRatio(state, elapsed);
        }
        timer.Stop(); checksum = state.Tact ^ state.Remainder; sink ^= checksum;
        return timer.Elapsed.TotalMilliseconds * 1000000D / iterations;
    }

    private static void Benchmark(int iterations)
    {
        if (iterations < 100 || iterations > 10000000) throw new ArgumentOutOfRangeException("iterations");
        Console.WriteLine("Pure arithmetic microbenchmark; not full VM; bits=" + (IntPtr.Size * 8));
        long ignored;
        MeasureReference(false, -1, 1000, out ignored); MeasureReference(true, -1, 1000, out ignored);
        for (int v = 0; v < 3; v++) MeasureClock(v, 4, 8, 1000, out ignored);
        Console.WriteLine("round,kind,input,variant,ns_per_call,checksum");
        for (int round = 0; round < 4; round++)
        {
            foreach (int hit in new[] { -1, 0, 15, 31 })
            {
                long expected = long.MinValue;
                for (int k = 0; k < 2; k++)
                {
                    int variant = (round & 1) == 0 ? k : 1 - k;
                    long sum; double value = MeasureReference(variant != 0, hit, iterations, out sum);
                    if (expected != long.MinValue && sum != expected) throw new Exception("Reference bench checksum mismatch");
                    expected = sum;
                    Console.WriteLine(round + ",rom," + hit + "," + (variant == 0 ? "Array.IndexOf" : "ReferenceLoop") + "," + value.ToString("F4", CultureInfo.InvariantCulture) + "," + sum);
                }
            }
            foreach (int current in new[] { 1, 2, 4, 3 })
            {
                long expected = long.MinValue;
                for (int k = 0; k < 3; k++)
                {
                    int variant = (round & 1) == 0 ? k : 2 - k;
                    long sum; double value = MeasureClock(variant, current, 8, iterations, out sum);
                    if (expected != long.MinValue && sum != expected) throw new Exception("Clock bench checksum mismatch");
                    expected = sum;
                    Console.WriteLine(round + ",clock," + current + "/8," + variant + "," + value.ToString("F4", CultureInfo.InvariantCulture) + "," + sum);
                }
            }
        }
        GC.KeepAlive(sink);
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] == "--test") Test();
            else if (args[0] == "--bench") Benchmark(args.Length > 1 ? int.Parse(args[1]) : 500000);
            else throw new ArgumentException("Use --test or --bench [iterations]");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
