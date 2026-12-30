using System;
using System.Drawing;
using ZXMAK2.Host.Entities;

namespace ZXMAK2.Hardware.TsConf
{
    // Default Tang display settings: aspect 4:3, 100%, frame blend off.
    // The pinned TS raster never changes size. The host samples the latest
    // complete result on its normal cadence, independently of FT interrupts.
    internal sealed class Vdac4Video
    {
        private readonly FrameVideo evo = new FrameVideo(1280,720,1F,new Rectangle(160,0,960,720)) { CadenceHz = 50 };
        private FrameVideo ft;
        private readonly int[] saved = new int[720*288];
        private readonly int[] dirtyLeft = new int[288];
        private readonly int[] dirtyRight = new int[288];
        private readonly Axis[] horizontal = new Axis[1280];
        private readonly Axis[] vertical = new Axis[768];
        private int sourceWidth, sourceHeight;
        private bool blank;
        internal FrameVideo Output { get; private set; }

        internal Vdac4Video()
        {
            Output = evo;
            blank = true;
        }

        private FrameVideo Wide()
        {
            if (ft == null) ft = new FrameVideo(1366,768,1F,new Rectangle(171,0,1024,768)) { CadenceHz = 50 };
            return ft;
        }

        internal void DrawMovie(int[] pixels, int width, int height, FrameVideo frame, bool wide)
        {
            // Use the same RGB565 conversion and scaler as the FT personality.
            int visible = wide ? 1280 : 960;
            sourceWidth = sourceHeight = 0;
            if (wide && width*5 == frame.Size.Width*2 && height*5 == frame.Size.Height*2)
            {
                ExpandFiveHalves(pixels,width,height,frame.Buffer);
                return;
            }
            Prepare(horizontal,width,visible,1);
            Prepare(vertical,height,720,width);
            if (!wide) Array.Clear(frame.Buffer,0,frame.Buffer.Length);
            Scale(pixels,frame,(1280-visible)/2,visible,width);
        }

        // At exactly 5:2 the sixteenth weights along each axis repeat
        // [0,0,8,0,0]. A 2x2 source tile therefore has nine distinct
        // outputs. Keep the centre at full precision until the final Mix.
        private static int Half(uint a, uint b)
        {
            // ceil((a+b)/2) in each of the four byte lanes.
            return (int)((a | b) - (((a ^ b) >> 1) & 0x7f7f7f7f));
        }

        private static void ExpandFiveHalves(int[] src, int width, int height, int[] dst)
        {
            int pitch = width*5/2;
            for (int y=0; y<height; y+=2)
            {
                int top = y/2*5*pitch, middle = top+2*pitch, bottom = top+3*pitch;
                for (int x=0, i=y*width; x<pitch; x+=5, i+=2)
                {
                    uint a=From565((uint)src[i]), b=From565((uint)src[i+1]);
                    uint c=From565((uint)src[i+width]), d=From565((uint)src[i+width+1]);
                    dst[top+x] = dst[top+x+1] = (int)a;
                    dst[top+x+2] = Half(a,b);
                    dst[top+x+3] = dst[top+x+4] = (int)b;
                    dst[middle+x] = dst[middle+x+1] = Half(a,c);
                    dst[middle+x+2] = (int)Mix(a,b,c,d,8,8);
                    dst[middle+x+3] = dst[middle+x+4] = Half(b,d);
                    dst[bottom+x] = dst[bottom+x+1] = (int)c;
                    dst[bottom+x+2] = Half(c,d);
                    dst[bottom+x+3] = dst[bottom+x+4] = (int)d;
                }
                Array.Copy(dst,top,dst,top+pitch,pitch);
                Array.Copy(dst,bottom,dst,bottom+pitch,pitch);
            }
        }

        internal void Movie(FrameVideo frame)
        {
            Output = frame;
            blank = false;
        }

        internal void Blank(bool ftMode)
        {
            var target = ftMode ? Wide() : evo;
            if (Output != target || !blank) Array.Clear(target.Buffer,0,target.Buffer.Length);
            Output = target;
            blank = true;
        }

        // fb_scanout uses the fractional area past the next source pixel.
        // Weights are in sixteenths. Round only after both axes have been mixed.
        private struct Axis
        {
            internal int First, Second, Weight;
        }

        private static void Prepare(Axis[] table, int n, int d, int stride)
        {
            for (int i=0; i<d; ++i)
            {
                int start = i*n;
                int next = start/d+1;
                int part = Math.Max(0, start+n-next*d);
                table[i].First = (next-1)*stride;
                table[i].Second = (part == 0 || next >= n ? next-1 : next)*stride;
                table[i].Weight = Math.Min(16,(part*16+n/2)/n);
            }
        }

        private static uint Mix(uint a, uint b, uint c, uint d, int wx, int wy)
        {
            const uint rb = 0xff00ff, g = 0xff00;
            uint tr = (uint)(wx*(16-wy)), br = (uint)(wx*wy);
            uint tl = (uint)((16-wx)*(16-wy)), bl = (uint)((16-wx)*wy);
            uint redBlue = (a&rb)*tl + (b&rb)*tr + (c&rb)*bl + (d&rb)*br + 0x800080;
            uint green = (a&g)*tl + (b&g)*tr + (c&g)*bl + (d&g)*br + 0x8000;
            return 0xff000000 | ((redBlue>>8)&rb) | ((green>>8)&g);
        }

        private static uint From565(uint rgb)
        {
            uint high = rgb & 0xf8fcf8;
            return 0xff000000 | high | ((high>>5)&0x070007) | ((high>>6)&0x000300);
        }

        internal void Evo(int[] input)
        {
            // A TS scanline occurs twice in the 720x576 input. Combining
            // identical lines before the filter gives a vertical step of 2/5.
            bool all = blank || Output != evo;
            if (all)
            {
                Prepare(horizontal,720,960,1);
                Prepare(vertical,288,720,720);
            }
            bool any = false;
            for (int line=0; line<288; ++line)
            {
                int start = line*720, end = start+720;
                int x = start;
                if (!all) while (x<end && saved[x]==input[x]) ++x;
                if (x==end)
                {
                    dirtyLeft[line] = 960;
                    dirtyRight[line] = 0;
                    continue;
                }
                if (!all) while (end>x+1 && saved[end-1]==input[end-1]) --end;
                // Map the changed source interval outwards, including all
                // fractional pixels of both edges of the 720 -> 960 filter.
                dirtyLeft[line] = (x-start)*4/3;
                dirtyRight[line] = ((end-start)*4+2)/3;
                Array.Copy(input,x,saved,x,end-x);
                any = true;
            }
            if (any) Scale(input,evo,160,960,0);
            Output = evo;
            blank = false;
        }

        internal void Ft(FrameVideo input, bool repaint)
        {
            bool all = blank || Output != ft || sourceWidth != input.Size.Width || sourceHeight != input.Size.Height;
            if (!all && !repaint) return;
            var target = Wide();
            sourceWidth = input.Size.Width;
            sourceHeight = input.Size.Height;
            if (sourceWidth == 1024 && sourceHeight == 768)
            {
                var src = input.Buffer;
                var dst = target.Buffer;
                for (int y=0; y<768; ++y)
                    for (int i=y*1024, end=i+1024, j=y*1366+171; i<end; ++i)
                        dst[j++] = (int)From565((uint)src[i]);
            }
            else
            {
                if (all)
                {
                    Prepare(horizontal,sourceWidth,1024,1);
                    Prepare(vertical,sourceHeight,768,sourceWidth);
                }
                Scale(input.Buffer,target,171,1024,sourceWidth);
            }
            Output = target;
            blank = false;
        }

        // A source row can contribute to several output rows. Do the RGB565
        // reduction once per source pixel and retain at most two rows. These
        // references are scoped to one frame, including after a mode change.
        private int[] rowA, rowB;
        private static void ConvertRow(int[] src, int at, int[] row, int width)
        {
            for (int i=0; i<width; ++i) row[i] = (int)From565((uint)src[at+i]);
        }

        private static uint Linear(uint a, uint b, int weight)
        {
            const uint rb = 0xff00ff, g = 0xff00;
            uint right = (uint)weight, left = 16-right;
            return 0xff000000 | ((((a&rb)*left+(b&rb)*right+0x80008)>>4)&rb)
                              | ((((a&g)*left+(b&g)*right+0x800)>>4)&g);
        }

        private void Scale(int[] input, FrameVideo target, int left, int width, int rgbWidth)
        {
            int stride = target.Size.Width;
            var dst = target.Buffer;
            if (rgbWidth>0 && (rowA==null || rowA.Length<rgbWidth))
            {
                rowA = new int[rgbWidth];
                rowB = new int[rgbWidth];
            }
            int aRow=-1, bRow=-1;
            for (int y=0; y<target.Size.Height; ++y)
            {
                var v = vertical[y];
                int top = v.First, bottom = v.Second;
                int first=0, end=width;
                if (rgbWidth==0)
                {
                    int t=top/720, b=bottom/720;
                    first = Math.Min(dirtyLeft[t],dirtyLeft[b]);
                    end = Math.Max(dirtyRight[t],dirtyRight[b]);
                    if (first>=end) continue;
                }
                int pos = y*stride+left+first;
                if (y>0 && v.Weight==0 && vertical[y-1].Weight==0 && vertical[y-1].First==top)
                {
                    Array.Copy(dst,pos-stride,dst,pos,end-first);
                    continue;
                }
                int[] above=input, below=input;
                if (rgbWidth!=0)
                {
                    if (bRow==top)
                    {
                        var temp=rowA; rowA=rowB; rowB=temp;
                        aRow=top; bRow=-1;
                    }
                    if (aRow!=top)
                    {
                        ConvertRow(input,top,rowA,rgbWidth);
                        aRow=top;
                    }
                    if (v.Weight!=0 && bRow!=bottom)
                    {
                        ConvertRow(input,bottom,rowB,rgbWidth);
                        bRow=bottom;
                    }
                    above=rowA; below=rowB;
                    top=bottom=0;
                }
                if (v.Weight==0)
                {
                    for (int x=first; x<end; ++x)
                    {
                        var h=horizontal[x];
                        uint a=(uint)above[top+h.First];
                        dst[pos++]=(int)(h.Weight==0 ? a|0xff000000 :
                            Linear(a,(uint)above[top+h.Second],h.Weight));
                    }
                }
                else
                {
                    for (int x=first; x<end; ++x)
                    {
                        var h=horizontal[x];
                        uint a=(uint)above[top+h.First], c=(uint)below[bottom+h.First];
                        dst[pos++]=(int)(h.Weight==0 ? Linear(a,c,v.Weight) :
                            Mix(a,(uint)above[top+h.Second],c,(uint)below[bottom+h.Second],h.Weight,v.Weight));
                    }
                }
            }
        }
    }
}
