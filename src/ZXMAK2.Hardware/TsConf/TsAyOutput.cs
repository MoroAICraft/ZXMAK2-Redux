using System;

namespace ZXMAK2.Hardware.TsConf
{
    // Band-limit the transitions of the internal TS-Conf AY before sampling
    // them at the host rate. No work per tick when the DAC level is unchanged.
    internal sealed class TsAyOutput
    {
        private const int Taps = 32;
        // At 44.1 kHz there are 882 / 4375 = 126 / 625 samples per AY tick.
        private const int Phases = 625;
        private const int Bits = 14;
        private const int Unit = 1 << Bits;
        private static readonly int[] kernel = BuildKernel();

        // Interleaved L/R changes. All positions and the carry length stay in stereo frames.
        private readonly int[] changes;
        private readonly int bias;
        private readonly int samples;
        private int lastLeft, lastRight;
        private int sumLeft, sumRight, pending;

        internal TsAyOutput(int frameSamples, int midpoint)
        {
            samples = frameSamples;
            bias = midpoint;
            // An OUT in the final CPU instruction may land in the next frame.
            changes = new int[2 * (samples * 2 + Taps)];
        }

        // Integrate a Blackman-windowed sinc over fractional sample intervals.
        // Cutoff 0.42 cycles/sample. Round the cumulative area, not each tap,
        // so every phase sums to precisely one and long notes cannot drift.
        private static int[] BuildKernel()
        {
            int length = Taps * Phases;
            var area = new double[length + 1];
            for (int i = 0; i < length; ++i)
            {
                double x = (i + 0.5) / Phases - Taps * 0.5;
                double a = 2 * Math.PI * x / Taps;
                double w = 0.42 + 0.5 * Math.Cos(a) + 0.08 * Math.Cos(2 * a);
                area[i + 1] = area[i] + w * Math.Sin(0.84 * Math.PI * x) / (Math.PI * x);
            }
            var result = new int[length];
            for (int phase = 0; phase < Phases; ++phase)
            {
                int prev = 0;
                for (int j = 0; j < Taps; ++j)
                {
                    int next = j == Taps - 1 ? Unit :
                        (int)Math.Round(Unit * area[(j + 1) * Phases - phase] / area[length]);
                    result[phase * Taps + j] = next - prev;
                    prev = next;
                }
            }
            return result;
        }

        internal void Change(double time, ushort l, ushort r)
        {
            int dl = l - lastLeft, dr = r - lastRight;
            if ((dl | dr) == 0) return;
            int at = (int)(time * (samples * Phases) + 0.5);
            // The bus can only queue this frame and the following one.
            if ((uint)at > (uint)(2 * samples * Phases))
                at = at < 0 ? 0 : 2 * samples * Phases;
            int i = at / Phases, k = (at - i * Phases) * Taps;
            if (i + Taps > pending) pending = i + Taps;
            lastLeft = l;
            lastRight = r;
            var buf = changes;
            var coeff = kernel;
            // Four adjacent taps per iteration, with the original 32 coefficients.
            int pos = 2 * i;
            for (int end = k + Taps; k < end; k += 4, pos += 8)
            {
                int scale = coeff[k];
                buf[pos] += dl * scale;
                buf[pos + 1] += dr * scale;
                scale = coeff[k + 1];
                buf[pos + 2] += dl * scale;
                buf[pos + 3] += dr * scale;
                scale = coeff[k + 2];
                buf[pos + 4] += dl * scale;
                buf[pos + 5] += dr * scale;
                scale = coeff[k + 3];
                buf[pos + 6] += dl * scale;
                buf[pos + 7] += dr * scale;
            }
        }

        // The mixer removes DC. Center on the available DAC range to leave
        // headroom on both sides of a step, including below the zero level.
        private int Sample(int value)
        {
            int s = ((value + Unit / 2) >> Bits) - bias;
            return s < -32768 ? -32768 : s > 32767 ? 32767 : s;
        }

        internal void Finish(uint[] output)
        {
            int l = sumLeft, r = sumRight;
            int active = Math.Min(pending, samples);
            for (int i = 0; i < active; ++i)
            {
                l += changes[i * 2];
                r += changes[i * 2 + 1];
                output[i] = (uint)(ushort)Sample(l) | ((uint)(ushort)Sample(r) << 16);
            }
            // No transitions beyond the last queued tap. Hold the integrated
            // stereo level, including its bias, even across a completely idle frame.
            if (active < samples)
            {
                uint held = (uint)(ushort)Sample(l) | ((uint)(ushort)Sample(r) << 16);
                for (int i = active; i < samples; ++i) output[i] = held;
            }
            sumLeft = l;
            sumRight = r;
            if (pending == 0) return;
            int tail = Math.Max(0, pending - samples);
            if (tail > 0) Array.Copy(changes, 2 * samples, changes, 0, 2 * tail);
            Array.Clear(changes, 2 * tail, 2 * (pending - tail));
            pending = tail;
        }
    }
}