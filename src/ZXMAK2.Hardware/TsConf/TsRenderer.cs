using System;
using System.Drawing;
using System.IO;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;

namespace ZXMAK2.Hardware.TsConf
{
    // 448 x 320 at 7 MHz, with a 360 x 288 visible raster. Use a fixed 14 MHz
    // pixel grid for both the 80-column setup screen and ordinary ZX pixels.
    internal sealed class TsRenderer : IUlaRenderer
    {
        private const int Width = 720, Height = 288, Line = 1792;
        private static readonly int[] Left = { 104, 40, 40, 0 };
        private static readonly int[] Top = { 48, 44, 24, 0 };
        private readonly bool tangPalette, extraFeatures;
        private uint[] palette = new uint[256];
        private readonly byte[][] ram;
        private byte[] regs;
        private int frame;
        internal const int FrameClocks = Line * 320;
        public int FrameLength { get { return FrameClocks; } }
        public int IntLength { get { return 256; } }
        public IFrameVideo VideoData { get; private set; }

        internal TsRenderer(MemoryTsConf memory)
        {
            tangPalette = memory.Hardware == TsHardware.Vdac4;
            extraFeatures = memory.Hardware != TsHardware.StandardIde;
            ram = memory.RamPages;
            regs = memory.Registers;
            sprites = memory.SpriteFile;
            layers = new TsLayers(ram, regs, sprites);
            VideoData = new FrameVideo(Width, Height, 2F, new Rectangle(40, 24, 640, 240)) { CadenceHz = 50 };
        }

        public void UpdateBorder(int value) { regs[15] = (byte)((line < 0 ? (regs[7] & 15) << 4 : bank) | (value & 7)); }
        public void UpdatePalette(int index, uint value) { palette[index] = value; }
        public void ReadFreeBus(int frameTact, ref byte value) { }
        public void Frame() { frame++; }

        private static uint Channel(int value, int max)
        {
            return (uint)((Math.Min(value & 31, max) * 255 + max / 2) / max);
        }

        internal void SetColor(int index, int word)
        {
            // Tang legacy_palette.sv expands PAL_SEL by a shift, without
            // replicating the upper bits. Do this before CRAM mode is lost.
            if (tangPalette && (word & 0x8000) != 0)
            {
                palette[index] = 0xff000000u | (uint)(((word & 0x7c00) << 9) |
                    ((word & 0x3e0) << 6) | ((word & 31) << 3));
                return;
            }
            // The on-board DAC saturates at 3 x 8. CRAM bit 15 selects 5-bit RGB.
            int max = (word & 0x8000) == 0 ? 24 : 31;
            palette[index] = 0xff000000u | (Channel(word >> 10, max) << 16)
                | (Channel(word >> 5, max) << 8) | Channel(word, max);
        }

        // Shadow registers in video_ports.v change at the line boundary.
        // CRAM and Border remain live. A GY write reloads the counter once,
        // including a second write of the same value.
        private TsLayers layers;
        private byte[] sprites, overlay;
        private int line = -1, conf, page, bank, gx, gy, top, left;
        private bool reloadY, active, prepared;
        private int layerStart, layerWords;

        internal void Reset()
        {
            line = -1;
            layerWords = 0;
            reloadY = true;
            overlay = null;
            layers.Reset();
        }

        internal void ReloadY() { reloadY = true; }
        internal void SelectZxPage(byte value) { page = value; }

        private static bool Contains(int pageNumber, int mode, int first)
        {
            int diff = first ^ pageNumber;
            switch (mode & 3)
            {
                case 1: return diff < 8;
                case 2: return diff < 16;
                case 3: return diff < 2;
                default: return diff == 0;
            }
        }

        internal bool IsDisplayPage(int number)
        {
            // Include the in-flight line even if a different page was just
            // queued. Tile and sprite reads can precede their visible pixels.
            return (regs[6] & 224) != 0 || Contains(number, regs[0], regs[1])
                || (line >= 0 && Contains(number, conf, page));
        }

        private void Latch(int row)
        {
            if (reloadY || row == 32 || row == 0)
                gy = regs[4] | ((regs[5] & 1) << 8);
            else if (active) gy = (gy + 1) & 511;
            reloadY = false;
            line = row;
            conf = regs[0];
            page = regs[1];
            bank = (regs[7] & 15) << 4;
            gx = regs[2] | ((regs[3] & 1) << 8);
            left = Left[conf >> 6];
            top = 32 + Top[conf >> 6];
            active = row >= top && row < 352 - top;
            layers.Latch();
            overlay = layers.ForLine(row);
            if ((conf & 16) != 0) overlay = null;
            prepared = false;
        }

        // Slots occupied by map and bitmap fetches have priority over DMA.
        // Work is charged as words from the TS trigger to the next trigger.
        internal bool LayerRequest(int slot)
        {
            int since = slot - layerStart;
            return since >= 0 && since < layerWords;
        }

        // XTR_FEAT permits a 360 x 288 TSU on top of a smaller graphics
        // area. In text mode video_out takes the low nibble of each half dot.
        private unsafe void Border(uint* dest, int x, int end, uint edge, bool wide, bool text)
        {
            if (!wide || overlay == null)
            {
                for (; x < end; ++x) dest[x] = edge;
                return;
            }
            for (; x < end; ++x)
            {
                int color = overlay[x >> 1];
                dest[x] = color == 0 ? edge : palette[text ? bank | (color & 15) : color];
            }
        }

        public unsafe void Render(uint* pixels, int startTact, int endTact)
        {
            if (startTact >= endTact) return;
            if (startTact == 0) line = -1;
            for (int row = startTact / Line; row * Line < endTact; ++row)
            {
                if (line != row) Latch(row);
                int local = row * Line + 352;
                int end = Math.Min(Width, (endTact - local + 1) >> 1);
                bool wide = extraFeatures && (regs[6] & 1) != 0;
                int layerLeft = wide ? 0 : left;
                if (!prepared && end > layerLeft)
                {
                    prepared = true;
                    int layerTop = wide ? 32 : top;
                    layerStart = (local + layerLeft * 2) >> 2;
                    // Across a vertical border use the conservative full
                    // budget. The trigger-to-trigger interval spans two rows.
                    layers.ReserveVideo(conf & 3, active && row + 1 < 352 - top && (conf & 32) == 0
                        ? (Width >> 1) - left : 0);
                    layerWords = layers.Prepare(row + 1, row + 1 - layerTop,
                        (Width >> 1) - layerLeft, 352 - 2 * layerTop);
                }
                if (row < 32) continue;
                int x = Math.Max(0, (startTact - local + 1) >> 1);
                if (x >= end) continue;
                uint* dest = pixels + (row - 32) * Width;
                int border = regs[15];
                bool text = (conf & 3) == 3;
                int right = active ? Math.Min(end, Width - left) : 0;
                if (text) border = bank | (border & 15);
                uint edge = palette[border];
                // Layer preparation and latching above are still required for
                // DMA arbitration. With both pixel sources off, only the border
                // can be visible, even inside the active display area.
                if ((conf & 32) != 0 && overlay == null)
                {
                    for (; x < end; ++x) dest[x] = edge;
                    continue;
                }
                if (x < left)
                {
                    Border(dest, x, Math.Min(end, left), edge, wide, text);
                    x = left;
                }
                if (x < right)
                {
                    int mode = conf & 3;
                    bool graphics = (conf & 32) == 0;
                    // In GFXOVR, transparent graphics exposes the TSU, then the
                    // border. Test the dot before selecting its palette bank.
                    bool front = extraFeatures && (conf & 8) != 0;
                    if (mode == 1 || mode == 2)
                    {
                        bool packed = mode == 1;
                        var bytes = ram[packed ? ((page & 248) | (gy >> 6)) : ((page & 240) | (gy >> 5))];
                        int offset = packed ? (gy & 63) << 8 : (gy & 31) << 9;
                        // Whole double pixels only. The general loop handles a
                        // partial dot on a register write or a split DMA transfer.
                        if (graphics && !front && overlay == null && (x & 1) == 0)
                        {
                            int sx = gx + ((x - left) >> 1);
                            if (packed)
                            {
                                // Align the source, not the output. Odd GX
                                // starts at the low nibble of the first byte.
                                if ((sx & 1) != 0 && x + 1 < right)
                                {
                                    uint p = palette[bank | (bytes[offset | ((sx & 511) >> 1)] & 15)];
                                    dest[x] = dest[x+1] = p;
                                    x += 2;
                                    sx++;
                                }
                                while (x + 3 < right)
                                {
                                    int pair = bytes[offset | ((sx & 511) >> 1)];
                                    dest[x] = dest[x+1] = palette[bank | (pair >> 4)];
                                    dest[x+2] = dest[x+3] = palette[bank | (pair & 15)];
                                    x += 4;
                                    sx += 2;
                                }
                            }
                            else
                            {
                                while (x + 1 < right)
                                {
                                    uint pixel = palette[bytes[offset | (sx++ & 511)]];
                                    dest[x++] = pixel;
                                    dest[x++] = pixel;
                                }
                            }
                        }
                        while (x < right)
                        {
                            int dot = (x - left) >> 1;
                            int color = overlay == null ? 0 : overlay[(x - layerLeft) >> 1];
                            if (graphics && (front || color == 0))
                            {
                                int sx = (dot + gx) & 511;
                                int sample = bytes[offset | (packed ? sx >> 1 : sx)];
                                if (packed) sample = (sx & 1) == 0 ? sample >> 4 : sample & 15;
                                if (!front || sample != 0) color = packed ? bank | sample : sample;
                                else if (color == 0) color = border;
                            }
                            else if (color == 0) color = border;
                            uint pixel = palette[color];
                            dest[x++] = pixel;
                            if ((x & 1) != 0 && x < right) dest[x++] = pixel;
                        }
                    }
                    else
                    {
                        var bytes = ram[page];
                        var font = ram[page ^ 1];
                        int span = text ? 8 : 16;
                        while (x < right)
                        {
                            int bits, attr, ink, bg;
                            if (text)
                            {
                                int cell = ((gy >> 3) << 8) | ((x - left) >> 3);
                                bits = font[(bytes[cell] << 3) | (gy & 7)];
                                attr = bytes[cell | 128];
                                ink = attr & 15;
                                bg = attr >> 4;
                            }
                            else
                            {
                                int col = ((x - left) >> 4) & 31;
                                bits = bytes[((gy & 192) << 5) | ((gy & 7) << 8) | ((gy & 56) << 2) | col];
                                attr = bytes[6144 | ((gy & 248) << 2) | col];
                                if ((attr & 128) != 0 && (frame & 16) != 0) bits ^= 255;
                                ink = ((attr >> 3) & 8) | (attr & 7);
                                bg = (attr >> 3) & 15;
                            }
                            uint fg = graphics ? palette[bank | ink] : edge;
                            uint paper = graphics ? palette[bank | bg] : edge;
                            int limit = Math.Min(right, x + span - ((x - left) & (span - 1)));
                            if (!text && !front && overlay == null && limit - x == 16)
                            {
                                // Full ZX character row, two output pixels per
                                // dot. Split writes still use the per-dot path.
                                dest[x]    = dest[x+1]  = (bits & 128) == 0 ? paper : fg;
                                dest[x+2]  = dest[x+3]  = (bits &  64) == 0 ? paper : fg;
                                dest[x+4]  = dest[x+5]  = (bits &  32) == 0 ? paper : fg;
                                dest[x+6]  = dest[x+7]  = (bits &  16) == 0 ? paper : fg;
                                dest[x+8]  = dest[x+9]  = (bits &   8) == 0 ? paper : fg;
                                dest[x+10] = dest[x+11] = (bits &   4) == 0 ? paper : fg;
                                dest[x+12] = dest[x+13] = (bits &   2) == 0 ? paper : fg;
                                dest[x+14] = dest[x+15] = (bits &   1) == 0 ? paper : fg;
                                x += 16;
                                continue;
                            }
                            if (text && !front && overlay == null && limit - x == 8)
                            {
                                // A complete, unobscured glyph row.
                                dest[x++] = (bits & 128) == 0 ? paper : fg;
                                dest[x++] = (bits &  64) == 0 ? paper : fg;
                                dest[x++] = (bits &  32) == 0 ? paper : fg;
                                dest[x++] = (bits &  16) == 0 ? paper : fg;
                                dest[x++] = (bits &   8) == 0 ? paper : fg;
                                dest[x++] = (bits &   4) == 0 ? paper : fg;
                                dest[x++] = (bits &   2) == 0 ? paper : fg;
                                dest[x++] = (bits &   1) == 0 ? paper : fg;
                                continue;
                            }
                            for (; x < limit; ++x)
                            {
                                int position = x - left;
                                int color = overlay == null ? 0 : overlay[(x - layerLeft) >> 1];
                                int bit = (position & (span - 1)) >> (text ? 0 : 1);
                                bool dot = (bits & (128 >> bit)) != 0;
                                if (front && graphics && dot) dest[x] = fg;
                                else if (color != 0) dest[x] = palette[text ? bank | (color & 15) : color];
                                else if (front) dest[x] = edge;
                                else dest[x] = dot ? fg : paper;
                            }
                        }
                    }
                }
                if (x < end) Border(dest, x, end, edge, wide, text);
            }
        }

        public void LoadScreenData(Stream stream)
        {
            var data = new byte[6912];
            int pos = 0;
            while (pos < data.Length)
            {
                int n = stream.Read(data, pos, data.Length - pos);
                if (n == 0) throw new EndOfStreamException();
                pos += n;
            }
            Buffer.BlockCopy(data, 0, ram[regs[1]], 0, data.Length);
        }

        public void SaveScreenData(Stream stream) { stream.Write(ram[regs[1]], 0, 6912); }
        public IUlaRenderer Clone()
        {
            var copy = (TsRenderer)MemberwiseClone();
            copy.regs = (byte[])regs.Clone();
            copy.palette = (uint[])palette.Clone();
            copy.sprites = (byte[])sprites.Clone();
            copy.layers = new TsLayers(ram, copy.regs, copy.sprites);
            copy.Reset();
            copy.VideoData = new FrameVideo(Width, Height, 2F, new Rectangle(40, 24, 640, 240)) { CadenceHz = 50 };
            return copy;
        }
    }
}
