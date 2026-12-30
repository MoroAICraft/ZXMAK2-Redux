using System;
using ZXMAK2.Engine.Interfaces;

namespace ZXMAK2.Hardware.TsConf
{
    // Standard TS-Conf, 28 MHz master, 448 DRAM slots x 320 lines.
    // See z80/zmem.v, dram/arbiter.v and video/video_mode.v.
    internal sealed class TsBusTiming
    {
        private readonly byte[] regs;
        private readonly byte[][] ram;
        private readonly int[] tags = new int[256];
        private readonly ushort[] data = new ushort[256];
        private static readonly int[] Top = { 80, 76, 56, 32 };
        private static readonly int[] Left = { 140, 108, 108, 88 };
        private static readonly int[] Offset = { 18, 6, 4, 10 };
        private static readonly int[] Slots = { 8, 4, 2, 8 };
        private long block, last, lastRequest;
        private int remaining, used;
        private long dmaGroup;
        private int videoUsed, latchedMode, latchedX;
        private long latchedStart;
        private long rowOrigin;
        private int remapAddress, remapPage;
        private long remapTact;
        private int rowIndex;
        internal TsBusTiming(byte[] registers, byte[][] pages)
        {
            regs = registers;
            ram = pages;
            Reset();
        }

        internal void Reset()
        {
            lastRequest = last = block = dmaGroup = -1;
            rowOrigin = rowIndex = 0;
            remapAddress = -1;
            latchedStart = -448;
            for (int i = 0; i < tags.Length; ++i) tags[i] = -1;
        }

        // Preserve the line's fetch schedule across writes to VConfig/GX.
        // Capturing just the first change avoids synchronising every CPU read.
        internal void BeforeModeWrite(long clock)
        {
            long start = clock / 1792 * 448;
            // A debugger or a snapshot can return to an earlier scanline.
            if (start < latchedStart || clock == start * 4) latchedStart = -448;
            if (start == latchedStart || clock == start * 4) return;
            latchedMode = regs[0];
            latchedX = regs[2];
            latchedStart = start;
        }

        private long VideoBurst(long slot, out int span, out int quota)
        {
            bool oldLine = slot >= latchedStart && slot < latchedStart + 448;
            int conf = oldLine ? latchedMode : regs[0];
            int mode = conf & 3;
            span = Slots[mode];
            quota = mode == 3 ? 4 : 1;
            if ((conf & 32) != 0) return -1;
            int size = conf >> 6;
            // Only reuse the division for slots on the same scanline. Mode,
            // scroll and arbitration still come from the individual request.
            long column = slot - rowOrigin;
            if (unchecked((ulong)column) >= 448UL)
            {
                long row = slot / 448;
                rowOrigin = row * 448;
                rowIndex = (int)(row % 320);
                column = slot - rowOrigin;
            }
            int line = rowIndex;
            if (line < Top[size] || line >= 352 - Top[size]) return -1;
            int first = Left[size] - Offset[mode] + 1;
            int gx = oldLine ? latchedX : regs[2];
            if (mode == 1) first -= gx & 3;
            if (mode == 2) first -= gx & 1;
            int pos = (int)column - first;
            if (pos < 0 || (pos & -span) >= 540 - 2 * Left[size]) return -1;
            return slot - (pos & (span - 1));
        }

        // CPU requests are serviced before the next catch-up of the DMA.
        // Within a video burst, give DRAM to the video reader first whenever
        // the CPU leaves a slot unused. DMA and TSU compete for the rest.
        internal bool Available(long slot)
        {
            if (slot == last) return false;
            int span, quota;
            long start = VideoBurst(slot, out span, out quota);
            if (start < 0) return true;
            if (start != dmaGroup)
            {
                dmaGroup = start;
                videoUsed = (int)(slot - start);
                if (start == block) videoUsed = Math.Max(0, videoUsed - used);
            }
            return videoUsed++ >= quota;
        }

        // CPU has priority until all remaining slots of an active burst
        // are needed by video. Idle slots consume the video quota first.
        private long Grant(long slot)
        {
            // A debugger can move the master clock backwards.
            if (slot < lastRequest) last = block = dmaGroup = -1;
            lastRequest = slot;
            if (slot <= last) slot = last + 1;
            int span, quota;
            long origin = VideoBurst(slot, out span, out quota);
            if (origin >= 0)
            {
                if (origin != block)
                {
                    block = origin;
                    used = 0;
                    remaining = span - quota;
                }
                if (used == remaining)
                {
                    slot = origin + span;
                    block = slot;
                    used = 0;
                }
                ++used;
            }
            return last = slot;
        }

        // EventManager completes a write *after* the FMAPS strobe. The RAM
        // select, write permission and tag belong to the bank before that strobe.
        internal void LatchRemap(ushort address, int pageZero, bool vdos, long tact)
        {
            int window = address >> 14;
            remapAddress = address;
            remapTact = tact;
            remapPage = window != 0 ? regs[16 + window] :
                (vdos || (regs[0x21] & 10) == 10) ? pageZero : -1;
        }

        internal int Access(ushort address, CpuMemoryAccess kind, long tact, int rate, int pageZero, bool vdos, ref byte value)
        {
            int window = address >> 14;
            bool write = kind == CpuMemoryAccess.Write;
            int page;
            if (write && remapAddress == address && remapTact == tact)
            {
                remapAddress = -1;
                page = remapPage;
                if (page < 0) return 0;
            }
            else
            {
                if (window == 0 && !vdos && ((regs[0x21] & 8) == 0 || (write && (regs[0x21] & 2) == 0)))
                    return 0;
                page = window == 0 ? pageZero : regs[16 + window];
            }
            int tag = (page << 5) | ((address >> 9) & 31);
            int index = (address >> 1) & 255;
            if (tags[index] == tag)
            {
                if (write) tags[index] = -1;
                else if ((regs[0x2b] & (1 << window)) != 0)
                {
                    value = (byte)(data[index] >> ((address & 1) * 8));
                    return 0;
                }
            }
            bool fast = rate == 4;
            long begin = tact + (fast ? 1 : 0);
            long slot = Grant(begin >> 2);
            long resumed = Math.Max(begin, slot << 2);
            int delay = (int)(resumed - begin);
            if (!write)
            {
                // Reads fill the word store even when this window's hits are
                // disabled. A write hit invalidates only this physical word.
                var bytes = ram[page];
                int offset = address & 0x3ffe;
                tags[index] = tag;
                data[index] = (ushort)(bytes[offset] | (bytes[offset + 1] << 8));
                if (fast)
                    delay += (kind == CpuMemoryAccess.Opcode ? 6 : 5) - (int)(resumed & 3);
            }
            return delay;
        }
    }
}
