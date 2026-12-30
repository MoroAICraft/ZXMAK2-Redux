using System;
using System.IO;
using System.Runtime.InteropServices;
using ZXMAK2.Host.Entities;

namespace ZXMAK2.Hardware.TsConf
{
    // VIDEO 1.47. SPI and SD2 share the media FIFO. The MCU side
    // provides the AVI audio header and the viewer controls via LINK.
    internal sealed partial class Vdac4Movie
    {
        private const int Base = 0xe0000, Capacity = 2<<20, Mask = Capacity-1;
        private const int Control = 0x302020, WritePtr = 0x309018, ReadPtr = 0x309014;
        private const uint Riff = 0x46464952, List = 0x5453494c, Avih = 0x68697661;
        private const uint Dc = 0x63643030, Db = 0x62643030, Wb = 0x62773130;
        // Present and the audio mixer publish one frame for each 320-line
        // TS-Conf frame (50 Hz). A nominal 28 MHz / 50 tick here would make
        // the picture run 2.4% ahead of that PCM clock.
        private const long Tick = TsRenderer.FrameClocks;
        private readonly byte[] fifo = new byte[Capacity];
        private readonly byte[] head = new byte[12];
        private readonly Vdac4Video video;
        private byte[] jpeg = new byte[16384];
        private readonly Ft812.MovieBuffers decoder = new Ft812.MovieBuffers();
        private int[] canvas;
        private int address, pos, direction, read, write, staged, commit, control;
        private int headerCount, copied, pending, cw, ch;
        private uint latch, frames, tag, dht;
        private long remaining, nextTick;
        private int period, accumulator;
        private bool pad, overflow, order, skip, ready;

        internal readonly FrameVideo Screen = new FrameVideo(1280,720,1F) { CadenceHz = 50 };
        internal uint Slots { get; private set; }
        internal uint Aborts { get; private set; }
        internal long Watchdog { get; private set; }

        internal Vdac4Movie(long start, int rate, Vdac4Video video, int volume)
        {
            this.video = video;
            Volume = volume;
            sampleRate = rate;
            output = new uint[(rate+25)/50];
            KeepAlive(start);
            ResetStream(start);
        }

        internal void KeepAlive(long clock)
        {
            Watchdog = clock + (listShown ? 60L : 2L)*28000000;
        }

        internal void Rebase(long delta)
        {
            Watchdog -= delta;
            nextTick -= delta;
            repeatAt -= delta;
        }

        private void ResetStream(long clock)
        {
            FeedState = 0;
            read = write = staged = commit = 0;
            headerCount = copied = pending = accumulator = 0;
            Slots = Aborts = frames = dht = tag = 0;
            remaining = 0;
            pad = overflow = order = skip = ready = false;
            period = 40000;
            nextTick = clock + Tick;
            ResetSound();
        }

        internal bool Link(int offset, bool monitor, out uint word)
        {
            switch (offset)
            {
                case 8: word = monitor ? 4096u : 0; return true;
                case 0x28: word = Slots; return true;
                case 0x2c: word = ((uint)cw << 16) | (Aborts & 65535); return true;
                default: word = 0; return false;
            }
        }

        internal void Begin() { pos = 0; }

        internal byte Exchange(byte data, long clock)
        {
            if (pos == 0) { direction = data & 192; address = data & 63; pos++; return 0; }
            if (pos < 3) { address = (address << 8) | data; pos++; return 0; }
            if (direction == 0 && pos == 3) { pos++; return 0; }
            int a = address;
            address = (a+1) & 0x3fffff;
            if (direction == 128) Write(a,data,clock);
            else if (direction == 0)
            {
                if ((a & 3) == 0) latch = Word(a);
                return (byte)(latch >> (8*(a & 3)));
            }
            return 0;
        }

        private uint Word(int a)
        {
            switch (a)
            {
                case 0: return 0x31444956;
                case 4: return Capacity;
                case 8: return Slots;
                case 12: return frames;
                case 16: return Aborts;
                case 20: return (uint)(cw | (ch<<16));
                case 24: return (uint)period;
                case 28: return (dht<<16) | (uint)((control&1) | ((control&4)<<1) |
                    (read == write ? 4 : 0) | (overflow ? 16 : 0) | (order ? 32 : 0));
                case 0x302000: return 0x7c;
                case Control: return (uint)control;
                case ReadPtr: return (uint)read;
                case WritePtr: return (uint)write;
                default: return 0;
            }
        }

        private void Write(int a, byte value, long clock)
        {
            if (a == Control)
            {
                if ((value & 1) != 0 && (control & 1) == 0) ResetStream(clock);
                // FTVIEW4 updates STATUS every 100 ms. A newer pause-bit
                // release supersedes the last paused status immediately.
                if (control != 0 && (value & 5) == 0) pausedByStatus = false;
                control = value & 5;
                if (control != 0) Pcm = null;
                return;
            }
            if ((control & 1) != 0 || FeedState == 1) return;
            if (a >= Base && a < Base + Capacity)
            {
                if (a-Base != staged) { order = true; return; }
                int after = (staged+1) & Mask;
                if (after == read) { overflow = true; return; }
                fifo[staged] = value;
                staged = after;
            }
            else if ((a & ~3) == WritePtr)
            {
                int shift = 8*(a&3);
                commit = (commit & ~(255<<shift)) | (value<<shift);
                if (shift != 24) return;
                // Do not publish uninitialised or stale bytes after a broken DMA.
                if (commit != staged || (commit & 3) != 0) { order = true; return; }
                write = commit;
                Pump();
            }
        }

        private static uint Dword(byte[] buf, int i)
        {
            return (uint)(buf[i] | buf[i+1]<<8 | buf[i+2]<<16 | buf[i+3]<<24);
        }

        // AVI RIFF and LIST containers are transparent to the hardware.
        // Consume fragments across both CS and ring boundaries. Never allocate
        // a chunk-sized object from an unchecked length supplied by the guest.
        private void Pump()
        {
            for (int steps=0; steps<8192 && read != write && !ready; steps++)
            {
                if (remaining == 0)
                {
                    if (pad) { read = (read+1)&Mask; pad = false; continue; }
                    head[headerCount++] = fifo[read];
                    read = (read+1)&Mask;
                    if (headerCount < 8) continue;
                    tag = Dword(head,0);
                    remaining = Dword(head,4);
                    headerCount = copied = 0;
                    if (tag == Riff || tag == List) remaining = 4;
                    pad = (remaining & 1) != 0;
                    if (tag == Dc || tag == Db)
                    {
                        if (remaining > 4<<20) copied = -1;
                        else if (remaining > jpeg.Length) Array.Resize(ref jpeg,(int)remaining);
                        if (remaining == 0) { pending = 0; ready = true; }
                    }
                    continue;
                }
                int take = (int)Math.Min(remaining,Math.Min(Capacity-read,(write-read)&Mask));
                if ((tag == Dc || tag == Db) && copied >= 0)
                {
                    Buffer.BlockCopy(fifo,read,jpeg,copied,take);
                    copied += take;
                }
                else if (tag == Avih && copied < 4)
                {
                    int n = Math.Min(4-copied,take);
                    Buffer.BlockCopy(fifo,read,head,copied,n);
                    copied += n;
                    if (copied == 4) period = (int)Math.Min(1000000u,Math.Max(1000u,Dword(head,0)));
                }
                else if (tag == Wb) QueueSound(read,take);
                read = (read+take)&Mask;
                remaining -= take;
                if (remaining == 0 && (tag == Dc || tag == Db)) { pending = copied; ready = true; }
            }
        }

        private bool Decode()
        {
            int w, h;
            bool injected;
            byte[] pixels;
            try { pixels = decoder.Decode(jpeg,pending,out w,out h,out injected); }
            catch (InvalidDataException) { return false; }
            catch (ArgumentException) { return false; }
            catch (ExternalException) { return false; }
            if (injected) dht++;
            int step = w > 1024 || h > 768 ? 2 : 1;
            int width = (w+step-1)/step, height = (h+step-1)/step;
            bool wide = 9*width >= 14*height && height <= 576;
            cw = width <= 512 && height <= (wide ? 288 : 384) ? 512 :
                 width <= 640 && height <= (wide ? 360 : 480) ? 640 : 1024;
            ch = wide ? cw*9/16 : cw*3/4;
            if (canvas == null || canvas.Length != cw*ch) canvas = new int[cw*ch];
            else if (width != cw || height != ch) Array.Clear(canvas,0,canvas.Length);
            int start = (ch-height)/2*cw + (cw-width)/32*16;
            for (int y=0; y<height; y++)
            {
                int i = y*w*step*3, to = start+y*cw;
                for (int x=0; x<width; x++, i+=3*step)
                    canvas[to++] = (pixels[i+2]<<16) | (pixels[i+1]<<8) | pixels[i];
            }
            video.DrawMovie(canvas,cw,ch,Screen,wide);
            return true;
        }

        internal void Present(long clock)
        {
            // vp_pace: one period in microseconds per slot. Never advance on
            // wall clock time or accumulate a large burst after a pause.
            if (clock >= nextTick)
            {
                long ticks = (clock-nextTick)/Tick + 1;
                nextTick += ticks*Tick;
                if (control == 0 && Slots != 0)
                {
                    if (skip) { ticks--; skip = false; }
                    accumulator = (int)Math.Min(2L*period,accumulator+ticks*20000);
                }
            }
            bool fresh = false;
            if (control == 0)
            {
                Pump();
                if (ready && (Slots == 0 || accumulator >= period))
                {
                    if (Slots == 0) skip = true;
                    else accumulator -= period;
                    Slots++;
                    ready = false;
                    if (pending != 0)
                    {
                        if (pending > 0 && Decode()) { frames++; fresh = true; }
                        else Aborts = (Aborts+1)&65535;
                    }
                    Pump();
                }
            }
            PlaySound();
            DrawOverlay(fresh);
        }
    }
}
