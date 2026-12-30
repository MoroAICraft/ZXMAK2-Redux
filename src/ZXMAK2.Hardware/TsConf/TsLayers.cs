using System;

namespace ZXMAK2.Hardware.TsConf
{
    // TSU has its own double-buffered line and four rotating tile-map rows.
    // Work on palette indices: a CRAM write can still change a pixel at scan-out.
    internal sealed class TsLayers
    {
        private readonly byte[][] ram;
        private readonly byte[] regs, file;
        private readonly ushort[] map = new ushort[4 * 128];
        private readonly byte[][] rows = { new byte[512], new byte[512] };
        private int x0, x1, page0, page1, pal;
        private int wordCount, ready = -1;
        private int lineLimit = 448;
        private byte[] target;

        internal TsLayers(byte[][] pages, byte[] registers, byte[] spriteFile)
        {
            ram = pages;
            regs = registers;
            file = spriteFile;
        }

        internal void Reset()
        {
            ready = -1;
            lineLimit = 448;
            Array.Clear(map, 0, map.Length);
        }

        // video_ts_render.v resets the task on each line. Even with the
        // CPU idle the bitmap cannot read more than the remaining words.
        internal void ReserveVideo(int mode, int width)
        {
            int pixelsPerWord = mode == 0 ? 8 : mode == 1 ? 4 : 2;
            lineLimit = 448 - width / pixelsPerWord;
        }

        internal void Latch()
        {
            x0 = Offset(0x40);
            x1 = Offset(0x44);
            page0 = regs[0x17] & 248;
            page1 = regs[0x18] & 248;
            pal = regs[7];
        }

        internal byte[] ForLine(int row)
        {
            bool valid = ready == row;
            ready = -1;
            return valid ? rows[row & 1] : null;
        }

        private int Offset(int index) { return regs[index] | ((regs[index + 1] & 1) << 8); }
        private static int Word(byte[] b, int i) { return b[i] | (b[i + 1] << 8); }

        // Eight descriptors per enabled layer per line, starting sixteen lines
        // before the destination. Low three bits of TY affect display, not fetch.
        private void Prefetch(int line, int layer, int y)
        {
            int column = ((line & 7) << 3) | (layer << 6);
            int index = ((line & 24) << 4) + column;
            int addr = ((((line & ~7) + y) & 504) << 5) + 2 * column;
            var bytes = ram[regs[0x16]];
            for (int i = 0; i < 8; ++i) map[index + i] = (ushort)Word(bytes, addr + i * 2);
            wordCount += 8;
        }

        internal int Prepare(int row, int y, int width, int height)
        {
            int cfg = regs[6];
            wordCount = 0;
            if (y >= -16 && y < height - 8)
            {
                if ((cfg & 32) != 0) Prefetch(y + 16, 0, Offset(0x42));
                if ((cfg & 64) != 0) Prefetch(y + 16, 1, Offset(0x46));
            }
            if (y < 0 || y >= height || (cfg & 224) == 0) return wordCount;

            ready = row;
            target = rows[row & 1];
            Array.Clear(target, 0, target.Length);
            int sprite = 0;
            for (int layer = 0; layer < 3; ++layer)
            {
                if ((cfg & 128) != 0)
                {
                    while (sprite < 85 * 6)
                    {
                        int flags = Word(file, sprite);
                        if ((flags & 0x2000) != 0) Sprite(sprite, flags, y);
                        sprite += 6;
                        // LEAP belongs to the descriptor even when ACT is clear.
                        if ((flags & 0x4000) != 0) break;
                    }
                }
                if (layer == 0 && (cfg & 32) != 0)
                    Tiles(width, x0, y + (regs[0x42] & 7), page0, (pal & 48) << 2, 0, (cfg & 4) != 0);
                if (layer == 1 && (cfg & 64) != 0)
                    Tiles(width, x1, y + (regs[0x46] & 7), page1, pal & 192, 64, (cfg & 8) != 0);
            }
            return wordCount;
        }

        private void Tiles(int width, int x, int y, int page, int bank, int layer, bool showZero)
        {
            int row = ((y & 24) << 4) | layer;
            for (int col = x >> 3, dest = -(x & 7); dest < width; ++col, dest += 8)
            {
                int tile = map[row | (col & 63)];
                if ((tile & 4095) == 0 && !showZero) continue;
                int line = (y & 7) ^ ((tile & 0x8000) == 0 ? 0 : 7);
                Draw(page, tile, line, dest, 8, (tile & 0x4000) != 0, bank | ((tile >> 8) & 48));
            }
        }

        private void Sprite(int pos, int flags, int y)
        {
            int line = (y - flags) & 511;
            int height = ((flags >> 9 & 7) + 1) << 3;
            if (line >= height) return;
            if ((flags & 0x8000) != 0) line = height - 1 - line;
            int x = Word(file, pos + 2);
            int tile = Word(file, pos + 4);
            Draw(regs[0x19] & 248, tile, line, x & 511, ((x >> 9 & 7) + 1) << 3,
                (x & 0x8000) != 0, (tile >> 8) & 240);
        }

        private void Draw(int page, int tile, int line, int x, int width, bool flip, int bank)
        {
            int y = (((tile >> 6) << 3) + line) & 511;
            var bytes = ram[page | (y >> 6)];
            int offset = (y & 63) << 8;
            int source = (tile & 63) << 2;
            int step = flip ? -1 : 1;
            if (flip) x += width - 1;
            if (wordCount >= lineLimit) return;
            width = Math.Min(width, (lineLimit - wordCount) << 2);
            wordCount += width >> 2;
            for (int i = 0; i < width; i += 2)
            {
                int pair = bytes[offset | (source++ & 255)];
                if ((pair & 240) != 0) target[x & 511] = (byte)(bank | (pair >> 4));
                x += step;
                if ((pair & 15) != 0) target[x & 511] = (byte)(bank | (pair & 15));
                x += step;
            }
        }
    }
}
