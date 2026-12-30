using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        private const int Flat = 256, NoBack = 4096, NoTicks = 8192, NoPointer = 16384, NoSeconds = 32768;

        // FT81x programming guide §5. Keep the entire argument packet in
        // RAM_CMD until the string terminator and its padding are available.
        private int Widget(int cmd, int n, int a, int b, int c)
        {
            int words = cmd == 0x2d ? 4 : 5;
            if (n < words) return 0;
            int x = (short)a, y = a >> 16, w = (short)b, h = b >> 16;
            int low = c & 65535, high = (int)((uint)c >> 16);
            int d = Word(4), value = d & 65535, range = (int)((uint)d >> 16);
            switch (cmd)
            {
                case 0x0d: case 0x0e: case 0x12:
                    int length = 0, room = 4*n-16;
                    while (length < room && fifo[(rd+16+length) & 4095] != 0) ++length;
                    if (length == room) { if (n == 1023) fault = true; return 0; }
                    var text = new char[length];
                    for (int i = 0; i < length; ++i) text[i] = (char)fifo[(rd+16+i) & 4095];
                    if (cmd == 0x12) Toggle(x,y,w,h & 31,low,high,new string(text));
                    else Buttons(x,y,w,h,low & 31,high,new string(text),cmd == 0x0e);
                    return words + length/4;
                case 0x10: case 0x11:
                    DrawTrack(x,y,w,h,(low & Flat) != 0,high,cmd == 0x10 ? value : range,cmd,value);
                    break;
                case 0x13: Gauge(x*4,y*4,w,h,low,high,value,range); break;
                case 0x14: ClockFace(x*4,y*4,w,h,low,high,value,range); break;
                case 0x2d: Dial(x*4,y*4,w,h,low); break;
            }
            return words;
        }

        // All widget positions below are in quarter pixels, sizes in
        // sixteenths. SAVE_CONTEXT protects the caller's TAG and COLOR_A.
        private void WidgetStart()
        {
            Emit(0x22000000);
            Emit(0x27000002);
        }

        private void WidgetVertex(int x, int y)
        {
            Emit(0x40000000 | ((x & 32767) << 15) | (y & 32767));
        }

        private void Disc(int x, int y, int size, bool raised, bool flat)
        {
            Emit(0x0d000000 | (size & 8191));
            Emit(0x1f000002);
            if (!flat)
            {
                int light = raised ? -2 : 2, shadow = raised ? 4 : -3;
                Emit(0x04ffffff);
                WidgetVertex(x+light,y+light);
                Emit(0x04000000);
                WidgetVertex(x+shadow,y+shadow);
            }
            Emit(0x04000000 | widgetColors[raised ? WidgetForeground : WidgetBackground]);
            WidgetVertex(x,y);
        }

        private void Buttons(int x, int y, int w, int h, int font, int opt, string text, bool keys)
        {
            int count = keys ? text.Length : 1;
            if (count == 0) return;
            bool raised = (opt & Flat) == 0;
            int pitch = (w*4+12)/count, start = 4*x;
            int top = y*4 + (keys && !raised ? -4 : 0);
            if (keys && (opt & 512) != 0)
            {
                int ptr = fonts[font];
                int width = ptr < 0 ? 8 : FontDimension(ptr+136);
                pitch = 4*(width & 2047)+6;
                start += (4*w+12-count*pitch)/2;
            }
            WidgetStart();
            if (keys) Emit(0x14000000);
            if (raised)
            {
                // A 1 x 25 luminance ramp uses the selected scratch bitmap.
                // Bitmap layouts, unlike drawing state, survive RESTORE.
                Emit(0x05000000 | scratchHandle);
                Emit(0x06000000);
                Emit(0x0120004c);
                Emit(0x28000000);
                Emit(0x07180219);
                Emit(0x29000000 | ((w >> 7) & 12) | ((h >> 9) & 3));
                Emit(0x08080000 | ((w & 511) << 9) | (h & 511));
                Emit(0x20000001); // start with zero destination alpha
                Emit(0x0b000000);
                Emit(0x1f000001);
                WidgetVertex(4*x,4*y);
                Emit(0x2000000f);
                Emit(0x0b000014);
            }
            Emit(0x0e000030);
            Emit(0x1f000009);
            for (int pass = raised ? 0 : 2; pass < 3 && !fault; ++pass)
            {
                int offset = pass == 0 ? -2 : pass == 1 ? 4 : 0;
                if (keys && pass == 2) Emit(0x14000001);
                Emit(0x04000000 | (pass == 0 ? 0xffffff : pass == 1 ? 0 : widgetColors[WidgetForeground]));
                for (int i = 0; i < count && !fault; ++i)
                {
                    bool down = keys && text[i] == (opt & 255);
                    if (down && pass != 2) continue;
                    if (keys && pass == 2) Emit(0x03000000 | text[i]);
                    if (down)
                    {
                        Emit(0x2000000e);
                        Emit(0x04000000 | widgetColors[WidgetBackground]);
                    }
                    int left = start+i*pitch+offset;
                    WidgetVertex(left+12,top+12+offset);
                    WidgetVertex(left+pitch-24,top+4*h-12+offset);
                    if (down)
                    {
                        Emit(0x04000000 | widgetColors[WidgetForeground]);
                        Emit(0x2000000f);
                    }
                }
            }
            if (keys) Emit(0x14000000);
            if (raised)
            {
                Emit(0x1f000001);
                Emit(0x20000001);
                Emit(0x0b000018);
                WidgetVertex(4*x,4*y);
                Emit(0x2000000e);
                Emit(0x0b00001d);
                Emit(0x04000000 | widgetColors[WidgetHighlight]);
                WidgetVertex(4*x,4*y);
            }
            Emit(0x23000000);
            for (int pass = raised ? 1 : 0; pass >= 0 && !fault; --pass)
            {
                Emit(0x22000000);
                if (keys) Emit(0x14000000);
                if (pass != 0) Emit(0x04000000);
                BeginCaption(font);
                for (int i = 0; i < count && !fault; ++i)
                {
                    if (pass != 0 && keys && text[i] == (opt & 255)) continue;
                    int cx = (start+i*pitch+(pitch-12)/2) >> 2;
                    int cy = (top+2*h) >> 2;
                    string label = keys ? text[i].ToString() : text;
                    CaptionBody(cx-pass,cy-pass,font,0x06000000,label);
                }
                Emit(0x21000000);
                Emit(0x23000000);
            }
        }

        private void Toggle(int x, int y, int width, int font, int opt, int state, string labels)
        {
            int height = FontHeight(font), cy = 4*y+2*height;
            int left = 4*x, right = left+4*width;
            int knob = left+(int)(((long)width*4*state) >> 16);
            bool flat = (opt & Flat) != 0;
            WidgetStart();
            Emit(0x0e000000 | ((8*height) & 4095));
            Emit(0x1f000003);
            if (!flat)
            {
                Emit(0x04ffffff);
                BarLine(false,left+2,right+2,cy+2);
                Emit(0x04000000);
                BarLine(false,left-3,right-3,cy-3);
            }
            Emit(0x04000000 | widgetColors[WidgetBackground]);
            BarLine(false,left,right,cy);
            // Compose the moving legends into destination alpha. Only the
            // inside of the track is tinted, even at intermediate positions.
            Emit(0x20000001);
            Emit(0x0b000000);
            BarLine(false,left,right,cy);
            Emit(0x0b000008);
            int split = labels.IndexOf((char)255);
            string off = split < 0 ? labels : labels.Substring(0,split);
            string on = split < 0 ? "" : labels.Substring(split+1);
            int center = (knob+2) >> 2, gap = height/2+1;
            BeginCaption(font);
            CaptionBody(center+gap,y,font,0,off);
            CaptionBody(center-gap,y,font,0x08000000,on);
            Emit(0x21000000);
            Emit(0x23000000);
            WidgetStart();
            Emit(0x2000000e);
            Emit(0x0b00001d);
            Emit(0x1f000003);
            Emit(0x0e000000 | ((8*height-16) & 4095));
            BarLine(false,left,right,cy);
            Emit(0x2000000f);
            Emit(0x0b000014);
            Disc(knob,cy,8*height-24,true,flat);
            Emit(0x23000000);
        }

        private void Polar(int x, int y, double radius, double angle)
        {
            // Dial markings and hands are centered on integer pixels. The
            // shared software line rasterizer samples at x + 1/2, y + 1/2.
            WidgetVertex(x+2+(int)Math.Round(radius*Math.Sin(angle)),
                         y+2-(int)Math.Round(radius*Math.Cos(angle)));
        }

        private void Spoke(int x, int y, double angle, double from, double to)
        {
            Polar(x,y,from,angle);
            Polar(x,y,to,angle);
        }

        private void Dial(int x, int y, int r, int opt, int value)
        {
            double angle = Math.PI+value*(Math.PI/32768);
            WidgetStart();
            Disc(x,y,16*r,true,(opt & Flat) != 0);
            Emit(0x1f000003);
            if ((opt & Flat) == 0)
            {
                Emit(0x04000000);
                Emit(0x0e000000 | ((3*r/4) & 4095));
                Spoke(x-3,y-3,angle,r*2.15,r*3.25);
            }
            Emit(0x23000000);
            WidgetStart();
            Emit(0x0e000000 | ((3*r/4) & 4095));
            Spoke(x,y,angle,r*2.15,r*3.25);
            Emit(0x23000000);
        }

        private void Face(int x, int y, int r, int opt)
        {
            if ((opt & NoBack) != 0) return;
            WidgetStart();
            Disc(x,y,16*r,false,(opt & Flat) != 0);
            Emit(0x23000000);
        }

        private void ClockFace(int x, int y, int r, int opt, int hour, int minute, int second, int ms)
        {
            Face(x,y,r,opt);
            WidgetStart();
            if ((opt & NoTicks) == 0)
            {
                Emit(0x1f000002);
                Emit(0x0d000000 | ((10*r/16) & 8191));
                for (int i = 0; i < 12; ++i) Polar(x,y,r*3.125,i*(Math.PI/6));
            }
            Emit(0x1f000003);
            double seconds = second+ms/1000.0, minutes = minute+seconds/60;
            if ((opt & NoSeconds) == 0)
            {
                Emit(0x0e000000 | ((3*r/16) & 4095));
                Spoke(x,y,seconds*(Math.PI/30),0,r*3.125);
            }
            if ((opt & NoPointer) == 0)
            {
                Emit(0x0e000000 | ((9*r/16) & 4095));
                Spoke(x,y,minutes*(Math.PI/30),0,r*2.32);
                Emit(0x0e000000 | ((12*r/16) & 4095));
                Spoke(x,y,(hour+minutes/60)*(Math.PI/6),0,r*1.45);
            }
            Emit(0x23000000);
        }

        private void Gauge(int x, int y, int r, int opt, int major, int minor, int value, int range)
        {
            Face(x,y,r,opt);
            WidgetStart();
            Emit(0x1f000003);
            if ((opt & NoTicks) == 0 && major != 0)
            {
                // A guest may supply 65535 x 65535 subdivisions. Stop as
                // soon as RAM_DL fills, even if the command is malformed.
                long divisions = (long)major*minor;
                Emit(0x0e000000 | (Math.Max(8,r/8) & 4095));
                for (long i = 1; i < divisions && !fault; ++i)
                    Spoke(x,y,Math.PI*(0.75-1.5*i/divisions),r*3.125,r*2.94);
                Emit(0x0e000000 | ((3*r/8) & 4095));
                for (int i = 0; i <= major && !fault; ++i)
                    Spoke(x,y,Math.PI*(0.75-1.5*i/major),r*3.125,r*2.8);
            }
            if ((opt & NoPointer) == 0)
            {
                double angle = Math.PI*(range == 0 ? -0.75 : 1.5*value/range-0.75);
                Emit(0x0e000000 | (Math.Max(8,7*r/32) & 4095));
                int wing = 3*r/64, tip = 95*r/32;
                Polar(x,y,wing,angle-Math.PI/2);
                Polar(x,y,Math.Max(0,wing-1),angle+Math.PI/2);
                for (int side = -1; side <= 1; side += 2)
                {
                    Polar(x,y,side < 0 ? wing : Math.Max(0,wing-1),angle+side*Math.PI/2);
                    Polar(x,y,tip,angle);
                }
            }
            Emit(0x23000000);
        }
    }
}
