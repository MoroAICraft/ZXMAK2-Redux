using System;

namespace ZXMAK2.Hardware.TsConf
{
    // Bounded model of the PCM WAV stream handled by PLAYER + MP3.ELF.
    // Z80 supplies the file, including the header. No host paths or worker.
    internal sealed partial class Vdac4Player
    {
        private const int Capacity = 128*1024, Mask = Capacity-1;
        private const int StartBytes = 96*1024, Refill = 48*1024;
        internal readonly Vdac4Dac Dac=new Vdac4Dac();
        private byte[] ring;
        private uint[] pcm;
        private int head, count, threshold, phase, skip, width, align;
        private long total, received, begin, end, position;
        internal int State { get; private set; } // 0 stopped, 1 playing, 2 draining
        internal int Rate { get; private set; }
        internal int Channels { get; private set; }
        internal bool Finished { get; private set; }
        internal bool Decoded { get; private set; }
        internal bool Paused { get; private set; }
        internal int Errors { get; private set; }
        internal int Underruns { get; private set; }
        internal int Free { get { return kind==0 ? Capacity-count : kind==13 || Format!=1 ? (int)(total-received) : Capacity; } }
        internal long InputOffset { get { return received; } }
        internal void SourceFailure() { if (State != 0) Finish(true); }
        internal int Queued { get { return radio!=null ? radio.Pending : count; } }
        internal bool Buffering { get { return State != 0 && threshold > 0; } }
        internal int Bitrate { get { return kind != 0 ? info[4] : Rate*align*8/1000; } }
        internal int Seconds { get { return kind != 0 ? decodedSeconds : SecondsAt(position); } }
        internal int Duration { get { return kind != 0 ? info[3]/1000 : SecondsAt(end); } }
        internal uint[] Pcm { get; private set; }

        private int SecondsAt(long at)
        {
            return align == 0 ? 0 : (int)Math.Min(65535,Math.Max(0,at-begin)/align/Rate);
        }

        internal void Stop()
        {
            Dac.Clear();
            CloseDecoder();
            kind = decodedSeconds = 0;
            State = 0;
            Pcm = null;
            Paused = Finished = Decoded = false;
            Errors = Underruns = 0;
            head = count = threshold = phase = skip = width = align = Rate = Channels = 0;
            total = received = begin = end = position = 0;
        }

        internal bool Open(uint length)
        {
            Stop();
            if (length < 44) return false;
            if (ring == null) ring = new byte[Capacity];
            total = length;
            threshold = StartBytes;
            State = 1;
            return true;
        }

        private void Finish(bool bad)
        {
            Dac.Clear();
            CloseDecoder();
            if (bad) Errors++;
            State = 0;
            head = count = threshold = 0;
            Finished = true;
            Paused = false;
        }

        internal byte Write(byte[] data, int offset, int length)
        {
            if (kind != 0) return Append(data,offset,length);
            if (State != 1 || length <= 0 || length > total-received) return 2;
            if (length > Free) return 0;
            int tail = (head + count) & Mask;
            int first = Math.Min(length,Capacity-tail);
            Buffer.BlockCopy(data,offset,ring,tail,first);
            if (first < length) Buffer.BlockCopy(data,offset+first,ring,0,length-first);
            count += length;
            received += length;
            if (align == 0 && !Header()) { Finish(true); return 2; }
            if (align == 0 && (count > Capacity-8192 || received == total))
            {
                Finish(true);
                return 2;
            }
            return 1;
        }

        private void Consume(int bytes)
        {
            head = (head+bytes) & Mask;
            count -= bytes;
        }

        // A partial header remains at byte zero. No chunk-size allocation.
        private bool Header()
        {
            if (count < 12) return true;
            long limit = (long)BitConverter.ToUInt32(ring,4)+8;
            if (BitConverter.ToUInt32(ring,0) != 0x46464952 ||
                BitConverter.ToUInt32(ring,8) != 0x45564157 || limit < 44 || limit > total)
                return false;
            int rate=0, channels=0, bytes=0;
            for (int p=12; p+8<=count; )
            {
                uint tag = BitConverter.ToUInt32(ring,p);
                long len = BitConverter.ToUInt32(ring,p+4);
                p += 8;
                if (p+len > limit) return false;
                if (tag == 0x61746164) // data
                {
                    if (rate == 0 || len == 0 || len%(bytes*channels) != 0) return false;
                    Rate = rate;
                    Channels = channels;
                    width = bytes;
                    align = bytes*channels;
                    begin = position = p;
                    end = p+len;
                    Consume(p);
                    return true;
                }
                if (p+len+(len&1)+8 > Capacity) return false;
                if (p+len > count) return true;
                if (tag == 0x20746d66) // fmt
                {
                    if (len < 16 || rate != 0 || BitConverter.ToUInt16(ring,p) != 1) return false;
                    channels = BitConverter.ToUInt16(ring,p+2);
                    rate = BitConverter.ToInt32(ring,p+4);
                    int bits = BitConverter.ToUInt16(ring,p+14);
                    if (rate < 8000 || rate > 48000 || (bits != 8 && bits != 16) ||
                        (channels != 1 && channels != 2)) return false;
                    bytes = bits/8;
                    if (BitConverter.ToUInt16(ring,p+12) != bytes*channels ||
                        BitConverter.ToInt32(ring,p+8) != bytes*channels*rate) return false;
                }
                p += (int)(len+(len&1));
            }
            return true;
        }

        internal void Drain()
        {
            if (kind != 0 && received != total) { Finish(true); return; }
            if (State == 1 && Format == 1) State = 2;
        }

        internal void Pause(bool pause)
        {
            Paused = State != 0 && pause;
            if (Paused) { Pcm = null; Dac.Clear(); }
        }

        internal bool Seek(uint milliseconds, long at)
        {
            if (State == 0 || align == 0) return false;
            if (at < 0) at = begin + ((long)milliseconds*Rate/1000)*align;
            if (at >= end) return false;
            long aligned = Math.Max(begin,at);
            aligned += (align-(aligned-begin)%align)%align;
            if (aligned >= end) return false;
            skip = (int)(aligned-at);
            State = 1;
            threshold = Refill;
            Pcm = null;
            head = count = phase = 0;
            Dac.Clear();
            received = at;
            position = aligned;
            return true;
        }

        private uint WavPair(int offset)
        {
            int l=Sample(offset);
            int r=Channels==1 ? l : Sample(offset+width);
            return (uint)(ushort)l | (uint)(ushort)r<<16;
        }

        private int Sample(int offset)
        {
            int i = (head+offset) & Mask;
            if (width == 1) return (ring[i]-128)<<8;
            return (short)(ring[i] | ring[(i+1)&Mask]<<8);
        }

        // Called once per guest video frame. Advance only for actual PCM,
        // keeping a fractional input cursor across frames and packet splits.
        internal void Render(int sampleRate, int volume)
        {
            Pcm = null;
            if (State == 0) return;
            if (radio!=null && !RadioReady()) return;
            if (Paused) return;
            if (kind != 0) { if (decoder != null) RenderSource(sampleRate,volume); return; }
            if (skip > 0)
            {
                int discard = Math.Min(skip,count);
                Consume(discard);
                skip -= discard;
            }
            if (align == 0 || skip != 0)
            {
                if (State == 2) Finish(true);
                return;
            }
            if (count < threshold && State == 1 && received < end) return;
            threshold = 0;
            int frames = (sampleRate+25)/50;
            if (pcm == null || pcm.Length != frames) pcm = new uint[frames];
            int i=0;
            for (; i<frames && position<end; i++)
            {
                int advance = (phase+Rate)/sampleRate;
                long left = (end-position)/align;
                int take = (int)Math.Min(advance,left);
                int needed = (int)Math.Min(Math.Max(2,advance),left);
                if (count < needed*align)
                {
                    if (State == 2) Finish(true);
                    else { threshold = Refill; Underruns++; }
                    break;
                }
                uint pair = WavPair(0);
                uint following = left>1 && phase!=0 ? WavPair(align) : pair;
                pcm[i] = Dac.Convert(pair,following,(position-begin)/align,phase,Rate,sampleRate,volume);
                phase = (phase+Rate)%sampleRate;
                Consume(take*align);
                position += take*align;
            }
            if (i != 0)
            {
                Decoded = true;
                if (i < frames) Array.Clear(pcm,i,frames-i);
                Pcm = pcm;
            }
            if (position >= end) Finish(false);
        }
    }
}
