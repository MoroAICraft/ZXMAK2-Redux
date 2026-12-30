using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        // Both the legacy RAM_CMD ring and the CMDB port feed this consumer.
        // Partial packets stay in the ring. On Tang, BL616 submits SWAP
        // immediately and waits at DLSTART (ft_copro.c, begin/body).
        private int rd, wr, dlBytes, radix, memAddr, memLeft;
        private int partialWord, partialBytes;
        private int scratchHandle;
        private bool fault, swapFence, syncFence, payload;
        private long syncAt;
        private bool Waiting { get { return swapFence || syncFence || flagAt != long.MaxValue; } }
        private long flagAt = long.MaxValue;
        private const int WidgetBackground = 0, WidgetForeground = 1, WidgetHighlight = 2;
        private readonly int[] widgetColors = new int[3];
        private readonly int[] fonts = new int[32];
        private readonly int[] matrix = new int[6];

        private void ResetCommands()
        {
            rd = wr = dlBytes = memAddr = memLeft = partialBytes = 0;
            fault = swapFence = syncFence = payload = false;
            flagAt = long.MaxValue;
            ColdStart();
            Pointers();
        }

        // FT81x PM 5.7: graphics state survives CMD_DLSTART and CMD_SWAP.
        // CMD_COLDSTART restores it without discarding the queued commands.
        private void ColdStart()
        {
            radix = 10;
            scratchHandle = 15;
            widgetColors[WidgetBackground] = 0x002040;
            widgetColors[WidgetForeground] = 0x003870;
            widgetColors[WidgetHighlight] = 0xffffff;
            Reset3D();
            ResetStreams();
            ResetFonts();
            Identity();
        }

        private void Pointers()
        {
            Put(reg, 0xf8, fault ? 4095 : rd);
            Put(reg, 0xfc, wr);
            Put(reg, 0x100, tang ? dlBytes & 8191 : dlBytes);
            Put(reg, 0x574, fault ? 4095 : 4092 - ((wr - rd) & 4095));
        }

        private void Enqueue(byte b)
        {
            if (fault || (reg[0x20] & 1) != 0) return;
            if (tang)
            {
                // ft_core.sv cmdb_fill: commit only complete little-endian
                // words. A new CS must not inherit the previous tail.
                partialWord = partialBytes == 0 ? b : partialWord | (b << (8*partialBytes));
                if (++partialBytes != 4) return;
                partialBytes = 0;
            }
            if (((wr - rd) & 4095) >= 4092) { fault = true; Pointers(); return; }
            if (tang)
            {
                Put(fifo,wr,partialWord);
                wr = (wr+4) & 4095;
                Pump();
                return;
            }
            fifo[wr] = b;
            wr = (wr + 1) & 4095;
            if ((wr & 3) == 0) Pump();
        }

        private void Commit(int value)
        {
            if (tang && (reg[0x20] & 1) != 0) return;
            wr = value;
            if ((wr & 3) != 0) fault = true;
            Pump();
        }

        private int Word(int i) { return Get(fifo, (rd + 4*i) & 4095); }
        private void Emit(int x)
        {
            if (dlBytes >= dl.Length) { fault = true; return; }
            Put(dl, dlBytes, x);
            dlBytes += 4;
        }

        private void ScheduleSync()
        {
            if (!sleeping && frameUnits != 0)
            {
                phase += (at - rasterBase) * mhz;
                rasterBase = at;
            }
            Schedule();
        }

        private void CommandFlag()
        {
            // FT81x PM 5.11 masks the source. Tang latches it independently.
            if (tang || (reg[0xb0] & 64) != 0) Irq(64);
        }

        private void Pump(bool completed = false)
        {
            if (swapFence && reg[0x54] == 0)
            {
                swapFence = false;
                if (tang) dlBytes = 0;
                completed = true;
            }
            if (fault || Waiting || (reg[0x20] & 1) != 0) { Pointers(); return; }
            bool busy = completed || wr != rd || payload || loading != null;
            while (!fault && !Waiting)
            {
                int available = ((wr-rd) & 4095) >> 2;
                if (videoOp != 0)
                {
                    if (videoAt != long.MaxValue || !ConsumeVideo()) break;
                    continue;
                }
                if (loading != null)
                {
                    if (!ConsumeStream(available)) break;
                    continue;
                }
                if (available == 0) break;
                if (payload)
                {
                    int count = Math.Min(4, memLeft);
                    if (tang && !Inside(memAddr,count,ramBytes)) { fault = true; break; }
                    if (memAddr >= 0x3020d8)
                        Buffer.BlockCopy(fifo, rd, reg, memAddr - 0x302000, count);
                    else
                        Buffer.BlockCopy(fifo, rd, ram, memAddr, count);
                    memAddr += count;
                    memLeft -= count;
                    payload = memLeft > 0;
                    InvalidatePixels();
                    dirty = true;
                    rd = (rd + 4) & 4095;
                    continue;
                }
                int op = Word(0);
                if ((op & ~255) != -256)
                {
                    Emit(op);
                    rd = (rd + 4) & 4095;
                    continue;
                }
                int used = Command(op & 255, available);
                if (used == 0 && videoOp == 0) break;
                rd = (rd + used * 4) & 4095;
            }
            if (!fault && !Waiting && !payload && loading == null && videoOp == 0 && wr == rd && (busy || !tang))
                Irq(32);
            Pointers();
        }

        private static bool Inside(int start, int count, int capacity)
        {
            return start >= 0 && count >= 0 && start <= capacity - count;
        }

        // FT81x PM 5.36. Emit ordinary DL primitives, preserving the caller's
        // graphics context. Use quarter pixels including the subpixel bevel.
        private void BarLine(bool vertical, int start, int end, int cross)
        {
            int fixedPart = (cross & 32767) << (vertical ? 15 : 0);
            int shift = vertical ? 0 : 15;
            Emit(0x40000000 | fixedPart | ((start & 32767) << shift));
            Emit(0x40000000 | fixedPart | ((end & 32767) << shift));
        }

        private void DrawTrack(int x, int y, int w, int h, bool flat, int value, int range, int kind, int size)
        {
            bool vertical = h >= w;
            int thickness = vertical ? w : h;
            int start = 4 * (vertical ? y : x);
            int length = 4 * (vertical ? h : w);
            int cross = 4 * (vertical ? x : y) + 2 * thickness;
            // Keep the BL616 result for a zero denominator and for overrun.
            int filled = range == 0 ? -1 : unchecked((int)((long)length * value / range));
            Emit(0x22000000); // SAVE_CONTEXT
            Emit(0x27000002);
            Emit(0x0e000000 | ((8 * thickness) & 4095));
            Emit(0x1f000003); // LINES
            if (!flat)
            {
                Emit(0x04ffffff);
                BarLine(vertical, start + 2, start + length + 2, cross + 2);
                Emit(0x04000000);
                BarLine(vertical, start - 3, start + length - 3, cross - 3);
            }
            Emit(0x04000000 | widgetColors[WidgetBackground]);
            BarLine(vertical, start, start + length, cross);
            Emit(0x23000000);
            // The fill uses the incoming COLOR_RGB. FGCOLOR belongs to other
            // widgets and must not overwrite that color or the current alpha.
            Emit(0x22000000);
            Emit(0x27000002);
            int pos = unchecked(start + filled);
            if (kind == 0x11) // scrollbar thumb
            {
                int span = range == 0 ? -1 : (int)((long)length * size / range);
                Emit(0x0e000000 | ((11 * thickness / 2) & 4095));
                Emit(0x1f000003);
                if (!flat)
                {
                    Emit(0x04ffffff);
                    BarLine(vertical,pos-2,pos+span-2,cross-2);
                    Emit(0x04000000);
                    BarLine(vertical,pos+4,pos+span+4,cross+4);
                }
                Emit(0x04000000 | widgetColors[WidgetForeground]);
                BarLine(vertical,pos,unchecked(pos + span),cross);
            }
            else
            {
                Emit(0x0e000000 | ((7 * thickness) & 4095));
                BarLine(vertical,start,pos,cross);
                if (kind == 0x10) // slider knob
                {
                    Disc(vertical ? cross : pos,vertical ? pos : cross,16*thickness,true,flat);
                }
            }
            Emit(0x23000000);
        }

        // FT812 snapshot quantization. Four channel phases measured with
        // solid 0..16 ramps on BT8XXEMU 4.8.2, independent of LCD DITHER.
        // Each entry is the amount added before discarding four low bits.
        private static readonly byte[] SnapshotBias =
            { 0,15,3,12, 8,7,11,4, 2,13,1,14, 10,5,9,6 };

        private static int Snapshot16(int p,int phase,bool rgb565)
        {
            int swapX = phase ^ ((phase & 1) << 1);
            int swapY = phase ^ ((phase & 4) << 1);
            int r = (p >> 16) & 255, g = (p >> 8) & 255, b = p & 255;
            if (rgb565)
            {
                return (Math.Min(255,r+(SnapshotBias[swapX^swapY^phase] >> 1)) >> 3) << 11 |
                       (Math.Min(255,g+(SnapshotBias[swapX] >> 2)) >> 2) << 5 |
                       (Math.Min(255,b+(SnapshotBias[phase] >> 1)) >> 3);
            }
            return (Math.Min(255,(int)((uint)p >> 24)+SnapshotBias[swapY]) >> 4) << 12 |
                   (Math.Min(255,r+SnapshotBias[swapX^swapY^phase]) >> 4) << 8 |
                   (Math.Min(255,g+SnapshotBias[swapX]) >> 4) << 4 |
                   (Math.Min(255,b+SnapshotBias[phase]) >> 4);
        }

        private void Snapshot(int format,int address,int xy,int size)
        {
            int w = R(0x34) & 2047, h = R(0x48) & 2047;
            int x = xy & 65535, y = (int)((uint)xy >> 16);
            int cols = size & 65535, rows = (int)((uint)size >> 16);
            int bytes = format == 32 ? 4 : 2;
            // Validate both axes before multiplication. No partial write.
            if ((format != 6 && format != 7 && format != 32) || cols == 0 || rows == 0 ||
                !Inside(x,cols,w) || !Inside(y,rows,h) || !Inside(address,cols*rows*bytes,ramBytes))
            { fault = true; return; }
            // Render the active list even when the caller has gated PCLK.
            // Read all sources before writing to potentially overlapping RAM_G.
            int mode = reg[0x58] & 7, dx, dy;
            bool portrait = (mode & 2) != 0;
            int origin = PanelOrigin(w,h,mode,out dx,out dy);
            var frame = new int[w*h];
            int[] oldTarget = target;
            try { DrawList(portrait ? h : w,portrait ? w : h,frame,0,portrait ? h : w,0); }
            finally { target = oldTarget; }
            for (int row = y; row < y+rows; ++row)
            {
                int src = origin+row*dy+x*dx;
                for (int col = x; col < x+cols; ++col,src+=dx)
                {
                    int pixel = frame[src];
                    if (bytes == 4) Put(ram,address,pixel);
                    else
                    {
                        int value = Snapshot16(pixel,((row & 3)<<2)|(col & 3),format == 7);
                        ram[address] = (byte)value;
                        ram[address+1] = (byte)(value >> 8);
                    }
                    address += bytes;
                }
            }
            InvalidatePixels();
            dirty = true;
        }

        private int Command(int cmd, int n)
        {
            if (tang && (cmd & 0xf0) == 0xa0) return Command3D(cmd,n);
            int a = Word(1), b = Word(2), c = Word(3);
            switch (cmd)
            {
                case 0:
                    // The opcode leaves RAM_CMD before the BL616 waits.
                    if (tang && reg[0x54] != 0) { swapFence = true; return 1; }
                    dlBytes = 0;
                    return 1;
                case 1:
                    RequestSwap(2);
                    swapFence = !tang && reg[0x54] != 0;
                    return 1;
                case 2: // CMD_INTERRUPT, delay in milliseconds on the TS master clock
                    if (n < 2) return 0;
                    long delay = (long)(uint)a*28000;
                    if (delay == 0) CommandFlag();
                    else
                    {
                        flagAt = at >= long.MaxValue-delay ? long.MaxValue-1 : at+delay;
                        if (!tang) return 0; // keep REG_CMD_READ busy until the timer fires
                    }
                    return 2;
                case 0x09: case 0x0a: case 0x34: // BGCOLOR, FGCOLOR, GRADCOLOR
                    if (n < 2) return 0;
                    widgetColors[cmd == 9 ? WidgetBackground : cmd == 10 ? WidgetForeground : WidgetHighlight] = a & 0xffffff;
                    return 2;
                case 0x0d: case 0x0e: case 0x10: case 0x11:
                case 0x12: case 0x13: case 0x14: case 0x2d:
                    if (tang) goto default;
                    return Widget(cmd,n,a,b,c);
                case 0x1f: // CMD_SNAPSHOT
                    if (tang) goto default;
                    if (n < 2) return 0;
                    Snapshot(6,a,0,(R(0x34) & 2047) | ((R(0x48) & 2047) << 16));
                    return 2;
                case 0x37: // CMD_SNAPSHOT2
                    if (tang) goto default;
                    if (n < 5) return 0;
                    Snapshot(a,b,c,Word(4));
                    return 5;
                case 0x21: // CMD_BITMAP_TRANSFORM, twelve coordinates and one result
                    if (tang) goto default;
                    if (n < 14) return 0;
                    Put(fifo,(rd+52) & 4095,BitmapTransform() ? -1 : 0);
                    return 14;
                case 0x0f: // CMD_PROGRESS
                    if (n < 5) return 0;
                    DrawTrack((short)a, a >> 16, (short)b, b >> 16, (c & 256) != 0,
                        (int)((uint)c >> 16), Word(4) & 65535,cmd,0);
                    return 5;
                case 0x0b:
                    if (n < 5) return 0;
                    if (!tang) GradientList(a,b,c,Word(4));
                    else
                    {
                        // Retain the BL616 deferred command.
                        Emit(0x3e000000 | scratchHandle);
                        for (int i = 1; i <= 4; ++i) Emit(Word(i));
                    }
                    return 5;
                case 0x0c:
                    if (n < 4) return 0;
                    int len = 0;
                    while (len < n*4-12 && fifo[(rd+12+len) & 4095] != 0) ++len;
                    if (len == n*4-12) { if (n == 1023) fault = true; return 0; }
                    var chars = new char[len];
                    for (int i = 0; i < len; ++i) chars[i] = (char)fifo[(rd+12+i) & 4095];
                    Caption(a, b, new string(chars));
                    return 4 + len / 4;
                case 0x18:
                    if (n < 4) return 0;
                    if (!Inside(a,b,ramBytes)) { fault = true; return 0; }
                    uint crc = 0xffffffff;
                    for (int i = 0; i < b; ++i)
                    {
                        crc ^= ram[a+i];
                        for (int j = 0; j < 8; ++j) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
                    }
                    Put(fifo, (rd+12) & 4095, (int)~crc);
                    return 4;
                case 0x19:
                    if (n < 3) return 0;
                    int result = 0;
                    for (int i = 0; i < 4; ++i) result |= Read((a+i) & 0x3fffff) << (8*i);
                    Put(fifo, (rd+8) & 4095, result);
                    return 3;
                case 0x1a:
                    if (n < 3) return 0;
                    // The documented scan-out example writes REG_MACRO_0/1.
                    // Never route an arbitrary address back into the command port.
                    if (!Inside(a,b,ramBytes) && (tang || a < 0x3020d8 || !Inside(a,b,0x3020e0)))
                    { fault = true; return 0; }
                    memAddr = a; memLeft = b; payload = b > 0;
                    return 3;
                case 0x1b: case 0x1c: case 0x1d:
                    int words = cmd == 0x1c ? 3 : 4;
                    if (n < words) return 0;
                    int bytes = words == 3 ? b : c;
                    if (!tang && cmd == 0x1d && b == 0x302008 && bytes == 4 && Inside(a,4,ramBytes))
                    {
                        Put(ram,a,unchecked((int)(CoreTime()/28)));
                        InvalidatePixels();
                        dirty = true;
                        return 4;
                    }
                    if (!Inside(a,bytes,ramBytes) || cmd == 0x1d && !Inside(b,bytes,ramBytes))
                    { fault = true; return 0; }
                    if (cmd == 0x1d) Buffer.BlockCopy(ram,b,ram,a,bytes);
                    else if (cmd == 0x1c) Array.Clear(ram,a,bytes);
                    else for (int i = 0; i < bytes; ++i) ram[a+i] = (byte)b;
                    InvalidatePixels();
                    dirty = true;
                    return words;
                case 0x1e:
                    if (n < 3) return 0;
                    if (!Inside(a,b,ramBytes) || !Inside(dlBytes,b,dl.Length) || (b & 3) != 0)
                    { fault = true; return 0; }
                    Buffer.BlockCopy(ram,a,dl,dlBytes,b);
                    dlBytes += b;
                    return 3;
                case 0x22: case 0x24:
                    int headerWords = cmd == 0x22 ? 2 : 3;
                    if (n < headerWords) return 0;
                    if (cmd == 0x24 && b < 0) { fault = true; return 0; }
                    BeginStream(a,cmd == 0x22 ? -1 : b);
                    return headerWords;
                case 0x23:
                    if (n < 2) return 0;
                    Put(fifo,(rd+4) & 4095,inflatedEnd);
                    return 2;
                case 0x25:
                    if (n < 4) return 0;
                    Put(fifo,(rd+4) & 4095,imageAddress);
                    Put(fifo,(rd+8) & 4095,imageWidth);
                    Put(fifo,(rd+12) & 4095,imageHeight);
                    return 4;
                case 0xb0: // BL616 43/44 CMD_LOADIMAGE_BOX (opcode + four parameters).
                    // Even B0,0,0 is a legal prefix. The guest renderer query
                    // uses the same three words. Do not consume them, invent a
                    // reply or time out before the sender completes or resets.
                    if (!tang) { fault = true; return 0; }
                    if (n < 5) return 0;
                    int room = Word(4) & ~3;
                    if ((c & 65535) == 0 || (c >> 16) == 0 || (a & 3) != 0 ||
                        (b & 16) != 0 || room == 0 || !Inside(a,room,ramBytes))
                    { fault = true; return 0; }
                    BeginStream(a,b & 3,c,room);
                    return 5;
                case 0xb1: // BL616 CMD_IMAGEINFO, four return slots can cross the ring boundary
                    if (!tang) { fault = true; return 0; }
                    if (n < 5) return 0;
                    Put(fifo,(rd+4) & 4095,sourceSize);
                    Put(fifo,(rd+8) & 4095,imageWidth | (imageHeight<<16));
                    Put(fifo,(rd+12) & 4095,imageLayout);
                    Put(fifo,(rd+16) & 4095,imagePalette);
                    return 5;
                case 0x3a: // CMD_PLAYVIDEO
                case 0x40: // CMD_VIDEOSTART
                case 0x41: // CMD_VIDEOFRAME
                    if (tang) goto default;
                    int args = cmd == 0x3a ? 2 : cmd == 0x40 ? 1 : 3;
                    if (n < args) return 0;
                    BeginVideo(cmd,a,b);
                    return args-1; // Keep one word outstanding until completion.
                case 0x39:
                    if (n < 3) return 0;
                    if (!Inside(a,b,ramBytes) || b < 8 || ((a | b) & 3) != 0) { fault = true; return 0; }
                    ResetVideo();
                    mediaBase = a;
                    mediaSize = b;
                    Array.Clear(mediaPointers,0,8);
                    return 3;
                case 0x26: Identity(); return 1;
                case 0x27: case 0x28: case 0x29:
                    int size = cmd == 0x29 ? 2 : 3;
                    if (n < size) return 0;
                    Transform(cmd,a,b);
                    return size;
                case 0x2a:
                    for (int p = 0; p < 6; ++p)
                    {
                        int i = 5-p;
                        int coefficient = matrix[i] >> 8;
                        Emit(((0x15+i) << 24) | (coefficient & (i%3 == 2 ? 0xffffff : 0x1ffff)));
                    }
                    return 1;
                case 0x2e:
                    if (n < 4) return 0;
                    long value = (uint)c;
                    if ((b & 0x1000000) != 0) value = c;
                    bool minus = value < 0;
                    if (minus) value = -value;
                    string digits = "";
                    do
                    {
                        digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[(int)(value % radix)] + digits;
                        value /= radix;
                    } while (value > 0);
                    Caption(a,b,(minus ? "-" : "") + digits.PadLeft((b >> 16) & 63,'0'));
                    return 4;
                case 0x32: ColdStart(); return 1;
                case 0x33:
                    if (n < 7) return 0;
                    for (int i=0; i<6; ++i)
                        Put(fifo,(rd+4+i*4) & 4095,matrix[i]);
                    return 7;
                case 0x36: // CMD_SETROTATE
                    if (n < 2) return 0;
                    SetRotation(a);
                    return 2;
                case 0x3c: // CMD_SETSCRATCH
                    if (n < 2) return 0;
                    scratchHandle = a & 31;
                    return 2;
                case 0x38:
                    if (n < 2) return 0;
                    if (a >= 2 && a <= 36) radix = a;
                    return 2;
                case 0x3f:
                    if (n < 3) return 0;
                    if (b < 16 || b > 34) { fault = true; return 0; }
                    BindFont(a & 31,MetricsAddress+(b-16)*148,0,true);
                    return 3;
                case 0x2b:
                    if (n < 3) return 0;
                    BindFont(a & 31,b,0,false);
                    return 3;
                case 0x3b:
                    if (n < 4) return 0;
                    BindFont(a & 31,b,c,true);
                    return 4;
                case 0x43:
                    if (n < 4) return 0;
                    int format = b & 31, width = (b >> 16) & 2047;
                    int bits = format == 1 ? 1 : format == 17 ? 2 : format == 2 ? 4 :
                        (format == 0 || format == 6 || format == 7 || (tang && format == 10)) ? 16 : 8;
                    int pitch = (width*bits+7)/8;
                    if (!tang && (format == 9 || format == 10))
                        pitch = ((width+7)/8) * (format == 9 ? 1 : 2);
                    BitmapSetup(a,format,pitch,width,c & 2047,sizeFirst:true);
                    return 4;
                case 0x17: return 1;
                case 0x42:
                    // BL616 ft_copro.c explicitly classifies 0xffffff42 as a NOP.
                    if (tang) return 1;
                    syncFence = true;
                    ScheduleSync();
                    return 0;
                default:
                    // Do not guess the length of an unknown command: a guessed
                    // length could turn payload bytes into memory operations.
                    fault = true;
                    return 0;
            }
        }

        private void BitmapSetup(int a, int format, int pitch, int width, int height, bool highFirst = false, bool sizeFirst = false)
        {
            Emit(0x01000000 | (a & 0x3fffff));
            int layout = 0x07000000 | ((format & 31) << 19) | ((pitch & 1023) << 9) | (height & 511);
            int layoutHigh = 0x28000000 | ((pitch >> 8) & 12) | ((height >> 9) & 3);
            int size = 0x08000000 | ((width & 511) << 9) | (height & 511);
            int sizeHigh = 0x29000000 | ((width >> 7) & 12) | ((height >> 9) & 3);
            // The order of the four words is observable in RAM_DL.
            if (highFirst) // Tang LOADIMAGE
            {
                Emit(layoutHigh); Emit(layout); Emit(sizeHigh); Emit(size);
            }
            else if (tang || sizeFirst) // SETBITMAP, both FT812 and Tang
            {
                Emit(sizeHigh); Emit(size); Emit(layoutHigh); Emit(layout);
            }
            else
            {
                Emit(layout); Emit(layoutHigh); Emit(size); Emit(sizeHigh);
            }
        }

        private void Identity()
        {
            Array.Clear(matrix,0,6);
            matrix[0] = matrix[4] = 65536;
        }

        // FT812 and BL616 both map output coordinates back to the source.
        // GETMATRIX exposes signed
        // 16.16 coefficients, SETMATRIX emits the narrower FT registers.
        private static int ClampMatrix(long x)
        {
            return (int)Math.Min(int.MaxValue,Math.Max(int.MinValue,x));
        }

        private void Transform(int cmd,int x,int y)
        {
            if (cmd == 0x27)
            {
                matrix[2] = ClampMatrix((long)matrix[2]-x);
                matrix[5] = ClampMatrix((long)matrix[5]-y);
                return;
            }
            if (cmd == 0x28)
            {
                for (int i=0; i<6; ++i)
                {
                    int divisor = i < 3 ? x : y;
                    long factor = divisor == 0 ? 0 : (1L<<32)/divisor;
                    // The single positive 2^63 product is outside Int64.
                    matrix[i] = divisor == -1 && matrix[i] == int.MinValue
                        ? int.MaxValue : ClampMatrix((factor*matrix[i])>>16);
                }
                return;
            }
            double angle = (x & 0xffc0)*(Math.PI/32768);
            long sine = 2L*(int)(32767*Math.Sin(angle));
            long cosine = 2L*(int)(32767*Math.Cos(angle));
            for (int i=0; i<3; ++i)
            {
                int a = matrix[i], b = matrix[i+3];
                matrix[i] = ClampMatrix(((cosine*a)>>16) + ((sine*b)>>16));
                matrix[i+3] = ClampMatrix(((-sine*a)>>16) + ((cosine*b)>>16));
            }
        }

        // A three-point mapping writes a DL directly. Unlike SETMATRIX this
        // does not modify or quantize the coprocessor's working matrix.
        private bool BitmapTransform()
        {
            decimal x = Word(1), y = Word(2), u = Word(3)-x, v = Word(4)-y;
            decimal s = Word(5)-x, t = Word(6)-y;
            // Each difference can need 33 signed bits. Test collinearity
            // exactly even for large inputs and avoid Int64 product overflow.
            decimal det = u*t-v*s;
            for (int row = 0; row < 2; ++row)
            {
                decimal z = Word(7+row);
                decimal p = Word(9+row)-z, q = Word(11+row)-z;
                decimal da = p*t-q*v, db = u*q-s*p;
                EmitAffine(0x15+row*3,(double)da,(double)det);
                EmitAffine(0x16+row*3,(double)db,(double)det);
            }
            for (int row = 0; row < 2; ++row)
            {
                double z = Word(7+row);
                double p = Word(9+row)-z, q = Word(11+row)-z;
                double num = z*(double)det - p*(double)(t*x-s*y) - q*(double)(u*y-v*x);
                EmitAffine(0x17+row*3,num,(double)det);
            }
            return det != 0;
        }

        private void EmitAffine(int op, double numerator, double determinant)
        {
            int mask = op == 0x17 || op == 0x1a ? 0xffffff : 0x1ffff;
            int value = determinant == 0 ? -1 : (int)((256*numerator/determinant) % (mask+1));
            Emit((op << 24) | (value & mask));
        }

        // A gradient is an affine projection onto an L8 ramp. First write
        // the channel minima and alpha, then add rising/falling differences
        // using DST_ALPHA and ONE_MINUS_DST_ALPHA. Alpha remains available
        // to the next primitive. The scratch handle belongs to this list.
        private void GradientList(int start, int a, int end, int b)
        {
            int x = (short)start, y = start >> 16;
            int dx = (short)end-x, dy = (end >> 16)-y;
            double norm = (double)dx*dx + (double)dy*dy;
            double offset = 128*norm - 256*((double)x*dx + (double)y*dy);
            Emit(0x22000000);
            EmitAffine(0x15,256*dx,norm);
            EmitAffine(0x16,256*dy,norm);
            EmitAffine(0x18,0,norm);
            EmitAffine(0x19,0,norm);
            EmitAffine(0x17,offset,norm);
            EmitAffine(0x1a,0,norm);
            Emit(0x05000000 | scratchHandle);
            Emit(0x01200065); // ROM, 512 luminance values
            Emit(0x28000000);
            Emit(0x071c0001);
            Emit(0x29000000);
            Emit(0x08040000); // repeat vertically
            a &= 0xffffff;
            b &= 0xffffff;
            int bottom = 0;
            for (int i = 0; i < 24; i += 8)
                bottom |= Math.Min(a & (255 << i),b & (255 << i));
            int vertex = unchecked((int)0x80000000) | (scratchHandle << 7);
            Emit(0x04000000 | bottom);
            Emit(0x100000ff);
            Emit(0x0b000008);
            Emit(0x2000000f);
            Emit(0x1f000001);
            Emit(vertex);
            Emit(0x2000000e);
            if (b != bottom)
            {
                Emit(0x04000000 | (b-bottom));
                Emit(0x0b000019);
                Emit(vertex);
            }
            if (a != bottom)
            {
                Emit(0x04000000 | (a-bottom));
                Emit(0x0b000029);
                Emit(vertex);
            }
            Emit(0x23000000);
        }

        private void Caption(int xy, int options, string text)
        {
            int handle = options & 31;
            Emit(0x22000000);
            BeginCaption(handle);
            CaptionBody((short)xy,xy >> 16,handle,options,text);
            Emit(0x21000000);
            Emit(0x23000000);
        }

        private void BeginCaption(int handle)
        {
            Emit(0x1f000001);
            Emit(0x27000000);
            // ROMFONT can map an extended ROM face (32..34) to a low handle.
            int ptr = fonts[handle];
            if (ptr >= ramBytes && IsFontTable(ptr)) Emit(0x3d000000 | (16+(ptr-MetricsAddress)/148));
            else Emit(0x05000000 | handle);
        }

        private void CaptionBody(int x, int y, int handle, int options, string text)
        {
            int width = 0;
            foreach (char ch in text) width += Advance(handle,ch & 127);
            if ((options & 0x02000000) != 0) x -= width/2;
            else if ((options & 0x08000000) != 0) x -= width;
            if ((options & 0x04000000) != 0) y -= FontHeight(handle)/2;
            foreach (char ch in text)
            {
                Emit(0x06000000 | (ch & 127));
                Emit(0x40000000 | ((x & 32767) << 15) | (y & 32767));
                x += Advance(handle,ch & 127);
            }
        }
    }
}
