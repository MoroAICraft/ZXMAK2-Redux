using System;

namespace ZXMAK2.Hardware.TsConf
{
    // One writer/reader on the emulation thread. The ESP models queued time;
    // this sink consumes the same stream once per 50 Hz Present, never per I/O.
    internal sealed class Vdac4LxAudio
    {
        private const int Capacity = 65536, Mask = Capacity - 1; // 256 KiB stereo PCM16
        private uint[] queue, output;
        private Vdac4Dac dac;
        private uint noise;
        private int rate, channels, head, count, phase, previousHz, startupMs;
        private long sourceIndex;

        internal bool Active { get { return rate != 0; } }
        internal int QueuedFrames { get { return count; } }
        internal uint[] Pcm { get; private set; }
        internal int Underruns { get; private set; }

        internal bool Open(int rate, int channels)
        {
            if (!BitConverter.IsLittleEndian || rate < 8000 || rate > 96000 ||
                (channels != 1 && channels != 2)) return false;
            Close();
            if (queue == null) queue = new uint[Capacity];
            this.rate = rate;
            this.channels = channels;
            dac = new Vdac4Dac();
            noise = 0x6D2B79F5u;
            // BOING estimates half of a 1152-frame in-flight block at 22050 Hz.
            // This approximates the part NOT included in the simulated FIFO.
            startupMs = 576000 / rate;
            return true;
        }

        internal void Close()
        {
            rate = channels = head = count = phase = previousHz = startupMs = 0;
            sourceIndex = 0;
            Underruns = 0;
            Pcm = null;
            dac = null;
        }

        // Firmware 0.1.203 pcmWrite: clamp, triangular dither, nearest PCM16.
        // Silent samples do not advance the generator. Volume is applied in the DAC.
        private static ushort Encode(float value, ref uint seed)
        {
            if (value == 0) return 0;
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            float scaled = Math.Max(-1f, Math.Min(1f, value)) * 32767f;
            scaled += ((int)(seed & 65535) - (int)(seed >> 16)) * (1f / 65536f);
            scaled = Math.Max(-32768f, Math.Min(32767f, scaled));
            return unchecked((ushort)((int)(scaled + 32768.5f) - 32768));
        }

        // Offset in bytes, frames in source samples per channel. All or nothing:
        // an invalid packet cannot advance the FIFO or change the dither sequence.
        internal bool Write(byte[] data, int offset, int frames)
        {
            if (!Active || data == null || offset < 0 || frames <= 0 ||
                frames > Capacity - count || offset > data.Length - frames * channels * 4)
                return false;
            uint seed = noise;
            for (int i = 0; i < frames; i++, offset += channels * 4)
            {
                float l = BitConverter.ToSingle(data, offset);
                float r = channels == 1 ? l : BitConverter.ToSingle(data, offset + 4);
                if (float.IsNaN(l) || float.IsNaN(r) || float.IsInfinity(l) || float.IsInfinity(r))
                    return false;
                uint low = Encode(l, ref seed);
                queue[(head + count + i) & Mask] = low | ((uint)Encode(r, ref seed) << 16);
            }
            noise = seed;
            count += frames;
            return true;
        }

        internal void Render(int sampleRate, int volume)
        {
            Pcm = null;
            if (!Active || sampleRate < 8000 || sampleRate > 384000) return;
            int frames = (sampleRate + 25) / 50;
            if (output == null || output.Length != frames) output = new uint[frames];
            // Match FrameSound's fixed block length even for rates not divisible by 50.
            int hz = frames * 50;
            if (previousHz != 0 && previousHz != hz) phase = (int)((long)phase * hz / previousHz);
            previousHz = hz;
            volume = Math.Max(0, Math.Min(255, volume));
            int i = 0;
            if (startupMs > 0)
            {
                int delay = Math.Min(20, startupMs);
                i = (hz * delay + 500) / 1000;
                startupMs -= delay;
                Array.Clear(output, 0, i);
            }
            for (; i < frames; i++)
            {
                int consume = (phase + rate) / hz;
                if (count < Math.Max(1, consume))
                {
                    Underruns++;
                    Array.Clear(output, i, frames - i);
                    head = count = phase = 0;
                    dac.Clear();
                    break;
                }
                uint current = queue[head];
                uint next = count > 1 ? queue[(head + 1) & Mask] : current;
                output[i] = dac.Convert(current, next, sourceIndex, phase, rate, hz, volume);
                phase += rate - consume * hz;
                sourceIndex += consume;
                head = (head + consume) & Mask;
                count -= consume;
            }
            Pcm = output;
        }
    }
}
