using System;
using System.IO;
using System.Xml;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Engine.Entities;
using ZXMAK2.Engine.Interfaces;

namespace ZXMAK2.Hardware.TsConf
{
    // One mutually exclusive FPGA wiring choice per machine, never a guest port.
    public enum TsHardware { StandardIde, Vdac2, Vdac4 }

    public sealed class MemoryTsConf : MemoryBase, IConditionalRefreshClock, IDirectionalPortTiming, IAuxiliaryPcm, IAuxiliaryPcmGain
    {
        private readonly byte[] regs = new byte[256];
        private readonly byte[] sprites = new byte[512];
        private readonly TsDma dma;
        private readonly Vdac4Esp.Paths appPaths = new Vdac4Esp.Paths();
        private readonly TsBusTiming timing;
        private CmosTsConf cmos;
        private CpuUnit cpu;
        private UlaTsConf video;
        private bool powerUp, lock48, opLock;
        private byte lower;
        private int rate, requestedRate = 1;
        internal int FrameInterruptStart { get; private set; }
        uint[] IAuxiliaryPcm.CompletedPcm
        {
            get { return Board != null ? Board.CompletedPcm : Ft != null ? Ft.CompletedAudio : null; }
        }
        int IAuxiliaryPcmGain.AuxiliaryGainPercent { get { return Board == null ? 100 : Vdac4GainPercent; } }
        // A5 JP5 and JP6 are strapped alike. 27k, 15k, 9k1 give nominal
        // voltage ratios 1, 1.5 and 2 at the Evo mixer input.
        public int Vdac4GainPercent { get; private set; }
        public void SetVdac4Gain(int percent)
        {
            if (percent != 100 && percent != 150 && percent != 200)
                throw new ArgumentOutOfRangeException("percent");
            Vdac4GainPercent = percent;
        }
        internal Vdac4 Board { get; private set; }
        public TsHardware Hardware { get; private set; }
        internal Ft812 Ft { get; private set; }
        internal ZiFiPort ZiFi { get; private set; }
        public ZiFiMode Network { get; private set; }

        public void SetZiFi(ZiFiMode mode)
        {
            if (mode != ZiFiMode.Off && mode != ZiFiMode.LocalTest && mode != ZiFiMode.Internet)
                throw new ArgumentOutOfRangeException("mode");
            Network = mode;
        }

        public bool UsesStandardIde { get { return Hardware == TsHardware.StandardIde; } }

        // Applied to the settings sandbox. A live wiring change requires reconnect.
        public void SetHardware(TsHardware hardware)
        {
            if (hardware != TsHardware.StandardIde && hardware != TsHardware.Vdac2 && hardware != TsHardware.Vdac4)
                throw new ArgumentOutOfRangeException("hardware");
            Hardware = hardware;
        }

        public void SetVdac2(bool enabled)
        {
            SetHardware(enabled ? TsHardware.Vdac2 : TsHardware.StandardIde);
        }

        // The IDE device and memory can be loaded in either order. Interpret
        // their shared connector once, including profiles predating VDAC2.
        internal static TsHardware ParseHardware(XmlNode choice)
        {
            if (choice == null || string.Equals(choice.Value, "StandardIde", StringComparison.OrdinalIgnoreCase))
                return TsHardware.StandardIde;
            if (string.Equals(choice.Value, "Vdac2", StringComparison.OrdinalIgnoreCase))
                return TsHardware.Vdac2;
            if (string.Equals(choice.Value, "Vdac4", StringComparison.OrdinalIgnoreCase))
                return TsHardware.Vdac4;
            throw new InvalidDataException("This TS-Conf hardware configuration requires a newer build.");
        }

        public MemoryTsConf() : base("TS-BIOS", 32, 256)
        {
            Name = "TS-Conf 4 MB";
            Vdac4GainPercent = 100;
            Description = "TS-Conf 4 MB RAM, TS-BIOS";
            timing = new TsBusTiming(regs, RamPages);
            dma = new TsDma(RamPages, timing, sprites);
            ResetState();
        }

        protected override void OnConfigLoad(XmlNode node)
        {
            SetHardware(ParseHardware(node.Attributes["hardware"]));
            appPaths.Load(((XmlElement)node).GetAttribute("vdac4Paths"));
            var network = node.Attributes["ziFi"];
            SetZiFi(network != null && network.Value == "Internet" ? ZiFiMode.Internet :
                    network != null && network.Value == "LocalTest" ? ZiFiMode.LocalTest : ZiFiMode.Off);
            var gain = node.Attributes["vdac4Gain"];
            SetVdac4Gain(gain != null && gain.Value == "150" ? 150 :
                         gain != null && gain.Value == "200" ? 200 : 100);
            // Validate before Connect so a missing ROM has an actionable error
            // and the profile transaction can roll back to the previous machine.
            if (!File.Exists(BiosPath))
                throw new FileNotFoundException("Restore Resources/ROMs/ts-bios.rom from the TS-Conf test package.");
        }

        private static string BiosPath
        {
            get
            {
                var path = Path.Combine(PortablePaths.Root, "Resources", "ROMs", "ts-bios.rom");
                PortablePaths.RequireInternal(path);
                return path;
            }
        }

        protected override void OnConfigSave(XmlNode node)
        {
            ((XmlElement)node).SetAttribute("hardware", Hardware.ToString());
            if (Network == ZiFiMode.Off) ((XmlElement)node).RemoveAttribute("ziFi");
            else ((XmlElement)node).SetAttribute("ziFi", Network.ToString());
            if (Vdac4GainPercent == 100) ((XmlElement)node).RemoveAttribute("vdac4Gain");
            else ((XmlElement)node).SetAttribute("vdac4Gain", Vdac4GainPercent == 150 ? "150" : "200");
            ((XmlElement)node).SetAttribute("tsDevices", "120");
            string paths = appPaths.Save();
            if (paths.Length == 0) ((XmlElement)node).RemoveAttribute("vdac4Paths");
            else ((XmlElement)node).SetAttribute("vdac4Paths", paths);
        }

        public override void BusInit(IBusManager bus)
        {
            cpu = bus.CPU;
            video = bus.FindDevice<UlaTsConf>();
            dma.Sd = bus.FindDevice<Evo.ZsdPentEvo>();
            Ft = Hardware == TsHardware.Vdac2 ? new Ft812(cpu, dma.Sd) : null;
            dma.Ide = UsesStandardIde ? bus.FindDevice<Evo.IdePentEvo>() : null;
            dma.Ft = Ft;
            var manager = bus as BusManager;
            if (Ft != null) Ft.ConfigureAudio(manager == null ? 44100 : manager.SampleRate);
            Board = Hardware == TsHardware.Vdac4 ? new Vdac4(cpu,dma,manager == null ? 44100 : manager.SampleRate,appPaths) : null;
            if (Board != null) Board.Network = Network;
            dma.Board = Board;
            if (Board != null)
            {
                bus.Events.SubscribeWrIo(0xff, 0x57, Board.WriteSpi);
                bus.Events.SubscribeRdIo(0xff, 0x57, Board.ReadSpi);
                bus.Events.SubscribeWrIo(0xff, 0x77, Board.Select);
                bus.Events.SubscribeRdIo(0xff, 0x77, Board.Status);
            }
            else if (Ft != null)
            {
                bus.Events.SubscribeWrIo(0xff, 0x57, Ft.WriteSpi);
                bus.Events.SubscribeRdIo(0xff, 0x57, Ft.ReadSpi);
                bus.Events.SubscribeWrIo(0xff, 0x77, Ft.Select);
                bus.Events.SubscribeRdIo(0xff, 0x77, Ft.Status);
            }
            if (video == null) throw new InvalidOperationException("TS-Conf memory requires its TS-Conf ULA.");
            // The AVR wait port is separate from the IDE connector and SPI.
            if (Network != ZiFiMode.Off) ZiFi = new ZiFiPort(Network, cpu, video);
            bus.Events.SubscribeRdIo(0xff, 0xef, ReadCom);
            bus.Events.SubscribeWrIo(0xff, 0xef, WriteCom);
            dma.WaitRead = ReadWait;
            dma.Video = video;
            dma.Completed = video.DmaFinished;
            cmos = bus.FindDevice<CmosTsConf>();
            base.BusInit(bus);
            bus.Events.SubscribeReset(ResetState);
            bus.Events.SubscribeWrIo(0xff, 0xaf, Out);
            bus.Events.SubscribeRdIo(0xff, 0xaf, In);
            bus.Events.SubscribeWrIo(0x80ff, 0xfd, Out7ffd);
        }

        public override void BusDisconnect()
        {
            if (ZiFi != null) { ZiFi.Reset(); ZiFi = null; }
            if (Board != null) Board.Disconnect();
            base.BusDisconnect();
        }

        public override void BusConnect()
        {
            // ROMs are local to the portable copy. Never fall back to another
            // machine's ROM pack, a working directory or a user profile.
            using (var stream = File.OpenRead(BiosPath))
            {
                if (stream.Length != 65536 && stream.Length != 524288)
                    throw new InvalidDataException("Expected 64 or 512 KiB in Resources/ROMs/ts-bios.rom.");
                foreach (var page in RomPages)
                {
                    if (stream.Position == stream.Length)
                    {
                        for (int i = 0; i < page.Length; ++i) page[i] = 0xff;
                        continue;
                    }
                    int done = 0;
                    while (done < page.Length)
                    {
                        int n = stream.Read(page, done, page.Length - done);
                        if (n == 0) throw new EndOfStreamException();
                        done += n;
                    }
                }
            }
            powerUp = true;
            ResetState();
        }

        public override void ResetState()
        {
            Array.Clear(regs, 0, regs.Length);
            regs[1] = regs[0x11] = 5;
            regs[7] = 15;
            regs[0x12] = 2;
            regs[0x21] = 4;
            regs[0x22] = regs[0x2a] = 1;
            lock48 = opLock = false;
            VdosRequested = VdosActive = false;
            lower = 0;
            rate = requestedRate = 1;
            DecodeFrameInterrupt();
            dma.Reset();
            if (Ft != null) Ft.Reset();
            if (Board != null) Board.ResetHost();
            if (ZiFi != null) ZiFi.Reset();
            timing.Reset();
            DOSEN = false;
            base.CMR0 = 0;
            UpdateMapping();
        }

        public override int GetRomIndex(RomId rom)
        {
            switch (rom)
            {
                case RomId.ROM_SYS: return 0;
                case RomId.ROM_DOS: return 1;
                case RomId.ROM_128: return 2;
                case RomId.ROM_SOS: return 3;
                default: return -1;
            }
        }

        // TS-Labs zmem.v exports xtpage[0][1] on B20, including RAM page zero.
        internal override bool GetZxBusDosN(ushort address)
        {
            return (PageZero & 2) != 0;
        }

        // zports.v porthit: the floppy controller owns its aliases in DOS
        // and open_vg. A card listening on xxFF or 7F must not see these cycles.
        internal bool FloppyPortsOpen { get { return DOSEN || (regs[0x29] & 128) != 0; } }

        internal bool ReservedAudioPort(ushort port)
        {
            // Covox is on the motherboard. FD is routed by the selected music
            // socket (the external YM option is a Redux compatibility route).
            int low = port & 255;
            return low == 0xfb || (FloppyPortsOpen && (low == 255 || (low & 0x9f) == 0x1f));
        }

        // zmem.v uses the resolved physical xtpage[0] for both the cache
        // and DRAM. In mapped mode this can change on an M1 without a port write.
        internal int PageZero { get; private set; }

        // zmem.v: pre_vdos inhibits INT at the I/O cycle. Window 0 changes
        // only at the next opcode fetch, after the memory write of e.g. INIR.
        internal bool VdosRequested { get; private set; }
        internal bool VdosActive { get; private set; }
        internal void RequestVdos() { VdosRequested = true; }

        private void EnterVdos()
        {
            VdosActive = true;
            UpdateMapping();
        }

        internal void ExitVdos()
        {
            VdosRequested = VdosActive = false;
            UpdateMapping();
        }

        protected override void UpdateMapping()
        {
            int conf = regs[0x21], p = regs[0x10];
            if ((conf & 4) == 0) p = (p & 252) | (DOSEN ? 0 : 2) | (conf & 1);
            if (VdosActive) p = 0xff;
            PageZero = p;
            bool ram = VdosActive || (conf & 8) != 0;
            MapRead0000 = ram ? RamPages[p] : RomPages[p & 31];
            MapWrite0000 = ram && (VdosActive || (conf & 2) != 0) ? MapRead0000 : m_trashPage;
            MapRead4000 = MapWrite4000 = RamPages[regs[0x11]];
            MapRead8000 = MapWrite8000 = RamPages[regs[0x12]];
            MapReadC000 = MapWriteC000 = RamPages[regs[0x13]];
            Map48[0] = ram ? -1 : (p & 31);
            for (int i = 1; i < 4; ++i) Map48[i] = regs[0x10 + i];
        }

        protected override void SubscribeOpcodeReads(IBusManager bus)
        {
            // Page selection and the read are adjacent on M1. Keep their order,
            // including the DMA catch-up inside ReadMem, in a single callback.
            bus.Events.SubscribeRdMemM1(0xc000, 0x0000, Fetch0000);
            bus.Events.SubscribeRdMemM1(0xc000, 0x4000, Fetch4000);
            bus.Events.SubscribeRdMemM1(0xc000, 0x8000, Fetch8000);
            bus.Events.SubscribeRdMemM1(0xc000, 0xc000, FetchC000);
        }

        private void Fetch0000(ushort address, ref byte value)
        {
            if (VdosRequested && !VdosActive) EnterVdos();
            if ((address >> 8) == 0x3d && (regs[0x21] & 5) == 1) DOSEN = true;
            ReadMem0000(address, ref value);
        }

        private void FetchOutsideZero()
        {
            // Keep DOS asserted while the VDOS handler executes in upper RAM.
            if (!VdosRequested) DOSEN = false;
            else if (!VdosActive) EnterVdos();
        }

        private void Fetch4000(ushort a, ref byte v) { FetchOutsideZero(); ReadMem4000(a, ref v); }
        private void Fetch8000(ushort a, ref byte v) { FetchOutsideZero(); ReadMem8000(a, ref v); }
        private void FetchC000(ushort a, ref byte v) { FetchOutsideZero(); ReadMemC000(a, ref v); }

        // Host snapshot restoration uses IMemoryDevice.CMR0. Guest I/O and
        // ResetState use base.CMR0 and never enter this compatibility path.
        public override byte CMR0
        {
            get { return base.CMR0; }
            set
            {
                lock48 = false;
                regs[0x21] = 0x40; // classic 128K paging, ROM selected by DOS and bit 4
                bool handled = false;
                Out7ffd(0x7ffd, value, ref handled);
                // Classic files carry no TS palette. Use the TS-BIOS ZX bank
                // instead of inheriting the last program's CRAM or a blank screen.
                for (int i = 0; i < 16; ++i)
                {
                    int level = (i & 8) == 0 ? 16 : 24;
                    int rgb = ((i & 2) != 0 ? level << 10 : 0) |
                              ((i & 4) != 0 ? level << 5 : 0) | ((i & 1) != 0 ? level : 0);
                    video.DmaColor(240 + i, i == 8 ? 0x2108 : rgb);
                }
            }
        }

        private void Out7ffd(ushort address, byte value, ref bool handled)
        {
            if (handled || lock48) return;
            handled = true;
            int mode = regs[0x21] >> 6;
            bool narrow = mode == 1 || (mode == 2 && opLock);
            int high = narrow ? 0 : (value >> 6) | (mode == 3 ? (value & 32) >> 3 : 0);
            lock48 = mode != 3 && (value & 32) != 0;
            regs[0x21] = (byte)((regs[0x21] & 254) | ((value >> 4) & 1));
            regs[0x13] = (byte)((high << 3) | (value & 7));
            WriteRegister(1, (byte)(5 | ((value >> 2) & 2)));
            video.SelectZxPage(regs[1]);
            base.CMR0 = value;
            UpdateMapping();
        }

        // zports.v has one wait_addr latch shared by DFF7, xxEF and DMAWPA.
        // The FPGA latches the address even without a configured modem.
        internal byte WaitAddress
        {
            get { return dma.WaitAddress; }
            set { dma.WaitAddress = value; }
        }

        private void ReadCom(ushort port, ref byte value, ref bool handled)
        {
            if (handled) return;
            AdvanceDma();
            WaitAddress = (byte)(port >> 8);
            if (ZiFi != null) ZiFi.Read(port, ref value, ref handled);
        }

        private void WriteCom(ushort port, byte value, ref bool handled)
        {
            if (handled) return;
            AdvanceDma();
            WaitAddress = (byte)(port >> 8);
            if (ZiFi != null) ZiFi.Write(port, value, ref handled);
        }

        private byte ReadWait(int request, long clock)
        {
            // zwait.v presents a two-bit one-hot device status. Both
            // unused selections give status 0 and the AVR replies with 0.
            switch (request >> 8)
            {
                case 0: return cmos == null ? (byte)255 : cmos.ReadWait((byte)request);
                case 1: return ZiFi == null ? (byte)255 : ZiFi.ReadWait((byte)request, clock);
                default: return 0;
            }
        }

        private void Out(ushort address, byte value, ref bool handled)
        {
            if (handled) return;
            handled = true;
            WriteRegister(address >> 8, value);
        }

        private void In(ushort address, ref byte value, ref bool handled)
        {
            if (handled) return;
            handled = true;
            int reg = address >> 8;
            switch (reg)
            {
                case 0:
                    value = (byte)((powerUp ? 64 : 0) | (Board != null ? 6 : Ft == null ? 0 : 7));
                    powerUp = false;
                    break;
                case 0x12: case 0x13: value = regs[reg]; break;
                case 0x27:
                    AdvanceDma();
                    value = (byte)(dma.Busy ? 128 : 0);
                    break;
                default: value = 0xff; break;
            }
        }

        private void WriteRegister(int reg, byte value)
        {
            if (reg <= 7 || reg == 15 || (reg >= 0x16 && reg <= 0x19) ||
                (reg >= 0x40 && reg <= 0x47)) video.BeforeChange();
            if (reg == 0 || reg == 2) timing.BeforeModeWrite(cpu.Tact);
            if (reg == 0 && Board != null) Board.SelectMonitor((value & 4) != 0, cpu.Tact);
            // A transfer can end between the last poll and an INTMASK write.
            // Sample its edge while the old mask is still in effect.
            if (reg == 0x2a) AdvanceDma();
            regs[reg] = value;
            if (reg == 4 || reg == 5) video.ReloadY();
            if (reg == 0x2a) video.SetInterruptMask(value);
            if ((reg >= 0x10 && reg <= 0x13) || reg == 0x21) UpdateMapping();
            if (reg == 0x20)
            {
                regs[0x2b] = (byte)((value & 4) == 0 ? 0 : 15);
                requestedRate = 1 << Math.Min(value & 3, 2);
            }
            if (reg >= 0x22 && reg <= 0x24) DecodeFrameInterrupt();
            if ((reg >= 0x1a && reg <= 0x1f) || (reg >= 0x25 && reg <= 0x28) || reg == 0x2d)
                dma.Write(reg, value, cpu.Tact);
        }

        // FMAPS is an additional write strobe. It does not replace a mapped RAM
        // write. CRAM and SFILE share one low-byte latch, committed on odd writes.
        private void MappedWrite(ushort addr, byte value)
        {
            if ((regs[0x15] & 31) != (16 | (addr >> 12))) return;
            var offset = addr & 4095;
            if (offset < 1024)
            {
                if ((addr & 1) == 0) lower = value;
                else if (offset < 512) video.SetColor(offset >> 1, (value << 8) | lower);
                else
                {
                    video.BeforeChange();
                    sprites[offset - 513] = lower;
                    sprites[offset - 512] = value;
                }
            }
            else if (offset < 1280)
            {
                int reg = offset & 255, window = addr >> 14;
                if (reg == 0x10 + window || (window == 0 && reg == 0x21))
                    timing.LatchRemap(addr, PageZero, VdosActive, cpu.Tact);
                WriteRegister(reg, value);
            }
        }

        protected override void WriteMem0000(ushort a, byte v) { base.WriteMem0000(a, v); MappedWrite(a, v); }
        protected override void WriteMem4000(ushort a, byte v) { base.WriteMem4000(a, v); MappedWrite(a, v); }
        protected override void WriteMem8000(ushort a, byte v) { base.WriteMem8000(a, v); MappedWrite(a, v); }
        protected override void WriteMemC000(ushort a, byte v) { base.WriteMemC000(a, v); MappedWrite(a, v); }

        protected override void ReadMem0000(ushort a, ref byte v) { AdvanceDma(); base.ReadMem0000(a, ref v); }
        protected override void ReadMem4000(ushort a, ref byte v) { AdvanceDma(); base.ReadMem4000(a, ref v); }
        protected override void ReadMem8000(ushort a, ref byte v) { AdvanceDma(); base.ReadMem8000(a, ref v); }
        protected override void ReadMemC000(ushort a, ref byte v) { AdvanceDma(); base.ReadMemC000(a, ref v); }

        internal byte[] SpriteFile { get { return sprites; } }
        internal byte[] Registers { get { return regs; } }
        internal void AdvanceDma() { if (dma.Busy) dma.Advance(cpu.Tact); }

        public int CpuClockMultiplier { get { return rate; } }
        public int MaxCpuClockMultiplier { get { return 8; } }
        // Decode the three register bytes on a write (port or FMAPS), not
        // once per opcode. Invalid columns do not carry into the next row.
        private void DecodeFrameInterrupt()
        {
            int row = ((regs[0x24] & 1) << 8) | regs[0x23];
            FrameInterruptStart = row < 320 && regs[0x22] < 224
                ? (row * 224 + regs[0x22]) * 8 : -1;
        }

        public bool RefreshPending { get { return rate != requestedRate; } }

        public void LatchClockAtRefresh()
        {
            int next = requestedRate;
            if (rate == next) return;
            video.ChangeInterruptClock(rate, next);
            rate = next;
        }

        public int GetPortWait(ushort address)
        {
            return GetPortWait(address, false);
        }

        public int GetPortWait(ushort address, bool write)
        {
            int port = address & 255;
            // zclock.v gives vdos_off priority over the 14 MHz I/O stall.
            if (VdosActive && (port & 0x9f) == 0x1f)
            {
                video.PauseInterruptForWait(cpu.Tact, 4);
                return 4;
            }
            if (rate == 4 && ((port == 0xfd && address >= 0x8000) ||
                (FloppyPortsOpen && (port & 0x9f) == 0x1f)))
            {
                video.PauseInterruptForWait(cpu.Tact, 8);
                return 8;
            }
            // ide.v: five occupied states, followed by zports.v sampling rdy.
            if (dma.Ide != null && dma.Ide.TsRequestsWord(port, write))
            {
                video.PauseInterruptForWait(cpu.Tact, 6);
                return 6;
            }
            // Same AVR SPI wire time as DEV_WTP. zint.v freezes its pulse
            // for WAIT. AVR scheduling and overlapping requests are not timed.
            if (port == 0xef || ((address & 0x41ff) == 0x01f7 &&
                cmos != null && (VdosActive || (!DOSEN && cmos.ClockEnabled))))
            {
                int wait = TsDma.WireClocks(port == 0xef ? 0x100 : WaitAddress);
                video.PauseInterruptForWait(cpu.Tact, wait);
                return wait;
            }
            return 0;
        }
        // The TS cache survives I/O and interrupt acknowledge. Invalidation
        // is on physical word writes, unlike a one-word prefetch buffer.
        public void InvalidateMemoryBuffer() { }
        public int CompleteMemoryAccess(ushort address, CpuMemoryAccess access, long masterTact, ref byte value)
        {
            int delay = timing.Access(address, access, masterTact, rate, PageZero, VdosActive, ref value);
            if (access == CpuMemoryAccess.Opcode) opLock = ((value ^ (value << 1)) & 128) == 0;
            if (access == CpuMemoryAccess.Opcode && (address >> 8) == 0x3d &&
                (regs[0x21] & 5) == 1) delay = Math.Max(4, delay);
            if (delay != 0) video.PauseInterruptForWait(masterTact, delay);
            return delay;
        }
    }
}
