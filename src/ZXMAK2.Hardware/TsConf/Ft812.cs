using System;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Host.Entities;

namespace ZXMAK2.Hardware.TsConf
{
    // FT81x programming guide, TS-Labs top.v / zports.v and ft812sdk.
    // The device runs on guest clocks. No host-time waits or worker threads.
    internal sealed partial class Ft812
    {
        private readonly CpuUnit cpu;
        private readonly Evo.ZsdPentEvo sd;
        // The optional third MiB is allocated once, on the first FT_CFG
        // request. ramBytes is the decoded range, including for DMA and 3D.
        private byte[] ram;
        private int ramBytes;
        private readonly bool tang;
        private bool externalClock;
        private int multiplier;
        internal bool NeedsPresent { get { return dirty; } }
        private readonly byte[] reg = new byte[4096];
        private readonly byte[] dl = new byte[8192], active = new byte[8192];
        private readonly byte[] fifo = new byte[4096];
        private byte shift;
        private int header, pos, addr, mhz;
        private bool selected, stream, sleeping, asserted, edge, dirty;
        private bool tangDlBank;

        internal uint TangStatus(long time)
        {
            // A LINK read observes the level. It must not consume the INT edge
            // or acknowledge REG_INT_FLAGS on behalf of the emulated CPU.
            MoveTo(time);
            return (asserted ? 0 : 1u << 30) | (tangDlBank ? 1u << 29 : 0) |
                ((uint)(reg[0x20] & 1) << 28) | (ramBytes == 0x300000 ? 1u << 27 : 0) |
                (uint)(wr & 4095);
        }
        // Time in units of 1/28 of a core cycle. One TS master tick adds
        // mhz units. Never quantize each scanline or frame independently.
        private long at, origin, coreBase, rasterBase, phase, frameUnits, lineUnits, deadline;
        private int power, readCounter, readStart;
        internal FrameVideo Output { get; private set; }

        internal Ft812(CpuUnit cpu, Evo.ZsdPentEvo sd) : this(cpu, sd, false) { }

        internal Ft812(CpuUnit cpu, Evo.ZsdPentEvo sd, bool tang)
        {
            this.tang = tang;
            ramBytes = tang ? 2 << 20 : 1 << 20;
            ram = new byte[ramBytes];
            this.cpu = cpu;
            this.sd = sd;
            Output = new FrameVideo(640, 480, 1F) { CadenceHz = 50 };
            if (!tang) Reset();
        }

        internal void Reset()
        {
            shift = 255;
            selected = false;
            pos = 0;
            at = cpu.Tact;
            mhz = 48; // existing VDAC2 startup preset, SDK mode 0
            ResetChip();
        }

        // Slot 1 starts active with CLKEXT x8. Its SDRAM belongs to
        // this bitstream, whereas a command reset alone keeps RAM_G.
        internal void LoadTang(long time)
        {
            tangDlBank = false;
            ramBytes = 2 << 20;
            Array.Clear(ram,0,ram.Length);
            Array.Clear(fifo,0,fifo.Length);
            externalClock = true;
            multiplier = 8;
            mhz = 64;
            pos = 0;
            at = time;
            ResetChip();
        }

        internal void ConfigureTangMemory(bool expanded)
        {
            int length = expanded ? 3 << 20 : 2 << 20;
            if (!tang || ramBytes == length) return;
            if (ram.Length < length) Array.Resize(ref ram, length);
            ramBytes = length;
            InvalidatePixels();
            dirty = true;
        }

        internal byte ExchangeTang(byte data, long time)
        {
            MoveTo(time);
            return Exchange(data);
        }

        // Only LX7 submits a complete write with a single timestamp. The
        // three SPI address bytes have already run MoveTo. With no pending
        // events, every payload byte would see the same clock and memory.
        internal void WriteTangPayload(byte[] buffer, int offset, int count, long time)
        {
            if (tang && pos == 3 && (header & 192) == 128 && !stream && !sleeping &&
                time == at && time >= rasterBase && time < videoAt && time < nextAudio &&
                time < deadline && time < flagAt && count > 0)
            {
                byte[] storage = null;
                int start = addr;
                if (addr <= ramBytes - count) storage = ram;
                else if (addr >= 0x300000 && addr <= 0x302000 - count)
                {
                    storage = dl;
                    start -= 0x300000;
                }
                else if (addr >= 0x308000 && addr <= 0x309000 - count)
                {
                    storage = fifo;
                    start -= 0x308000;
                }
                if (storage != null)
                {
                    Buffer.BlockCopy(buffer, offset, storage, start, count);
                    if (storage == ram)
                    {
                        InvalidatePixels();
                        dirty = true;
                    }
                    pos = 4;
                    addr += count;
                    return;
                }
            }
            // Commands, register side effects, range crossings and any
            // pending clock transition still use the ordinary SPI path.
            for (int i = 0; i < count; ++i) ExchangeTang(buffer[offset+i], time);
        }

        // Host reset can interrupt a burst without completing a command.
        internal void AbortTang() { pos = partialBytes = 0; }

        internal void EndTang(long time)
        {
            partialBytes = 0;
            MoveTo(time);
            if (pos == 3)
            {
                if (header == 0 && addr == 0)
                {
                    if (sleeping)
                    {
                        sleeping = false;
                        power = 0;
                        dirty = true;
                        origin = rasterBase = at;
                        Schedule();
                    }
                }
                else if ((header & 192) == 64) HostCommand(header, (addr >> 8) & 255);
            }
            pos = 0;
        }

        private void MoveTo(long time)
        {
            if (time >= videoAt) AdvanceVideo(time);
            if (time >= nextAudio) AdvanceAudio(time);
            if (time >= deadline || time >= flagAt) AdvanceRaster(time);
            else if (time < rasterBase) Rebase(time);
            at = time;
        }

        private void ResetChip()
        {
            InvalidatePixels();
            Array.Clear(maps, 0, maps.Length);
            Array.Clear(entryMaps, 0, entryMaps.Length);
            pendingHandles = false;
            tags = null;
            tagX = tagY = 0;
            Array.Clear(reg, 0, reg.Length);
            Array.Clear(active, 0, active.Length);
            Array.Clear(dl, 0, dl.Length);
            Put(ram, 0xc0000, 0x00011208); // writable after reset
            reg[0] = 0x7c;
            Put(reg, 12, tang ? 60000000 : mhz * 1000000);
            if (tang)
            {
                Put(reg,0x30,43);
                Put(reg,0x3c,41);
                Put(reg,0x44,12);
                Put(reg,0x50,10);
                Put(reg,0x60,1);
                Put(reg,0x68,1);
                reg[0x80] = reg[0x84] = 255;
                Put(reg,0xc0,8000);
            }
            Put(reg, 0x2c, 548);
            Put(reg, 0x34, 480);
            Put(reg, 0x40, 292);
            Put(reg, 0x48, 272);
            Put(reg, 0x124, unchecked((int)0x80008000));
            Put(reg, 0x11c, unchecked((int)0xffffffff));
            if (!tang)
            {
                ResetAudio();
                // VDAC2 RevA/B: VPU pads 23..26 have no panel attached.
                // REG_TAG is a separate, software-controlled screen query.
                Put(reg,0x104,3);
                Put(reg,0x108,1);
                Put(reg,0x10c,6000);
                Put(reg,0x110,3);
                Put(reg,0x114,7);
                Put(reg,0x118,0xffff);
                Put(reg,0x120,0x7fff);
                Put(reg,0x128,unchecked((int)0x80008000));
                Put(reg,0x18c,unchecked((int)0x80000000));
                // FT812 reset values. The host frame carries digital color,
                // before quantization and spreading on the physical LCD pins.
                Put(reg,0x60,1);
                Put(reg,0x68,1);
                Put(reg,0x150,65536);
                Put(reg,0x160,65536);
            }
            reg[0xb0] = 255;
            sleeping = asserted = edge = false;
            dirty = true;
            power = 0;
            origin = at;
            coreBase = 0;
            ResetCommands();
            SetPeriod();
        }

        private static int Get(byte[] p, int a)
        {
            return p[a] | (p[a+1] << 8) | (p[a+2] << 16) | (p[a+3] << 24);
        }

        private static void Put(byte[] p, int a, int x)
        {
            p[a] = (byte)x;
            p[a+1] = (byte)(x >> 8);
            p[a+2] = (byte)(x >> 16);
            p[a+3] = (byte)(x >> 24);
        }

        private int R(int a) { return reg[a] | (reg[a+1] << 8); }

        private long CoreTime()
        {
            // Keep the fractional cycle when the PLL is stopped and restarted.
            const long modulus = 28L << 32;
            return (coreBase + (sleeping ? 0 : (at-origin)%modulus*mhz)) % modulus;
        }

        private void SetPeriod()
        {
            rasterBase = at;
            phase = 0;
            lineUnits = (R(0x2c) & 4095) * 28L * reg[0x70];
            frameUnits = lineUnits * (R(0x40) & 4095);
            // Tang counts frames at the end of the visible window. This
            // phase shift is a whole number of lines, including for SWAP_LINE.
            if (tang && frameUnits != 0)
            {
                int end = Math.Max(1, (R(0x44) & 4095) + (R(0x48) & 4095));
                phase = Math.Max(0L, frameUnits - end*lineUnits);
            }
            Schedule();
            if (!sleeping && reg[0x70] == 0 && reg[0x54] != 0)
                FinishSwap();
        }

        private void Schedule()
        {
            if (sleeping || frameUnits == 0) { deadline = long.MaxValue; return; }
            long remaining = reg[0x54] == 1 ? lineUnits - phase % lineUnits : frameUnits - phase;
            if (syncFence)
            {
                // BRT_AN_088 5.67: end of active scan, before the front porch.
                // Keep sub-clock phase across consecutive CMD_SYNC commands.
                long end = ((R(0x44) & 4095) + (R(0x48) & 4095)) * lineUnits;
                if (end <= 0 || end > frameUnits) end = frameUnits;
                long toBlank = end > phase ? end - phase : frameUnits - phase + end;
                long ticks = (toBlank + mhz - 1) / mhz;
                syncAt = rasterBase > long.MaxValue - ticks ? long.MaxValue : rasterBase + ticks;
                remaining = Math.Min(remaining, toBlank);
            }
            long delay = (remaining + mhz - 1) / mhz;
            deadline = rasterBase > long.MaxValue-delay ? long.MaxValue : rasterBase+delay;
        }

        private void AdvanceRaster(long time)
        {
            // No per-line loop. If a batch spans several swaps, unblock the
            // command processor at each actual boundary in FIFO order.
            // CMD_INTERRUPT runs even with PCLK stopped. A batch can
            // finish one delay, start another and cross a scan boundary.
            while ((time >= deadline && deadline != long.MaxValue) ||
                   (time >= flagAt && flagAt != long.MaxValue))
            {
                if (flagAt < deadline)
                {
                    at = flagAt;
                    flagAt = long.MaxValue;
                    if (!fault)
                    {
                        CommandFlag();
                        if (!tang) rd = (rd + 8) & 4095;
                        Pump(true);
                    }
                    continue;
                }
                bool swap = reg[0x54] != 0;
                // Bound the product even for debugger jumps across years.
                const long maxStep = 1L << 55;
                long end = Math.Min(time,flagAt);
                at = swap || syncFence ? deadline : end-rasterBase > maxStep ? rasterBase+maxStep : end;
                bool release = syncFence && at == syncAt;
                long total = phase + (at-rasterBase)*mhz;
                long frames = total / frameUnits;
                phase = total - frames*frameUnits;
                rasterBase = at;
                if (frames != 0)
                {
                    Put(reg,4,unchecked(Get(reg,4) + (int)frames));
                    if (!tang)
                    {
                        tagX = R(0x74) & 2047;
                        tagY = R(0x78) & 2047;
                    }
                }
                if (swap && (reg[0x54] == 1 || frames != 0)) FinishSwap();
                if (release)
                {
                    syncFence = false;
                    rd = (rd + 4) & 4095;
                    Pump(true);
                }
                Schedule();
                if (demo && frames != 0) StepDemo();
            }
        }

        private void Rebase(long time)
        {
            if (videoAt != long.MaxValue) videoAt = AfterVideoTick(time,Math.Max(0,videoAt-at));
            if (videoClock != 0) videoClock = AfterVideoTick(time,Math.Max(0,videoClock-at));
            // Debug reset can set CPU.Tact to zero after resetting the bus.
            if (flagAt != long.MaxValue) flagAt = time+Math.Max(0,flagAt-at);
            origin = rasterBase = at = time;
            phase = coreBase = 0;
            Schedule();
        }

        private void Irq(int flags)
        {
            reg[0xa8] |= (byte)flags;
            bool next = (reg[0xac] & 1) != 0 && (reg[0xb0] & reg[0xa8]) != 0;
            edge |= !asserted && next;
            asserted = next;
        }

        private void RequestSwap(int mode)
        {
            mode &= 3;
            if (mode != 1 && mode != 2) return;
            reg[0x54] = (byte)mode;
            // FT81x Programmer Guide 2.3: submit the first list before
            // PCLK starts. There is no active scan to wait for in this case.
            if (reg[0x70] == 0)
            {
                FinishSwap();
                return;
            }
            if (frameUnits != 0 && !sleeping)
            {
                phase += (at-rasterBase)*mhz;
                rasterBase = at;
            }
            Schedule();
        }

        private void FinishSwap()
        {
            if (!tang) AdvanceHandles();
            else tangDlBank = !tangDlBank;
            // The swap and interrupt still happen on an unchanged list.
            // RAM_G, size changes and macros independently mark the output dirty.
            if (dirty || !SameCommands(active,dl,dl.Length))
            {
                Buffer.BlockCopy(dl,0,active,0,dl.Length);
                dirty = true;
                pendingHandles = !tang;
            }
            reg[0x54] = 0;
            Irq(1);
            // A direct REG_DLSWAP must not generate a spurious CMDEMPTY.
            if (swapFence) Pump();
        }

        internal bool Tick(long time)
        {
            if (time >= videoAt) AdvanceVideo(time);
            if (time >= nextAudio) AdvanceAudio(time);
            if (time >= deadline || time >= flagAt) AdvanceRaster(time);
            else if (time < rasterBase) Rebase(time);
            bool pulse = edge;
            edge = false;
            return pulse;
        }

        internal void Select(ushort port, byte data, ref bool handled)
        {
            if (handled) return;
            if (sd != null) sd.TsSelect(port, data, ref handled);
            handled = true;
            bool ft = (data & 4) != 0;
            if (ft != selected)
            {
                // ACTIVE is also a read from RAM_G address zero. The end of
                // the three-byte transaction distinguishes the host command.
                if (selected && pos == 3 && header == 0 && addr == 0 && sleeping)
                {
                    at = cpu.Tact;
                    if (power == 0x43 || power == 0x50)
                    {
                        mhz = 48;
                        ResetChip();
                    }
                    else
                    {
                        sleeping = false;
                        power = 0;
                        dirty = true;
                        rasterBase = origin = at;
                        Schedule();
                    }
                }
                pos = 0;
                selected = ft;
            }
        }

        internal void Status(ushort port, ref byte data, ref bool handled)
        {
            if (!handled) { data = 0; handled = true; }
        }

        internal void WriteSpi(ushort port, byte data, ref bool handled)
        {
            if (!handled) { handled = true; Transfer(data,cpu.Tact); }
        }

        internal void ReadSpi(ushort port, ref byte data, ref bool handled)
        {
            if (!handled) { handled = true; data = Transfer(255,cpu.Tact); }
        }

        // #57 returns the PREVIOUS shift. FT memory reads also need their
        // own dummy byte. CPU and DMA access exactly the same transaction.
        internal byte Transfer(byte data, long time)
        {
            if (selected) MoveTo(time);
            byte old = shift;
            shift = selected ? Exchange(data) : sd == null ? (byte)255 : sd.TsShift(data);
            return old;
        }

        private byte Exchange(byte data)
        {
            switch (pos)
            {
                case 0:
                    header = data;
                    addr = (data & 63) << 16;
                    ++pos;
                    return 0;
                case 1:
                    addr |= data << 8;
                    ++pos;
                    return 0;
                case 2:
                    addr |= data;
                    readStart = addr;
                    ++pos;
                    stream = addr == 0x302578;
                    if (!tang && (header & 192) == 64) HostCommand(header, (addr >> 8) & 255);
                    return 0;
                case 3:
                    ++pos;
                    if ((header & 128) == 0) return 0;
                    break;
            }
            if (sleeping || (header & 64) != 0) return 0;
            byte value = 0;
            if ((header & 128) == 0)
            {
                // Capture a counter at the first returned byte, including
                // unaligned reads. A carry mid-burst must not tear the value.
                if (addr >= 0x302004 && addr < 0x30200c)
                {
                    if ((addr & 3) == 0 || addr == readStart)
                        readCounter = addr < 0x302008 ? Get(reg,4) : unchecked((int)(CoreTime()/28));
                    value = (byte)(readCounter >> (8*(addr & 3)));
                }
                else value = Read(addr);
            }
            else if (stream) Enqueue(data);
            else Write(addr, data);
            addr = (addr + 1) & 0x3fffff;
            return value;
        }

        private void HostCommand(int command, int arg)
        {
            if (tang)
            {
                switch (command)
                {
                    case 0x43: case 0x50:
                        ResetChip();
                        break;
                    case 0x44: case 0x48:
                        if (externalClock != (command == 0x44))
                        {
                            bool asleep = sleeping;
                            int oldPower = power;
                            externalClock = command == 0x44;
                            mhz = Math.Min(243, (externalClock ? 8 : 12)*multiplier);
                            ResetChip();
                            sleeping = asleep;
                            power = oldPower;
                            Schedule();
                        }
                        return;
                    case 0x61: case 0x62:
                        int n = arg & 63;
                        if (power == 0x42 && n != 1)
                        {
                            multiplier = n == 0 ? 5 : n;
                            mhz = Math.Min(243, (externalClock ? 8 : 12)*multiplier);
                        }
                        return;
                    case 0x41: if (sleeping) return; break;
                    case 0x42: if (power == 0x43 || power == 0x50) return; break;
                }
            }
            switch (command)
            {
                case 0x41: case 0x42: case 0x43: case 0x50:
                    if (!sleeping)
                    {
                        coreBase = CoreTime();
                        if (frameUnits != 0) phase += (at-rasterBase)*mhz;
                        rasterBase = at;
                    }
                    power = command;
                    sleeping = dirty = true;
                    Schedule();
                    break;
                case 0x61: case 0x62:
                    if (power != 0x42) break;
                    // The VDAC2 board uses 8 MHz as in the TS-Labs SDK.
                    int mul = arg & 63;
                    if (mul == 1 || mul > 15) break;
                    mhz = mul == 0 ? 48 : 8 * mul;
                    Put(reg, 12, mhz * 1000000);
                    break;
                case 0x68: ResetChip(); break;
            }
        }

        private byte Read(int a)
        {
            if (a < ramBytes) return ram[a];
            if (a < 0x300000) return FontByte(a);
            if (a >= 0x309014 && a < 0x30901c) return mediaPointers[a-0x309014];
            if (a >= 0x300000 && a < 0x302000) return dl[a & 8191];
            if (a >= 0x308000 && a < 0x309000) return fifo[a & 4095];
            if (a < 0x302000 || a >= 0x303000) return 0;
            a &= 4095;
            if (a == 8) Put(reg, 8, unchecked((int)(CoreTime()/28)));
            if (!tang && a == 0x7c) return ReadTag();
            byte result = reg[a];
            if (a == 0xa8) { reg[a] = 0; Irq(0); }
            return result;
        }

        private void Write(int a, byte value)
        {
            if (a < ramBytes) { ram[a] = value; InvalidatePixels(); dirty = true; return; }
            if (a >= 0x309014 && a < 0x30901c)
            {
                mediaPointers[a-0x309014] = value;
                if (a == 0x30901b) Pump();
                return;
            }
            if (a >= 0x300000 && a < 0x302000) { dl[a & 8191] = value; return; }
            if (a >= 0x308000 && a < 0x309000) { fifo[a & 4095] = value; return; }
            if (a < 0x302000 || a >= 0x303000) return;
            a &= 4095;
            if (a < 12 || a == 0xa8 || (a >= 0x574 && a < 0x578)) return;
            if (!tang && a >= 0xbc && a < 0xc0) return; // PLAYBACK_READPTR
            if (!tang && ((a >= 0x11c && a < 0x130) || (a >= 0x18c && a < 0x194))) return;
            if (!tang && (a == 0x8c || a == 0xcc))
            {
                if (a == 0xcc || (value & 1) != 0) TriggerAudio(a);
                return;
            }
            if (a >= 0xf8 && a < 0xfc && (reg[0x20] & 1) == 0) return;
            if (!tang && a >= 0x7c && a < 0x80) return;
            if (a == 0x54) { RequestSwap(value); return; }
            if (a == 0x58 && value != reg[a] && !tang) InvalidatePixels();
            bool period = a == 0x70 || (a & ~1) == 0x2c || (a & ~1) == 0x40 ||
                (tang && ((a & ~1) == 0x44 || (a & ~1) == 0x48));
            if (period && reg[a] == value) return;
            bool resume = tang && a == 0x20 && (reg[a] & 1) != 0 && (value & 1) == 0;
            reg[a] = value;
            if (a == 0x20 && (value & 1) != 0)
            {
                ResetCommands();
                Schedule();
            }
            if (resume)
            {
                rd = R(0xf8) & 4092;
                wr = R(0xfc) & 4092;
                dlBytes = R(0x100) & 8188;
                Pump();
            }
            if (tang && (a == 0x100 || a == 0x101) && wr == rd && !payload && loading == null &&
                !Waiting && !fault)
                dlBytes = R(0x100) & 8188;
            if (a == 0xac || a == 0xb0) Irq(0);
            if (a == 0xfd) Commit(R(0xfc) & 4095);
            if (period) SetPeriod();
            else if (syncFence && ((a & ~1) == 0x44 || (a & ~1) == 0x48)) ScheduleSync();
            if (a >= 0xd8 && a < 0xe0 || a >= 0x2c && a <= 0x70) dirty = true;
        }

        internal void Present()
        {
            if (!dirty) return;
            int width = R(0x34) & 2047, height = R(0x48) & 2047;
            if (width == 0 || height == 0 || reg[0x70] == 0 || sleeping)
            {
                InvalidatePixels();
                dirty = false;
                Array.Clear(Output.Buffer, 0, Output.Buffer.Length);
                return;
            }
            if (Output.Size.Width != width || Output.Size.Height != height)
            {
                InvalidatePixels();
                Output = new FrameVideo(width, height, 1F) { CadenceHz = 50 };
            }
            int angle = tang ? 0 : reg[0x58] & 7;
            if (angle == 0) Paint(width, height, Output.Buffer);
            else PaintRotated(width, height, angle);
            pendingHandles = false;
            dirty = false;
        }
    }
}
