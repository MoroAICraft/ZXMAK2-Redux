namespace ZXMAK2.Hardware.TsConf
{
    // Standard TS-Labs common/dma.v. The lower address bits for an aligned
    // restart come from the address ports, not the current running counters.
    internal sealed class TsDma
    {
        private const int Mask = 0x3ffffe;
        private const int Copy = 1, Blit = 0x81, FromSpi = 2, ToSpi = 0x82;
        private const int Fill = 4, ToPalette = 0x84, ToSprites = 0x85;
        private readonly byte[][] ram;
        private readonly byte[] sprites;
        private readonly TsBusTiming timing;
        private int source, destination, words, count, left, lines, step, srcLow, dstLow;
        private bool alignSource, alignDestination;
        private long next;
        private int operation, data;
        private enum Phase { Read, Merge, Write, WaitLow, WaitHigh }
        private Phase phase;
        private const int FromIde = 3, ToIde = 0x83, AddBlit = 6;
        private const int FromWait = 7;
        internal byte WaitAddress;
        private int waitDevice, waitRequest;
        internal System.Func<int, long, byte> WaitRead;
        private bool saturated;
        internal Evo.IdePentEvo Ide;
        internal Evo.ZsdPentEvo Sd;
        internal Ft812 Ft;
        internal Vdac4 Board;
        internal UlaTsConf Video;
        internal System.Action Completed;
        public bool Busy { get { return lines > 0; } }

        public TsDma(byte[][] ram, TsBusTiming timing, byte[] sprites)
        {
            this.ram = ram;
            this.timing = timing;
            this.sprites = sprites;
        }

        private int Shift(byte value, long clock)
        {
            if (Board != null) return Board.Transfer(value,clock);
            return Ft != null ? Ft.Transfer(value,clock) : Sd == null ? 255 : Sd.TsTransfer(value);
        }

        public void Reset()
        {
            source = destination = count = words = lines = left = srcLow = dstLow = 0;
            WaitAddress = 0;
            waitDevice = waitRequest = 0;
            phase = Phase.Read;
        }

        private static int Address(int address, int part, int value)
        {
            switch (part)
            {
                case 0: return (address & ~255) | (value & 254);
                case 1: return (address & ~0x3f00) | ((value & 63) << 8);
                default: return (address & 0x3fff) | (value << 14);
            }
        }

        public void Write(int reg, byte value, long tact)
        {
            Advance(tact);
            if (reg >= 0x1a && reg <= 0x1c)
            {
                source = Address(source, reg - 0x1a, value);
                srcLow = Address(srcLow, reg - 0x1a, value) & 511;
            }
            if (reg >= 0x1d && reg <= 0x1f)
            {
                destination = Address(destination, reg - 0x1d, value);
                dstLow = Address(dstLow, reg - 0x1d, value) & 511;
            }
            if (reg == 0x25) waitDevice = value & 3;
            if (reg == 0x2d) WaitAddress = value;
            if (reg == 0x26) words = value;
            if (reg == 0x28) count = value;
            if (reg != 0x27) return;
            operation = value & 0x87;
            switch (operation)
            {
                case FromSpi: case ToSpi: case Copy: case Blit:
                case ToPalette: case ToSprites: case Fill: case FromWait: break;
                case FromIde: case ToIde:
                    if (Ide == null) { lines = 0; return; }
                    break;
                // TS-Labs XTR_FEAT on the IDE-less board: additive BLT2.
                case AddBlit:
                    if (Ft == null && Board == null) { lines = 0; return; }
                    saturated = (value & 64) != 0;
                    break;
                default: lines = 0; return;
            }
            step = (value & 8) == 0 ? 256 : 512;
            alignSource = (value & 32) != 0;
            alignDestination = (value & 16) != 0;
            left = words + 1;
            lines = count + 1;
            phase = Phase.Read;
            next = tact + (operation == FromSpi || operation == ToSpi ? 34 :
                operation == FromIde ? 10 : 4);
            if (operation == FromWait) BeginWait(tact, Phase.WaitLow);
        }

        private void BeginWait(long clock, Phase lane)
        {
            // zwait.v and zx_wait_task(): one AVR reply per byte. Latch
            // the request here, consume the input only on the reply edge.
            phase = lane;
            waitRequest = (waitDevice << 8) | WaitAddress;
            // 11.0592 MHz AVR, SPI /2. Status and data take two bytes,
            // a full Gluk address three more. Wire time rounded up to TS
            // master clocks, without a guessed AVR polling/processing cost.
            next = clock + WireClocks(waitRequest);
        }

        internal static int WireClocks(int request) { return request < 0xf0 ? 203 : 82; }

        private int Increment(int address, bool align, int low)
        {
            if (!align) return (address + 2) & Mask;
            var high = address & ~(step - 1);
            return left == 1 ? ((high + step) & Mask) | (low & (step - 1)) : high | ((address + 2) & (step - 1));
        }

        private int Read(int address)
        {
            var bytes = ram[address >> 14];
            int i = address & 0x3ffe;
            return bytes[i] | bytes[i + 1] << 8;
        }

        private void Store(int word)
        {
            var bytes = ram[destination >> 14];
            int i = destination & 0x3ffe;
            bytes[i] = (byte)word;
            bytes[i + 1] = (byte)(word >> 8);
        }

        private int Blend(int src, int dst)
        {
            // ASZ=0: four independent nibbles. ASZ=1: two independent bytes.
            int mask = step == 512 ? 255 : 15;
            if (operation == AddBlit)
            {
                int result = 0, width = step == 512 ? 8 : 4;
                for (int bit = 0; bit < 16; bit += width)
                {
                    int sum = ((src >> bit) & mask) + ((dst >> bit) & mask);
                    result |= (saturated && sum > mask ? mask : sum & mask) << bit;
                }
                return result;
            }
            for (int field = mask; field < 65536; field *= mask + 1)
                if ((src & field) == 0) src |= dst & field;
            return src;
        }

        public void Advance(long tact)
        {
            while (lines != 0 && tact >= next)
            {
                if (phase == Phase.WaitLow || phase == Phase.WaitHigh)
                {
                    // No DRAM grant and no Z80 WAIT for either device phase.
                    // A blocked RAM store must not consume another FIFO byte.
                    int reply = WaitRead == null ? 255 : WaitRead(waitRequest, next);
                    if (phase == Phase.WaitLow)
                    {
                        data = reply;
                        BeginWait(next, Phase.WaitHigh);
                    }
                    else
                    {
                        data |= reply << 8;
                        source = Increment(source, alignSource, srcLow);
                        phase = Phase.Write;
                        next = (next + 7) & ~3L;
                    }
                    continue;
                }
                bool spi = operation == FromSpi || operation == ToSpi;
                bool ide = operation == FromIde || operation == ToIde;
                // Two distinct phases for RAM to IDE. The ATA strobe occurs
                // after the DRAM grant, before the next request or completion.
                bool ideWrite = operation == ToIde && phase == Phase.Write;
                int page = operation == ToPalette || operation == ToSprites ? -2 :
                    phase == Phase.Write || operation == FromSpi || operation == FromIde ? destination >> 14 : -1;
                // A DRAM grant transfers one word. Read and write are separate
                // so overlapping copies and CPU writes observe the latched data.
                long clock = next;
                next += 4;
                if (!ideWrite && (!timing.Available((clock - 4) >> 2) || !Video.DmaSlot(clock, page))) continue;
                if (ide)
                {
                    // common/ide.v uses a five-stage shift register and a new
                    // request cycle. Approximate the grant boundary in master clocks.
                    if (operation == FromIde)
                    {
                        Store(Ide.TsReadWord());
                        next += 6;
                    }
                    else if (!ideWrite)
                    {
                        data = Read(source);
                        phase = Phase.Write;
                        next += 2;
                        continue;
                    }
                    else Ide.TsWriteWord((ushort)data);
                }
                else if (spi)
                {
                    if (operation == FromSpi)
                        Store(Shift(255,clock) | (Shift(255,clock) << 8));
                    else if (Sd != null || Ft != null || Board != null)
                    {
                        int word = Read(source);
                        Shift((byte)word,clock);
                        Shift((byte)(word >> 8),clock);
                    }
                    next += 30;
                }
                else if (phase == Phase.Read)
                {
                    data = Read(source);
                    if (operation == ToPalette) Video.DmaColor((destination >> 1) & 255, data);
                    else if (operation == ToSprites)
                    {
                        sprites[destination & 510] = (byte)data;
                        sprites[(destination & 510) + 1] = (byte)(data >> 8);
                    }
                    else
                    {
                        source = Increment(source, alignSource, srcLow);
                        phase = operation == Blit || operation == AddBlit ? Phase.Merge : Phase.Write;
                        continue;
                    }
                }
                else if (phase == Phase.Merge)
                {
                    data = Blend(data, Read(destination));
                    phase = Phase.Write;
                    continue;
                }
                else Store(data);

                if (operation == ToPalette || operation == ToSprites || spi || ide)
                    source = Increment(source, alignSource, srcLow);
                destination = Increment(destination, alignDestination, dstLow);
                phase = operation == Fill ? Phase.Write : Phase.Read;
                if (--left == 0)
                {
                    left = words + 1;
                    if (--lines == 0 && Completed != null) Completed();
                }
                if (operation == FromWait && lines != 0) BeginWait(clock, Phase.WaitLow);
            }
        }
    }
}
