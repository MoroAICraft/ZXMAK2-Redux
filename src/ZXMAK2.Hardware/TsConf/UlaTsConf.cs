using System;
using System.Xml;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Engine.Interfaces;

namespace ZXMAK2.Hardware.TsConf
{
    public sealed class UlaTsConf : UlaDeviceBase, IEvoAudioSlots, IUlaDevice
    {
        private MemoryTsConf memory;
        private TsRenderer screen;
        private ZXMAK2.Engine.Cpu.CpuUnit cpu;
        private int pending;
        private int frameEnd;
        private bool vectorDriven;
        private int last;
        private long frameOrigin;

        public UlaTsConf()
        {
            InternalSoundVolume = 50;
            Name = "TS-Conf";
            Description = "ZX Evolution TS-Conf, 50 Hz, ZX, 16/256 colours, text, tiles and sprites";
        }

        // The TS rasterizer keeps rendering to its fixed surface. Only the
        // host-facing surface changes, never the buffer pinned by UlaDeviceBase.
        public new ZXMAK2.Host.Interfaces.IFrameVideo VideoData
        {
            get
            {
                if (memory != null && memory.Board != null) return memory.Board.Output;
                var ft = memory == null ? null : memory.Ft;
                return ft != null && (memory.Registers[0] & 4) != 0 ? ft.Output : base.VideoData;
            }
        }

        public PentEvoInternalSound InternalSound { get; set; }
        public PentEvoInternalSound OmniSoundPreviousMusic { get; set; }
        public int InternalSoundVolume { get; set; }
        public bool ZxBusSlot1Enabled { get; set; }
        public PentEvoZxBusDevice ZxBusSlot1Device { get; set; }
        public bool ZxBusSlot2Enabled { get; set; }
        public PentEvoZxBusDevice ZxBusSlot2Device { get; set; }

        protected override void OnConfigLoad(XmlNode node)
        {
            base.OnConfigLoad(node);
            EvoAudioSlots.Load(this, node);
        }

        protected override void OnConfigSave(XmlNode node)
        {
            base.OnConfigSave(node);
            EvoAudioSlots.Save(this, node);
        }

        protected override SpectrumRendererParams CreateSpectrumRendererParams()
        {
            return SpectrumRenderer.CreateParams();
        }

        protected override int FrameTactMultiplier { get { return 1; } }

        public override void BusInit(IBusManager bus)
        {
            memory = bus.FindDevice<MemoryTsConf>();
            if (memory == null) throw new InvalidOperationException("TS-Conf ULA requires TS-Conf memory.");
            base.BusInit(bus);
            InternalSound = bus.FindDevice<TurboSoundFmPro>() != null ? PentEvoInternalSound.TurboSoundFmPro :
                bus.FindDevice<AYCHRV>() != null ? PentEvoInternalSound.AY8910CHRV : PentEvoInternalSound.None;
            cpu = bus.CPU;
            Renderer = screen = new TsRenderer(memory);
            bus.Events.SubscribeReset(ResetState);
            bus.Events.SubscribeIntAck(Acknowledge);
        }

        public override void ResetState()
        {
            last = -1;
            frameOrigin = 0;
            frameEnd = pending = 0;
            if (screen != null) screen.Reset();
            ReleaseVector();
        }

        public override void BusDisconnect()
        {
            ReleaseVector();
            base.BusDisconnect();
        }

        private void ReleaseVector()
        {
            if (vectorDriven) { cpu.BUS = 0xff; vectorDriven = false; }
        }

        private void Acknowledge()
        {
            // zint.v priority: frame, line, DMA, AVR wait port.
            int bit = pending & -pending;
            cpu.BUS = (byte)(bit == 2 ? 0xfd : bit == 4 ? 0xfb : bit == 8 ? 0xf9 : 0xff);
            vectorDriven = true;
            pending &= ~bit;
        }

        internal void DmaFinished() { pending |= memory.Registers[0x2a] & 4; }
        internal void WaitPortInterrupt() { pending |= memory.Registers[0x2a] & 8; }
        internal void SetInterruptMask(byte mask) { pending &= mask; }

        // zint.v counts 32 rising Z80 edges. A memory or external I/O stall
        // withholds those edges. A late stall must not extend an expired pulse.
        private int RemainingPulse(long clock)
        {
            int now = ClockInFrame(clock);
            if (now < last) now += TsRenderer.FrameClocks;
            return frameEnd - now;
        }

        internal void PauseInterruptForWait(long clock, int clocks)
        {
            if (!memory.VdosRequested && (pending & 1) != 0 && RemainingPulse(clock) > 0) frameEnd += clocks;
        }

        internal void ChangeInterruptClock(int oldRate, int newRate)
        {
            if ((pending & 1) == 0) return;
            int remaining = RemainingPulse(cpu.Tact);
            if (remaining > 0)
                frameEnd += (remaining * oldRate + newRate - 1) / newRate - remaining;
        }

        public override bool CheckInt(int frameTact)
        {
            ReleaseVector();
            memory.AdvanceDma();
            var r = memory.Registers;
            int mask = r[0x2a];
            bool wrap = frameTact < last;
            // zint.v / top.v: pre_vdos masks the output and stops the frame
            // pulse counter. The source latches (including DMA) still run.
            bool inhibited = memory.VdosRequested;
            if (inhibited && (pending & 1) != 0 && last >= 0)
                frameEnd += frameTact - last + (wrap ? TsRenderer.FrameClocks : 0);
            if (wrap && (pending & 1) != 0) frameEnd -= TsRenderer.FrameClocks;
            var ft = memory.Ft;
            var board = memory.Board;
            var ziFi = memory.ZiFi;
            if (ziFi != null && cpu.Tact >= ziFi.Next) ziFi.Advance(cpu.Tact);
            bool ftEdge = board != null ? board.Tick(cpu.Tact) : ft != null && ft.Tick(cpu.Tact);
            if ((ft != null || board != null) && (r[0] & 4) != 0)
            {
                // In FT mode the falling edge of INT_N replaces the line pulse.
                if (ftEdge) pending |= mask & 2;
            }
            else if ((mask & 2) != 0 && last >= 0 && (wrap || frameTact / 1792 != last / 1792))
                pending |= 2;
            int start = memory.FrameInterruptStart;
            if (start >= 0 &&
                (wrap ? start > last || start <= frameTact : start > last && start <= frameTact))
            {
                int target = wrap && start > last ? start - TsRenderer.FrameClocks : start;
                pending |= mask & 1;
                frameEnd = (inhibited ? frameTact : target) + 256 / memory.CpuClockMultiplier;
                // video_top.v ties video_ports.int_start_s low without
                // AUTO_INT. Stock IDE and VDAC builds leave the row unchanged.
            }
            if ((pending & 1) != 0 && frameTact >= frameEnd) pending &= ~1;
            last = frameTact;
            return !inhibited && pending != 0;
        }

        // CPU and DMA may report clocks in either order. Keep the epoch
        // independent of the renderer so a lookup cannot advance emulation.
        private int ClockInFrame(long clock)
        {
            long delta = clock - frameOrigin;
            if (unchecked((ulong)delta) < TsRenderer.FrameClocks) return (int)delta;
            int tact = (int)(clock % TsRenderer.FrameClocks);
            if (clock >= 0) frameOrigin = clock - tact;
            return tact;
        }

        protected override int GetCurrentFrameTact()
        {
            return ClockInFrame(CPU.Tact);
        }

        internal void BeforeChange()
        {
            memory.AdvanceDma();
            UpdateState(GetCurrentFrameTact());
        }
        internal void ReloadY() { screen.ReloadY(); }
        internal void SelectZxPage(byte value) { screen.SelectZxPage(value); }
        internal void SetColor(int index, int word) { BeforeChange(); screen.SetColor(index, word); }
        internal void DmaColor(int index, int word) { screen.SetColor(index, word); }

        internal bool DmaSlot(long time, int page)
        {
            bool layers = (memory.Registers[6] & 224) != 0;
            // -1 is a read, -2 an internal CRAM/SFILE write.
            if (!layers && (page == -1 || (page >= 0 && !screen.IsDisplayPage(page)))) return true;
            int now = ClockInFrame(time);
            UpdateState(now);
            return !layers || !screen.LayerRequest((now - 4) >> 2);
        }

        protected override void EndFrame()
        {
            memory.AdvanceDma();
            base.EndFrame();
            if (memory.Board != null) memory.Board.Present(base.VideoData.Buffer, cpu.Tact);
            else if (memory.Ft != null)
            {
                memory.Ft.FinishAudio(cpu.Tact);
                if ((memory.Registers[0] & 4) != 0) memory.Ft.Present();
            }
        }

        protected override void WritePortFE(ushort address, byte value, ref bool handled)
        {
            if ((address & 255) != 254) return;
            memory.AdvanceDma();
            base.WritePortFE(address, value, ref handled);
        }

        // A write can affect an in-flight line even after switching pages.
        private void BeforeWrite(int window)
        {
            memory.AdvanceDma();
            var r = memory.Registers;
            if (window == 0 && (r[0x21] & 10) != 10) return;
            int page = window == 0 ? memory.PageZero : r[16 + window];
            if (screen.IsDisplayPage(page)) UpdateState(GetCurrentFrameTact());
        }

        protected override void WriteMem0000(ushort a, byte v) { BeforeWrite(0); }
        protected override void WriteMem4000(ushort a, byte v) { BeforeWrite(1); }
        protected override void WriteMem8000(ushort a, byte v) { BeforeWrite(2); }
        protected override void WriteMemC000(ushort a, byte v) { BeforeWrite(3); }
    }
}
