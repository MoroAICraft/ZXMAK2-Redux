using System;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Host.Entities;

namespace ZXMAK2.Hardware.TsConf
{
    // Tang slots 0/1/3 on a VDAC4 A5. The physical IDE connector stays occupied
    // across multiboot. No CPU reset, sleeps, disk reconnects or host timers.
    internal sealed partial class Vdac4
    {
        private enum Slot { Evo, LoadingFt, Ft, LoadingEvo, LoadingVideo, Video }
        // 907418 bytes at 41.667 MHz, rounded to the documented 174 ms.
        private const long Load = 174L * 28000, Idle = 500L * 28000;
        private readonly CpuUnit cpu;
        private readonly TsDma dma;
        private readonly Vdac4Video video = new Vdac4Video();
        private Ft812 ft;
        private Vdac4Esp esp;
        internal readonly Vdac4Esp.Paths AppPaths;
        internal Evo.ZsdPentEvo PathCard { get { return dma.Sd; } }
        internal ZiFiMode Network { get { return Player.Network; } set { Player.Network=value; } }
        private bool selectEsp;
        private uint scratch;
        private uint ftSeen;
        private byte ftBits, ftXacts, ftStarts;
        private bool videoHostSeen;
        private long espRestart = long.MaxValue;

        private readonly int sampleRate;
        // The ESP owns the digital volume. Closing VIDEO or resetting only
        // the Z80 does not power-cycle the audio player.
        private const int DefaultVolume = 200;
        private int volume = DefaultVolume;
        private Vdac4Movie movie;
        internal readonly Vdac4Player Player = new Vdac4Player();
        internal bool ToneActive { get { return toneLength != 0; } }
        internal int DacVolume { get { return volume; } }
        internal uint[] CompletedPcm { get { return lxFtLive || lxDoom ? (lxAudio == null ? null : lxAudio.Pcm) : slot == Slot.Video && monitor ? movie.Pcm : Player.Pcm ?? toneFrame; } }
        internal string AudioStatus
        {
            get { return lxFtLive || lxDoom ? (lxAudio == null || !lxAudio.Active ? "idle" : "esp32-s3") : Player.State != 0 ? "player" : toneLength != 0 ? "tone" : movie != null && movie.AudioState == 2 ? "module0" : "idle"; }
        }
        internal void SetVolume(byte value)
        {
            volume = value;
            if (movie != null) movie.Volume = value;
        }

        private int toneMask, tonePosition, toneLength, toneLevel;
        private double toneStep;
        private uint[] toneBuffer, toneFrame;

        // ESP AUDIO_TONE is independent of the monitor select line. Keep the
        // 44.1 kHz firmware's 220-sample attack/release duration at host rate.
        internal bool StartTone(int mask, int hz, int milliseconds, int level)
        {
            if (slot == Slot.Video || slot == Slot.LoadingVideo ||
                LxActive || Player.State != 0 || hz < 20 || hz > 11025 || milliseconds == 0) return false;
            toneMask = mask & 3;
            toneLevel = level;
            toneStep = 2.0*Math.PI*hz/sampleRate;
            toneLength = (int)((long)sampleRate*milliseconds/1000);
            tonePosition = 0;
            return true;
        }

        internal void StopTone()
        {
            toneLength = 0;
            toneFrame = null;
        }

        private void RenderTone()
        {
            if (toneLength == 0) { toneFrame = null; return; }
            if (toneBuffer == null) toneBuffer = new uint[(sampleRate+25)/50];
            int ramp = Math.Max(1,220*sampleRate/44100);
            double gain = 32767.0*toneLevel/255;
            int count = Math.Min(toneBuffer.Length,toneLength-tonePosition);
            for (int i=0; i<count; i++,tonePosition++)
            {
                int edge = Math.Min(tonePosition,toneLength-tonePosition);
                double envelope = edge < ramp ? (double)edge/ramp : 1;
                uint s = (ushort)(short)(Math.Sin(toneStep*tonePosition)*gain*envelope);
                toneBuffer[i] = Player.Dac.Tone(((toneMask&1)!=0 ? s : 0) | ((toneMask&2)!=0 ? s<<16 : 0),volume,sampleRate);
            }
            if (count < toneBuffer.Length) Array.Clear(toneBuffer,count,toneBuffer.Length-count);
            toneFrame = toneBuffer;
            if (tonePosition == toneLength) toneLength = 0;
        }
        internal int MovieState { get { return slot == Slot.Video ? 2 : slot == Slot.LoadingVideo ? 1 : 3; } }
        internal Vdac4Movie Movie { get { return movie; } }

        private bool demoRequested;
        internal bool DemoActive { get { return demoRequested; } }

        internal bool StartDemo(long time)
        {
            if (!monitor || !Armed || demoRequested || LxActive || (esp != null && esp.CardHeld) ||
                (slot != Slot.Evo && slot != Slot.Ft) || !Ft812.Has3D) return false;
            accepted = false;
            demoRequested = true;
            if (slot == Slot.Ft) ft.BeginDemo(time);
            else
            {
                slot = Slot.LoadingFt;
                next = After(time, Load);
            }
            return true;
        }

        internal void StopDemo()
        {
            if (demoRequested && ft != null) ft.EndDemo();
            demoRequested = false;
        }

        internal bool StartMovie(long time)
        {
            // VIDEO 1.47 can reattach the card already held by WC.
            if (slot != Slot.Evo || !Armed) return false;
            StopTone();
            accepted = false;
            slot = Slot.LoadingVideo;
            scratch = 0;
            next = After(time, 500L * 28000);
            return true;
        }

        internal void StopMovie(long time)
        {
            if (slot != Slot.Video && slot != Slot.LoadingVideo) return;
            if (movie != null)
            {
                if (esp != null) esp.StopFeed();
                volume = movie.Volume;
                movie.Close();
            }
            movie = null;
            accepted = false;
            slot = Slot.LoadingEvo;
            next = After(time, Load);
        }

        internal uint LinkVersion
        {
            get { return slot == Slot.Evo ? 0x0101012fu : slot == Slot.Ft ? 0x0201012fu :
                slot == Slot.Video ? 0x0501012fu : 0u; }
        }

        internal bool LinkRead(int offset, out uint word)
        {
            word = 0;
            if (LinkVersion == 0) return false;
            if (slot == Slot.Video && movie.Link(offset,monitor,out word)) return true;
            switch (offset)
            {
                case 0: word = 0x56444334u; return true;
                case 4: word = LinkVersion; return true;
                case 8: word = monitor ? 1u << 12 : 0; return true;
                case 0x3c: word = scratch; return true;
                case 0x50: word = ftSeen; return true;
                case 0x54: word = (uint)(ftStarts << 16 | ftXacts << 8 | ftBits); return true;
                case 0x5c: word = slot == Slot.Ft ? ft.TangStatus(lxFtLive ? lxFtLast : cpu.Tact) : 1u << 30; return true;
                case 0xf0:
                    // Page 0, byte offsets. The busy slot has no LINK response.
                    word = slot == Slot.Video ? 0xb0100003u : slot == Slot.Ft ? 0xb0020001u :
                        CanAutoBoot ? 0xb0050100u : 0xb0010100u;
                    return true;
                default: return false;
            }
        }

        internal bool LinkWrite(int offset, uint word)
        {
            // Tang 1.47 FT_CFG bit 0. No ESP takeover or ROM writes.
            if (offset == 0x5c && slot == Slot.Ft && !lxFtLive && word <= 1)
            {
                ft.ConfigureTangMemory(word != 0);
                return true;
            }
            // Unsupported display settings and all flash access must fail.
            if (LinkVersion == 0 || offset != 0x3c) return false;
            scratch = word;
            return true;
        }

        internal void Disconnect()
        {
            StopLx();
            StopTone();
            Player.Stop();
            StopDemo();
            if (esp != null)
            {
                esp.ResetNetwork();
                esp.ReleaseCard();
            }
            StopMovie(cpu.Tact);
        }

        internal void ScheduleEspReset(long clock)
        {
            // Application::handleReset flushes its ACK and waits 100 ms.
            if (espRestart == long.MaxValue) espRestart = After(clock, 100L * 28000);
        }

        private Slot slot;
        private long last, next = long.MaxValue;
        private bool monitor, selected, grantEsp, selectSd, accepted;
        private int bytes, prefix;
        private byte shift = 255;

        // Slot images present, Tang microSD not held. A later LINK owner
        // can disarm switching without disconnecting the board from Evo.
        internal bool Armed = true;
        private bool CanAutoBoot { get { return Armed && (esp == null || !esp.CardHeld); } }
        internal FrameVideo Output { get { return video.Output; } }

        internal Vdac4(CpuUnit cpu, TsDma dma, int rate)
            : this(cpu, dma, rate, new Vdac4Esp.Paths()) { }

        internal Vdac4(CpuUnit cpu, TsDma dma, int rate, Vdac4Esp.Paths paths)
        {
            AppPaths = paths;
            this.cpu = cpu;
            sampleRate = rate > 0 ? rate : 44100;
            this.dma = dma;
            last = cpu.Tact;
        }

        private static long After(long clock, long duration)
        {
            return clock >= long.MaxValue - duration ? long.MaxValue : clock + duration;
        }

        private void Advance(long clock)
        {
            // Debug reset and restart can rewind Tact without removing VDAC4.
            if (clock < last && next != long.MaxValue)
                next = After(clock, next - last);
            if (espRestart != long.MaxValue)
            {
                if (clock < last) espRestart = After(clock, espRestart - last);
                if (clock >= espRestart)
                {
                    Disconnect();
                    volume = DefaultVolume;
                    esp = new Vdac4Esp(this, unchecked((byte)(esp.Token + 1)));
                    espRestart = long.MaxValue;
                    if (selectEsp) { shift = 255; selectEsp = false; }
                }
            }
            if (movie != null && clock < last) movie.Rebase(last-clock);
            last = clock;
            while (clock >= next && next != long.MaxValue)
            {
                long t = next;
                scratch = 0;
                ftSeen = 0;
                ftBits = ftXacts = ftStarts = 0;
                videoHostSeen = false;
                accepted = false; // ignore a transaction spanning a reload
                next = long.MaxValue;
                if (slot == Slot.LoadingVideo)
                {
                    movie = new Vdac4Movie(t,sampleRate,video,volume);
                    slot = Slot.Video;
                    // Only the ESP watchdog applies until the host clocks 16 bits.
                }
                else if (slot == Slot.Video) StopMovie(t);
                else if (slot == Slot.LoadingFt)
                {
                    if (ft == null) ft = new Ft812(cpu, null, true);
                    ft.LoadTang(t);
                    slot = Slot.Ft;
                    if (demoRequested) ft.BeginDemo(t);
                    if (LxActive && !lxDoom)
                    {
                        try { OpenLx(t); }
                        catch (Exception ex) { FailLx(ex); }
                    }
                    if (!monitor) next = After(t, Idle);
                }
                else if (slot == Slot.Ft)
                {
                    StopDemo();
                    StopLx();
                    slot = Slot.LoadingEvo;
                    next = After(t, Load);
                }
                else slot = Slot.Evo;
            }
            if (movie != null && clock >= movie.Watchdog) StopMovie(clock);
        }

        internal void SelectMonitor(bool value, long clock)
        {
            Advance(clock);
            if (monitor == value) return;
            monitor = value;
            if (slot == Slot.Ft || (slot == Slot.Video && videoHostSeen))
                next = monitor ? long.MaxValue : After(clock, Idle);
        }

        internal void ResetHost()
        {
            StopLx();
            StopTone();
            Player.Stop();
            StopDemo();
            if (esp != null) esp.ResetClient();
            if (ft != null) ft.AbortTang();
            if (slot == Slot.Video || slot == Slot.LoadingVideo) StopMovie(cpu.Tact);
            // Reset of the host releases the wire, not the independent MCU.
            selected = grantEsp = selectSd = selectEsp = accepted = false;
            shift = 255;
            bytes = prefix = 0;
            SelectMonitor(false, cpu.Tact);
        }

        internal bool Tick(long clock)
        {
            // The common case is a monotonic clock between scheduled events.
            // Still track every tact so a debugger rewind rebases every deadline.
            if (clock >= last && clock < next && clock < espRestart &&
                (movie == null || clock < movie.Watchdog)) last = clock;
            else Advance(clock);
            return slot == Slot.Ft && !lxFtLive && ft.Tick(clock);
        }

        private void BeforeIo()
        {
            if (dma.Busy) dma.Advance(cpu.Tact);
            Advance(cpu.Tact);
        }

        internal void Select(ushort port, byte data, ref bool handled)
        {
            if (handled) return;
            BeforeIo();
            if ((data & 1) == 0) grantEsp = (data & 128) != 0;
            // zports.v: SD active low, FT/SD2/ESP active high. Never
            // forward other-device traffic or ambiguous selections to SD.
            selectSd = (data & 30) == 0;
            if (dma.Sd != null) dma.Sd.TsSelect(port, (byte)(selectSd ? 0 : 2), ref handled);
            handled = true;
            bool link = !grantEsp && (data & 30) == 0x12;
            if (link != selectEsp)
            {
                if (link)
                {
                    if (esp == null) esp = new Vdac4Esp(this, 1);
                    esp.Begin();
                }
                // A competing select while ESP CS stays asserted or loss of
                // the bus aborts the transaction. Only CS rising commits it.
                else if (!grantEsp && (data & 0x10) == 0) esp.End(cpu.Tact);
                selectEsp = link;
            }
            bool enable = !grantEsp && (data & 30) == 6;
            if (enable == selected) return;
            if (selected)
            {
                // Capture on CS rising, exactly as ts_fb_core.sv does. A
                // three-byte power/reset command is not an FT boot request.
                if (accepted && slot == Slot.Ft) ft.EndTang(cpu.Tact);
                if (accepted && bytes >= 2)
                {
                    // ts_fb_core.sv: xact_end captures even when ARM0 blocks boot.
                    bool start = (bytes == 3 && prefix == 0) || (bytes >= 4 && (prefix & 0x40000000) == 0);
                    ftSeen = unchecked((uint)prefix);
                    ftBits = (byte)Math.Min(63, bytes * 8);
                    unchecked { ftXacts++; if (start) ftStarts++; }
                    if (start && slot == Slot.Evo && CanAutoBoot)
                    {
                        scratch = 0;
                        slot = Slot.LoadingFt;
                        next = After(cpu.Tact, Load);
                    }
                }
            }
            selected = enable;
            accepted = enable && !lxFtLive && (slot == Slot.Evo || slot == Slot.Ft || slot == Slot.Video);
            if (accepted && movie != null) movie.Begin();
            bytes = prefix = 0;
        }

        internal void Status(ushort port, ref byte data, ref bool handled)
        {
            // The VDAC4 SPI slave never requests the master role.
            if (!handled) { data = 0; handled = true; }
        }

        internal void WriteSpi(ushort port, byte data, ref bool handled)
        {
            if (handled) return;
            BeforeIo();
            handled = true;
            Transfer(data, cpu.Tact);
        }

        internal void ReadSpi(ushort port, ref byte data, ref bool handled)
        {
            if (handled) return;
            BeforeIo();
            handled = true;
            data = Transfer(255, cpu.Tact);
        }

        // CPU and DMA share CS, the one-byte pipeline and the same detector.
        internal byte Transfer(byte data, long clock)
        {
            byte old = shift;
            if (selectEsp) shift = esp.Exchange(data);
            else if (!selected)
                shift = selectSd && dma.Sd != null ? dma.Sd.TsShift(data) : (byte)255;
            else
            {
                Advance(clock);
                shift = 0;
                if (accepted)
                {
                    if (bytes < 4) prefix = (prefix << 8) | data;
                    if (bytes < 8) bytes++;
                    if (slot == Slot.Video)
                    {
                        if (bytes == 2)
                        {
                            videoHostSeen = true;
                            if (!monitor) next = After(clock,Idle);
                        }
                        shift = movie.Exchange(data,clock);
                    }
                    else if (slot == Slot.Ft)
                    {
                        // ft_act pulses once at the sixteenth SCK edge.
                        if (bytes == 2 && !monitor) next = After(clock, Idle);
                        shift = ft.ExchangeTang(data, clock);
                    }
                }
            }
            return old;
        }

        internal void Present(int[] evo, long clock)
        {
            Advance(clock);
            if (esp != null) esp.PumpSd2();
            if (lxFtLive || lxDoom) PresentLx();
            if (Player.State != 0 || Player.Pcm != null) Player.Render(sampleRate,volume);
            if (toneLength != 0 || toneFrame != null) RenderTone();
            if (slot == Slot.Evo && !monitor) video.Evo(evo);
            else if (slot == Slot.Video && monitor)
            {
                movie.Present(clock);
                video.Movie(movie.Screen);
            }
            else if (slot == Slot.Ft && monitor)
            {
                bool repaint = ft.NeedsPresent;
                ft.Present();
                video.Ft(ft.Output, repaint);
            }
            else video.Blank(slot == Slot.Ft);
        }
    }
}
