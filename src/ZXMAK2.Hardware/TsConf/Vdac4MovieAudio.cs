using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Movie
    {
        private readonly byte[] aviHeader = new byte[65536];
        private readonly byte[] pcm = new byte[2<<20];
        private readonly int sampleRate;
        private readonly uint[] output;
        private int headerEnd, hz, stride, channels, bits, first, available, fraction;
        internal int Volume { get; set; }
        private int held;
        private long repeatAt;
        private const int StartMs = 60, SyncMs = 30, AlignMs = 8, MaxDropMs = 250;
        private long sourceFrames, startDelayUs;
        private uint originFrame, originBytes;
        private int syncIn;
        private bool pausedByStatus, seeking, align;
        internal byte AudioState { get; private set; }
        internal uint[] Pcm { get; private set; }

        private void ResetSound()
        {
            first = available = fraction = 0;
            sourceFrames = startDelayUs = 0;
            originFrame = originBytes = 0;
            pausedByStatus = seeking = false;
            align = true;
            syncIn = 0;
            AudioState = (byte)(stride == 0 ? 0 : 1);
            Pcm = null;
            dac.Clear();
        }

        private static int Short(byte[] bytes, int i) { return bytes[i] | bytes[i+1]<<8; }

        // VC_HDR: the header is delivered separately while CPURESET is asserted.
        // Preserve the format, but no old samples, across a seek in this file.
        internal bool Header(uint offset, bool final, byte[] input, int at, int n)
        {
            if (n > 512 || offset > aviHeader.Length-n) return false;
            if (offset == 0) { headerEnd = stride = 0; ResetSound(); }
            if (offset != headerEnd) return false;
            Buffer.BlockCopy(input,at,aviHeader,headerEnd,n);
            headerEnd += n;
            if (!final) return true;
            bool audio = false;
            for (int p=0; p<=headerEnd-8; )
            {
                uint id = Dword(aviHeader,p), count = Dword(aviHeader,p+4);
                p += 8;
                if (id == Riff || id == List) { p += 4; continue; }
                if (count > headerEnd-p) break;
                if (id == 0x68727473) audio = count >= 4 && Dword(aviHeader,p) == 0x73647561; // strh/auds
                if (id == 0x66727473 && audio && count >= 16) // strf
                {
                    channels = Short(aviHeader,p+2);
                    hz = (int)Dword(aviHeader,p+4);
                    int align = Short(aviHeader,p+12);
                    bits = Short(aviHeader,p+14);
                    if (Short(aviHeader,p) == 1 && (channels == 1 || channels == 2) &&
                        hz >= 1000 && hz <= 192000 && (bits == 8 || bits == 16) && align == channels*bits/8)
                    {
                        stride = align;
                        AudioState = 1;
                    }
                    else AudioState = 3;
                    break;
                }
                p += (int)((count+1)&~1u);
            }
            return true;
        }

        private void QueueSound(int from, int count)
        {
            if (stride == 0 || AudioState == 3) return;
            if (count > pcm.Length-available)
            {
                AudioState = 3;
                available = 0;
                return;
            }
            int at = (first+available)&Mask;
            int part = Math.Min(pcm.Length-at,count);
            Buffer.BlockCopy(fifo,from,pcm,at,part);
            if (count > part) Buffer.BlockCopy(fifo,from+part,pcm,0,count-part);
            available += count;
        }

        private int Sample(int offset)
        {
            int p = (first+offset)&Mask;
            return bits == 8 ? (pcm[p]-128)<<8 : (short)Short(pcm,p);
        }

        private readonly Vdac4Dac dac = new Vdac4Dac();
        private uint MoviePair(int offset)
        {
            int l=Sample(offset), r=channels==1 ? l : Sample(offset+bits/8);
            return (uint)(ushort)l | (uint)(ushort)r<<16;
        }

        private void Consume(int frames)
        {
            first = (first+frames*stride)&Mask;
            available -= frames*stride;
            sourceFrames += frames;
        }

        // VIDEO.ELF uses the displayed slots as its master clock. The host
        // requests complete 20 ms frames, not an ESP DMA descriptor. Account
        // for the initial wait for PCM once, never for a later SD stall.
        private bool AudioReady()
        {
            int reserve = (hz*StartMs+999)/1000;
            long elapsedUs = (Slots-1L)*period + Math.Min(accumulator,period);
            long videoUs = (long)originFrame*period + elapsedUs;
            long audioUs = (sourceFrames+originBytes/stride)*1000000L/hz;
            if (AudioState == 1)
            {
                if (available/stride < reserve) return false;
                startDelayUs = Math.Min(40000,elapsedUs);
                AudioState = 2;
            }
            long delta = audioUs + startDelayUs - videoUs;
            // If picture delivery stops, hold the unread audio. Silence does
            // not consume the ring or advance the source clock.
            if (delta > (align ? AlignMs : SyncMs)*1000L) return false;
            if (align || --syncIn <= 0)
            {
                int limit = align ? AlignMs : SyncMs;
                align = false;
                syncIn = 5; // check for late audio every 100 ms
                if (delta < -limit*1000L && available/stride > reserve)
                {
                    int drop = (int)(Math.Min(-delta,MaxDropMs*1000L)*hz/1000000);
                    Consume(Math.Min(drop,available/stride-reserve));
                }
            }
            return true;
        }

        private void PlaySound()
        {
            Pcm = null;
            // vp_pace presents the first frame immediately and holds one
            // extra tick. Align PCM to the regular slots. Otherwise the first
            // complete audio chunk can run out before the second video frame.
            if (control != 0 || pausedByStatus || seeking) { align = true; return; }
            if (Slots == 0 || skip || stride == 0 || available < stride || !AudioReady()) return;
            int i = 0;
            for (; i<output.Length && available >= stride; i++)
            {
                uint pair = MoviePair(0);
                uint next = available>=2*stride && fraction!=0 ? MoviePair(stride) : pair;
                output[i] = dac.Convert(pair,next,sourceFrames,fraction,hz,sampleRate,Volume);
                fraction += hz;
                while (fraction >= sampleRate)
                {
                    fraction -= sampleRate;
                    if (available < stride) continue;
                    Consume(1);
                }
            }
            if (i < output.Length) Array.Clear(output,i,output.Length-i);
            Pcm = output;
        }

        internal void Status(int flags, uint origin, uint total, uint usFrame, uint audioBase, long clock)
        {
            pausedByStatus = (flags & 1) != 0;
            seeking = (flags & 8) != 0;
            if (pausedByStatus || seeking) Pcm = null;
            originFrame = origin;
            originBytes = audioBase;
            if (usFrame >= 1000 && usFrame <= 1000000) period = (int)usFrame;
            int key = flags & 96;
            if ((key == 32 || key == 64) && (key != held || clock >= repeatAt))
            {
                Volume = Math.Max(0,Math.Min(255,Volume+(key == 32 ? 16 : -16)));
                repeatAt = clock+(key == held ? 150L : 400L)*28000;
            }
            held = key;
            panel = (flags & 2) == 0 ? null : ((flags & 1) != 0 ? "II    " : ">     ") +
                (origin+Slots) + " / " + total + "      VOL " + (Volume*100/255) + "%";
        }
    }
}
