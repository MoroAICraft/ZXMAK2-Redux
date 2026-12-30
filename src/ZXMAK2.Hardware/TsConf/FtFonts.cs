using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Text;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        // FT_001165 rev 1.2 tables 4-8 and 4-9. Metrics only; the picture
        // of a character is a local substitute, not a copy of the font ROM.
        private const int MetricsAddress = 0x201ee0;
        private static readonly int[] Rows = { 8,8,16,16,13,17,20,22,29,38,16,20,25,28,36,49,63,83,108 };
        private static readonly int[] Pitches = { 1,1,1,1,2,2,2,3,3,4,7,8,9,11,14,18,23,30,39 };
        private static readonly int[] MaxWidths = { 8,8,8,8,11,13,17,18,25,34,13,15,19,21,28,37,49,63,82 };
        private static readonly int[] BasePointers = {
            0x2ff7fc,0x2ffbfc,0x2fe7fc,0x2feffc,0x2fdafc,0x2fcd3c,0x2fbd7c,0x2fa17c,
            0x2f7e3c,0x2f3d1c,0x2f181c,0x2ed61c,0x2e799c,0x2dfbbc,0x2d263c,0x2bac3c,
            0x2945fc,0x251e1c,0x1e1b5c };
        private static readonly byte[] Advances = {
            // 20
             3, 3, 4, 6, 6, 9, 8, 2, 4, 4, 4, 6, 3, 4, 3, 3, 6, 6, 6, 6, 6, 6, 6, 6,
             6, 6, 3, 3, 6, 5, 6, 6,11, 7, 7, 8, 8, 7, 6, 8, 8, 3, 5, 7, 6, 9, 8, 8,
             7, 8, 7, 7, 5, 8, 7, 9, 7, 7, 7, 3, 3, 3, 6, 6, 3, 5, 6, 5, 6, 5, 4, 6,
             6, 2, 2, 5, 2, 8, 6, 6, 6, 6, 4, 5, 4, 5, 6, 8, 6, 5, 5, 3, 3, 3, 7, 0,
            // 21
             4, 4, 5, 8, 8,12,10, 3, 5, 5, 7, 9, 3, 4, 3, 4, 8, 8, 8, 8, 8, 8, 8, 8,
             8, 8, 3, 4, 8, 9, 8, 8,13, 9, 9,10,10, 9, 8,11,10, 4, 7, 9, 8,12,10,11,
             9,11,10, 9, 9,10, 9,13, 9, 9, 9, 4, 4, 4, 7, 8, 5, 8, 7, 7, 8, 8, 4, 8,
             8, 3, 3, 7, 3,11, 8, 8, 8, 8, 5, 7, 4, 7, 7,10, 7, 7, 7, 5, 3, 5, 8, 0,
            // 22
             5, 5, 6, 9, 9,14,11, 3, 6, 6, 6,10, 4, 5, 4, 5, 9, 9, 9, 9, 9, 9, 9, 9,
             9, 9, 4, 4,10,10,10, 9,17,11,11,12,12,11,10,13,12, 4, 8,11, 9,13,12,13,
            11,13,12,11,10,12,11,15,11,11,10, 5, 5, 5, 8, 9, 6, 9, 9, 8, 9, 9, 5, 9,
             9, 3, 4, 8, 3,14, 9, 9, 9, 9, 5, 8, 5, 9, 8,12, 8, 8, 8, 6, 4, 6,10, 0,
            // 23
             5, 6, 5,10,10,16,13, 3, 6, 6, 7,10, 5, 6, 5, 5,10,10,10,10,10,10,10,10,
            10,10, 5, 5,10,11,10,10,18,13,13,14,14,13,12,15,14, 6,10,13,11,16,14,15,
            13,15,14,13,12,14,13,18,13,13,12, 5, 5, 5, 9,11, 4,11,11,10,11,10, 6,11,
            10, 4, 4, 9, 4,16,10,11,11,11, 6, 9, 6,10,10,14,10,10, 9, 6, 5, 6,10, 0,
            // 24
             6, 6, 8,14,13,22,17, 6, 8, 8,10,14, 6, 8, 6, 7,13,13,13,13,13,13,13,13,
            13,13, 6, 6,15,15,15,12,25,17,17,18,18,16,14,19,18, 8,13,18,14,21,18,18,
            16,18,17,16,16,18,17,22,17,16,15, 7, 7, 7,12,14, 7,13,14,12,14,13, 8,14,
            13, 6, 6,12, 6,20,14,13,14,14, 9,12, 8,14,13,18,12,13,12, 8, 6, 8,14, 0,
            // 25
             9, 9,12,19,18,29,22, 6,11,11,13,19, 9,11, 9, 9,18,18,18,18,18,18,18,18,
            18,18, 9, 9,19,19,19,18,34,22,22,24,24,22,20,25,24, 9,16,22,18,27,24,25,
            22,26,24,22,20,24,22,31,22,22,20, 9, 9, 9,16,18,11,18,18,16,18,18, 9,18,
            18, 7, 7,16, 7,27,18,18,18,18,11,16, 9,18,16,23,16,16,16,11, 9,11,19, 0,
            // 26
             3, 3, 5,10, 8,11, 9, 3, 5, 5, 7, 9, 3, 6, 3, 6, 8, 8, 8, 8, 8, 8, 8, 8,
             8, 8, 3, 3, 8, 8, 8, 7,13, 9, 9, 9, 9, 7, 7, 9, 9, 4, 8, 9, 7,11, 9,10,
             9,10, 9, 9,10, 9, 9,12, 9, 9, 9, 4, 6, 4, 6, 8, 4, 8, 8, 8, 8, 8, 6, 8,
             8, 3, 3, 7, 3,11, 8, 8, 8, 8, 5, 7, 6, 8, 7,11, 7, 7, 8, 5, 3, 5,10, 3,
            // 27
             4, 4, 6,11,10,13,11, 4, 6, 6, 8,10, 4, 7, 4, 7,10,10,10,10,10,10,10,10,
            10,10, 4, 4, 9, 9, 9, 9,15,11,10,11,11, 9, 9,11,11, 5, 9,11, 9,14,11,12,
            10,12,11,11,12,11,11,15,11,10,11, 5, 7, 5, 7,10, 5, 9, 9, 9,10, 9, 7,10,
             9, 4, 4, 9, 4,15, 9,10, 9,10, 6, 9, 7, 9, 9,13, 9, 9, 9, 6, 4, 6,11, 4,
            // 28
             5, 6, 7,14,11,16,14, 4, 7, 8,10,12, 4,10, 6, 9,12,12,12,12,12,12,12,12,
            12,12, 6, 6,11,13,11,10,19,13,14,13,14,12,12,14,15, 6,12,14,12,19,15,14,
            14,14,13,12,14,13,14,18,13,14,13, 6, 9, 7, 9,11, 7,11,11,11,12,11, 8,11,
            11, 6, 6,11, 6,18,11,12,11,12, 7,11, 8,12,11,16,11,11,11, 8, 5, 7,14, 5,
            // 29
             6, 6, 8,15,15,17,15, 5, 9, 8,11,14, 5,11, 7,10,14,14,14,14,14,14,14,14,
            14,14, 6, 6,12,14,13,12,21,15,15,15,17,13,13,16,17, 7,13,16,13,21,17,16,
            15,17,15,14,15,17,15,21,15,15,14, 7,10, 7,10,13, 8,13,14,12,14,12,10,14,
            14, 6, 6,13, 6,21,14,13,14,13, 9,12, 9,14,12,18,12,12,12, 8, 6, 9,15, 6,
            // 30
             8, 9,12,19,18,23,19, 7,11,10,14,17, 7,15, 8,13,17,17,17,17,17,17,17,17,
            17,17, 7, 8,16,18,16,15,28,20,19,20,22,16,17,22,23, 9,17,19,17,26,23,22,
            19,22,19,20,19,21,20,27,20,19,18, 9,13, 9,13,16,10,17,17,16,17,16,12,18,
            17, 7, 8,16, 7,27,17,17,17,17,11,17,11,17,16,23,16,16,15,11, 7,10,21, 5,
            // 31
            10,11,15,26,25,31,26,10,15,14,18,24, 9,18,11,17,24,24,24,24,24,24,24,24,
            24,24,10,10,21,23,22,20,37,27,27,26,28,23,22,28,29,12,23,26,22,35,29,28,
            26,29,27,26,26,28,27,36,27,26,25,12,18,12,18,21,13,23,24,22,24,22,15,24,
            24,10,11,22,10,36,24,24,24,24,15,22,14,24,21,32,21,21,22,15,10,15,29,10,
            // 32
            13,15,19,33,31,40,34,11,18,18,24,30,12,24,14,22,30,30,30,30,30,30,30,30,
            30,30,13,14,28,30,29,26,49,34,34,34,36,29,29,37,37,15,30,34,29,46,37,37,
            34,38,33,33,32,37,34,46,34,34,32,15,22,15,23,26,17,30,31,28,31,29,19,31,
            31,13,14,28,13,47,31,31,31,31,19,29,17,31,27,41,27,27,27,18,14,18,36,13,
            // 33
            18,19,25,44,41,52,44,15,24,24,31,41,16,32,19,29,40,40,40,40,40,40,40,40,
            40,40,18,18,36,40,37,34,63,45,45,45,48,39,39,48,50,20,40,45,39,62,50,49,
            45,50,45,43,42,48,45,61,45,45,42,19,29,19,30,34,22,39,40,37,40,37,25,41,
            41,18,18,36,18,63,41,40,40,40,25,38,23,41,36,54,36,36,36,24,18,24,47,18,
            // 34
            23,25,33,57,54,68,57,20,31,31,40,52,20,41,24,38,52,52,52,52,52,52,52,52,
            52,52,23,23,46,52,48,44,82,58,58,58,63,50,50,62,65,26,50,58,51,79,65,63,
            58,64,58,56,56,62,58,79,58,58,55,25,38,25,38,43,29,50,52,48,52,48,31,52,
            52,23,23,47,23,80,52,52,51,52,32,48,29,52,46,70,46,46,46,31,23,31,63,23,
        };

        private static readonly byte[] Metrics = MakeMetrics();
        private static byte[] MakeMetrics()
        {
            var table = new byte[19*148];
            for (int i=0; i<19; ++i)
            {
                int p = i*148;
                if (i<4) for (int j=0; j<128; ++j) table[p+j] = 8;
                else Buffer.BlockCopy(Advances,(i-4)*96,table,p+32,96);
                Put(table,p+128,i<10 ? 1 : 2);
                Put(table,p+132,Pitches[i]);
                Put(table,p+136,MaxWidths[i]);
                Put(table,p+140,Rows[i]);
                Put(table,p+144,BasePointers[i]);
            }
            return table;
        }

        private readonly Dictionary<int,byte[]> glyphs = new Dictionary<int,byte[]>();

        private void ResetFonts()
        {
            for (int i=0; i<32; ++i) fonts[i] = i<16 ? -1 : MetricsAddress+(i-16)*148;
        }

        private static bool IsFontTable(int ptr)
        {
            return ptr >= MetricsAddress && ptr-MetricsAddress < Metrics.Length &&
                   (ptr-MetricsAddress)%148 == 0;
        }

        // A previously bound table can straddle the RAM/ROM boundary after
        // changing FT_CFG. Decode both bytes through the current mapping.
        private int FontDimension(int ptr)
        {
            return (Read(ptr) | Read(ptr+1)<<8) & 2047;
        }

        private int Advance(int handle,int cell)
        {
            int p = fonts[handle];
            if (p < 0) return 8;
            return Read(p+cell);
        }

        private int FontHeight(int handle)
        {
            int p = fonts[handle];
            if (p < 0) return 16;
            return FontDimension(p+140);
        }

        private void BindFont(int handle,int ptr,int first,bool setup)
        {
            bool rom = ptr >= ramBytes && IsFontTable(ptr);
            if ((!rom && !Inside(ptr,148,ramBytes)) || (uint)first>127)
            { fault = true; return; }
            fonts[handle] = ptr;
            if (!setup) return;
            var data = rom ? Metrics : ram;
            int p = rom ? ptr-MetricsAddress : ptr;
            int pitch = Get(data,p+132) & 4095, height = Get(data,p+140) & 2047;
            Emit(0x05000000 | handle);
            BitmapSetup(Get(data,p+144)-pitch*height*first,Get(data,p+128),pitch,Get(data,p+136),height);
        }

        private byte FontByte(int address)
        {
            // Analytic highlight ramp for the raised control background.
            if (!tang && (uint)(address-0x20004c) < 25)
                return (byte)(50-2*(address-0x20004c));
            if (!tang && (uint)(address-0x200065) < 512)
                return (byte)Math.Max(0, Math.Min(255, address-0x200065-128));
            if (address >= 0x2ffffc) return (byte)(MetricsAddress >> ((address & 3)*8));
            if ((uint)(address-MetricsAddress) < (uint)Metrics.Length) return Metrics[address-MetricsAddress];
            if (address < MetricsAddress+Metrics.Length) return 0;
            for (int i=0; i<19; ++i)
            {
                int offset = address-BasePointers[i], pitch = Pitches[i];
                if (offset<0 || offset>=128*pitch*Rows[i]) continue;
                int cell = offset/(pitch*Rows[i]);
                if (i>=4 && cell<32) continue;
                byte[] mask = Mask(i,cell);
                int n = i<10 ? 8 : 2;
                int p = offset%(pitch*Rows[i])*n;
                int value = 0;
                for (int j=0; j<n; ++j)
                    value = n==8 ? value*2+(mask[p+j]>>7) : value*16+(mask[p+j]>>4);
                return (byte)value;
            }
            return 0;
        }

        private byte[] Mask(int i,int cell)
        {
            int key = i*128+cell;
            byte[] alpha;
            if (glyphs.TryGetValue(key,out alpha)) return alpha;
            int w = Pitches[i]*(i<10 ? 8 : 2), h = Rows[i];
            alpha = new byte[w*h];
            glyphs.Add(key,alpha);
            bool extended = i == 1 || i == 3;
            if (!extended && (cell <= 32 || cell == 127)) return alpha;
            string ch = extended ? Encoding.GetEncoding(437).GetString(new byte[]{(byte)(cell+128)}) :
                                   ((char)cell).ToString();
            int advance = Math.Min(w,(int)Metrics[i*148+cell]);
            if (advance == 0) return alpha;
            using (var picture = new Bitmap(w,h))
            using (var gfx = Graphics.FromImage(picture))
            using (var family = i<4 ? FontFamily.GenericMonospace : FontFamily.GenericSansSerif)
            using (var font = new Font(family,h*0.81f,FontStyle.Regular,GraphicsUnit.Pixel))
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            {
                gfx.TextRenderingHint = i<10 ? TextRenderingHint.SingleBitPerPixelGridFit : TextRenderingHint.AntiAliasGridFit;
                float actual = gfx.MeasureString(ch,font,PointF.Empty,format).Width;
                if (actual>0) gfx.ScaleTransform(advance/actual,1);
                gfx.DrawString(ch,font,Brushes.White,0,0,format);
                for (int y=0; y<h; ++y) for (int x=0; x<w; ++x)
                    alpha[y*w+x] = (byte)((picture.GetPixel(x,y).A >> 4)*17);
            }
            return alpha;
        }

        private void Glyph(int x,int y,int handle,int cell)
        {
            if (handle<16 || handle>34) return;
            int i = handle-16, w = Pitches[i]*(i<10 ? 8 : 2), h = Rows[i];
            byte[] alpha = Mask(i,cell);
            budget -= w*h;
            for (int j=Math.Max(0,g.Y0-y); j<h && j+y<g.Y1; ++j)
                for (int k=Math.Max(0,g.X0-x); k<w && k+x<g.X1; ++k)
                    Pixel((y+j)*stride+x+k,g.Rgb,g.Alpha*alpha[j*w+k]/255);
        }
    }
}
