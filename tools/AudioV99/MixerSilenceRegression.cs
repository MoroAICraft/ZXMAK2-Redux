using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;

// Source-level, device-free regression. Compile with IFrameSound.cs, the fixed
// FrameSound.cs and an unmodified baseline whose FrameSound type/constructors
// have only been renamed BaselineFrameSound. Does not open Windows audio,
// touch guest media or claim real-machine playback acceptance.
internal static class MixerSilenceRegression
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static long comparedSamples;
    private static int cases;
    private static uint noise = 0x5A17C3E9;

    private sealed class Pair
    {
        internal readonly int Rate;
        internal readonly bool Modern;
        internal readonly uint[][] Sources;
        internal readonly BaselineFrameSound Before;
        internal readonly FrameSound After;

        internal Pair(int rate, bool modern, int master, int[] gains)
        {
            Rate = rate;
            Modern = modern;
            Sources = new uint[gains.Length][];
            for (int i = 0; i < Sources.Length; i++)
                Sources[i] = new uint[(int)(rate / 50D + 0.5D)];
            Before = new BaselineFrameSound(rate, Sources, true, master, gains, modern);
            After = new FrameSound(rate, Sources, true, master, gains, modern);
        }

        internal void Compare(string label, int frame)
        {
            Before.Refresh();
            After.Refresh();
            uint[] before = Before.GetBuffer();
            uint[] after = After.GetBuffer();
            Check(before.Length == after.Length, label + " output length");
            for (int i = 0; i < before.Length; i++)
            {
                if (before[i] != after[i])
                    throw new Exception(String.Format(CultureInfo.InvariantCulture,
                        "PCM mismatch {0}, frame={1}, sample={2}, before={3:X8}, after={4:X8}",
                        label, frame, i, before[i], after[i]));
            }
            comparedSamples += before.Length;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static uint Pack(int left, int right)
    {
        return (uint)(ushort)(short)left | ((uint)(ushort)(short)right << 16);
    }

    private static double State(object mixer, bool modern, bool right)
    {
        string field = modern
            ? (right ? "_wideOutputRight" : "_wideOutputLeft")
            : (right ? "_dcPreviousOutputRight" : "_dcPreviousOutputLeft");
        return Convert.ToDouble(mixer.GetType().GetField(field, Private).GetValue(mixer));
    }

    private static bool Subnormal(double value, bool modern)
    {
        return value != 0 && Math.Abs(value) <
            (modern ? 2.2250738585072014E-308 : 1.1754943508222875E-38);
    }

    private static void Fill(Pair pair, int phase, int frame, int pattern)
    {
        int length = pair.Sources[0].Length;
        for (int i = 0; i < length; i++)
        {
            long n = (long)frame * length + i;
            int left = 0, right = 0;
            if (phase == 0)
            {
                // A real edge after a zero-initialized first frame excites both
                // filters. A constant first frame alone would prime away its DC.
                left = i < length / 2 ? 9000 : -11000;
                right = i < length / 3 ? -17000 : 5000;
            }
            else if (phase == 1 && pattern == 3)
            {
                // One channel stays active while the other enters a denormal
                // tail. Stereo music need not mask a silent-channel regression.
                right = (int)(3000 * Math.Sin(2 * Math.PI * 997 * n / pair.Rate));
            }
            else if (phase == 2)
            {
                noise = unchecked(noise * 1664525 + 1013904223);
                left = (int)(11000 * Math.Sin(2 * Math.PI * 83 * n / pair.Rate)) +
                    (int)(noise >> 23) - 256;
                right = (int)(9000 * Math.Sin(2 * Math.PI * 7001 * n / pair.Rate)) +
                    (((n / 23) & 1) == 0 ? 700 : -700);
            }
            if (pattern == 1) right = 0;
            if (pattern == 2) left = 0;
            pair.Sources[0][i] = Pack(left, right);
            // Preserve the common idle PSG DC offset, rather than pretending
            // every inactive renderer returns signed zero.
            pair.Sources[1][i] = Pack(-32768, -32768);
            pair.Sources[2][i] = phase == 2
                ? Pack((n & 7) < 4 ? 1 : -1, (n & 15) < 8 ? -2 : 2)
                : 0;
        }
    }

    private static void Matrix()
    {
        int[][] gains = {
            new[] {100, 100, 100}, new[] {73, 140, 200},
            new[] {140, 50, 100}, new[] {100, 0, 35}
        };
        int[] masters = {100, 137, 50, 200};
        foreach (int rate in new[] {22050, 44100, 48000, 96000})
        foreach (bool modern in new[] {false, true})
        for (int pattern = 0; pattern < 4; pattern++)
        {
            var pair = new Pair(rate, modern, masters[pattern], gains[pattern]);
            string label = String.Format(CultureInfo.InvariantCulture,
                "rate={0} modern={1} pattern={2} master={3}",
                rate, modern, pattern, masters[pattern]);
            Fill(pair, 1, 0, 0);
            pair.Compare(label + " prime", 0);
            Fill(pair, 0, 0, pattern);
            pair.Compare(label + " transient", 0);
            for (int frame = 0; frame < 40 * 50; frame++)
            {
                Fill(pair, 1, frame, pattern);
                pair.Compare(label + " quiet", frame);
            }
            double beforeL = State(pair.Before, modern, false);
            double beforeR = State(pair.Before, modern, true);
            double afterL = State(pair.After, modern, false);
            double afterR = State(pair.After, modern, true);
            Check(!Subnormal(afterL, modern) && !Subnormal(afterR, modern),
                label + " fixed output state remained subnormal");
            if (pattern == 0)
                Check(afterL == 0 && afterR == 0, label + " settled stereo state not zero");
            if (pattern == 1 || pattern == 3)
                Check(afterL == 0, label + " left tail not zero");
            if (pattern == 2)
                Check(afterR == 0, label + " right tail not zero");
            for (int frame = 0; frame < 100; frame++)
            {
                Fill(pair, 2, frame, pattern);
                pair.Compare(label + " resumed music", frame);
            }
            Console.WriteLine("EXACT_PCM {0}: 40s quiet + resumed music; oldTail=({1:R},{2:R}) newTail=({3:R},{4:R})",
                label, beforeL, beforeR, afterL, afterR);
            cases++;
        }
    }

    private static void LowLevelAndDiscard()
    {
        foreach (int rate in new[] {22050, 44100, 48000, 96000})
        foreach (bool modern in new[] {false, true})
        {
            var pair = new Pair(rate, modern, 200, new[] {200});
            for (int frame = 0; frame < 100; frame++)
            {
                for (int i = 0; i < pair.Sources[0].Length; i++)
                {
                    int v = ((i + frame) % 3) - 1;
                    pair.Sources[0][i] = Pack(v, -v);
                }
                pair.Compare("near-one-LSB", frame);
                if (frame == 40)
                {
                    // An unconsumed frame intentionally resets/reprimes DC
                    // history. Denormal cleanup must not disturb that contract.
                    pair.Before.Refresh();
                    pair.After.Refresh();
                }
            }
            Console.WriteLine("EXACT_PCM near-one-LSB + discarded-frame: rate={0} modern={1}", rate, modern);
            cases++;
        }
        var dry = new FrameSound(44100, new[] {new uint[882]}, false, 100, null, false);
        dry.Refresh();
        Check(dry.GetBuffer()[0] == 0, "legacy no-DC path changed");
    }

    private static double Measure(IFrameSound mixer, int frames)
    {
        var watch = Stopwatch.StartNew();
        for (int frame = 0; frame < frames; frame++)
        {
            mixer.Refresh();
            mixer.GetBuffer();
        }
        watch.Stop();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static void Benchmark()
    {
        foreach (bool modern in new[] {false, true})
        {
            var pair = new Pair(44100, modern, 100, new[] {100});
            pair.Compare("benchmark prime", 0);
            pair.Sources[0][400] = Pack(12000, -12000);
            pair.Compare("benchmark transient", 0);
            Array.Clear(pair.Sources[0], 0, pair.Sources[0].Length);
            Measure(pair.Before, 40 * 50);
            Measure(pair.After, 40 * 50);
            for (int run = 0; run < 5; run++)
            {
                double before, after;
                if ((run & 1) == 0)
                {
                    before = Measure(pair.Before, 500);
                    after = Measure(pair.After, 500);
                }
                else
                {
                    after = Measure(pair.After, 500);
                    before = Measure(pair.Before, 500);
                }
                Console.WriteLine("COST modern={0} run={1} frames=500 baseline_ms={2:F3} fixed_ms={3:F3}",
                    modern, run, before, after);
            }
        }
        Console.WriteLine("LIMIT: isolated source-level x86/.NET mixer CPU cost; not guest timing, sound-device latency or a Windows 7 playback test.");
    }

    private static int Main(string[] args)
    {
        System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            bool benchOnly = args.Length > 0 && args[0] == "bench";
            if (!benchOnly)
            {
                Matrix();
                LowLevelAndDiscard();
                Console.WriteLine("PASS exact packed stereo samples={0} cases={1}", comparedSamples, cases);
            }
            if (benchOnly || (args.Length > 0 && args[0] == "all")) Benchmark();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
