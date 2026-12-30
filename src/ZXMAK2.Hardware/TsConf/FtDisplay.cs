using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        private struct BitmapInfo
        {
            public int Addr, Format, Stride, Rows, Width, Height, Wrap;

            public bool SameLayout(ref BitmapInfo other)
            {
                return Addr == other.Addr && Format == other.Format && Stride == other.Stride &&
                    Rows == other.Rows && Width == other.Width && Height == other.Height && Wrap == other.Wrap;
            }
        }

        private struct Context
        {
            public int Rgb, Alpha, Clear, ClearAlpha, Mask, Blend, AlphaTest, Face;
            public int X0, Y0, X1, Y1, Tx, Ty, Precision, Point, Line;
            public int Handle, Cell, Palette, A, B, C, D, E, F;
            public int Tag, ClearTag;
            public bool NoTag, TestFragments;
            public int StencilFunc, StencilOp, StencilMask, StencilClear;
        }

        private readonly BitmapInfo[] maps = new BitmapInfo[32];
        private readonly BitmapInfo[] entryMaps = new BitmapInfo[32];
        private bool pendingHandles;
        private readonly int[] calls = new int[4];
        private readonly Context[] saved = new Context[4];
        private Context g;
        private int[] target;
        private byte[] stencil;
        private byte[] tags;
        private int tagX, tagY, tagFrame;

        // REG_TAG is a display-list query, independent of the touch controller.
        // Coordinates latch at the FT frame boundary. Only allocate a plane
        // on the first read. Polling over SPI cannot force repeated repaints.
        private byte ReadTag()
        {
            int width = R(0x34) & 2047, height = R(0x48) & 2047;
            if (sleeping || reg[0x70] == 0 || tagX >= width || tagY >= height) return 0;
            if (tags == null)
            {
                InvalidatePixels();
                tags = new byte[width*height];
                dirty = true;
                Present();
            }
            else if (dirty && tagFrame != Get(reg,4)) Present();
            if (tags.Length != width*height) return 0;
            return tags[(reg[0x58] & 2) != 0 ? tagX*height+tagY : tagY*width+tagX];
        }
        private int stride, budget, primitive, px, py;
        private bool paired;

        private static int Signed(int value, int bits)
        {
            return (value << (32-bits)) >> (32-bits);
        }

        private bool reusable;
        private int oldX, oldLength;
        private readonly byte[] lastList = new byte[8192];

        // Only a single global X translation of an otherwise identical plain
        // bitmap list can reuse the overlapping columns. Any RAM_G write,
        // macro, branch, non-bitmap primitive or scissor forces a full redraw.
        private int ScrollList(out int translation)
        {
            translation = 0;
            bool found = false, drawing = false;
            int precision = 4;
            for (int p = 0; p < active.Length; p += 4)
            {
                int w = Get(active,p);
                if (w == 0) return found && drawing ? p : 0;
                if ((w & -1073741824) != 0)
                {
                    if (!found || (w >= 0 && ((w >> 15) & ((1 << precision)-1)) != 0)) return 0;
                    drawing = true;
                    continue;
                }
                switch (w >> 24)
                {
                    case 0x2b:
                        if (found) return 0;
                        found = true;
                        translation = (Signed(w,17)+8) >> 4;
                        break;
                    case 31: if ((w & 15) != 1) return 0; break;
                    case 39: precision = Math.Min(4,w & 7); break;
                    case 1: case 2: case 4: case 5: case 6: case 7: case 8: case 9:
                    case 11: case 15: case 16: case 21: case 22: case 23: case 24:
                    case 25: case 26: case 32: case 33: case 38: case 40:
                    case 41: case 42: case 44: break;
                    default: return 0;
                }
            }
            return 0;
        }

        private void Paint(int width, int height, int[] pixels)
        {
            if (tags != null)
            {
                // Pixel caches contain color only. Replay the complete list
                // for both buffers so occlusion, stencil and masks agree.
                DrawList(width,height,pixels,0,width,0);
                return;
            }
            int x;
            int length = ScrollList(out x);
            int delta = x-oldX;
            bool same = reusable && length > 0 && length == oldLength && Math.Abs(delta) < width;
            for (int i = 0; same && i < length; i += 4)
                if (Get(lastList,i) != Get(active,i) &&
                    (active[i+3] != 0x2b || lastList[i+3] != 0x2b)) same = false;
            int left = 0, right = width;
            if (same)
            {
                if (delta == 0) return;
                int count = width-Math.Abs(delta);
                for (int y = 0; y < height; ++y)
                {
                    int from = y*width+Math.Max(0,-delta);
                    Array.Copy(pixels,from,pixels,from+delta,count);
                }
                if (delta > 0) right = delta;
                else left = width+delta;
            }
            DrawList(width,height,pixels,left,right,
                     length == 0 && pixels.Length <= 1024*1024 ? PrefixLength() : 0);
            reusable = length != 0 && budget > 0;
            if (reusable)
            {
                Buffer.BlockCopy(active,0,lastList,0,length);
                oldX = x;
                oldLength = length;
            }
        }

        // A single optional background, allocated on first use (at most
        // 4 MiB). A gradient, a linear prefix before MACRO or a finished
        // multi-pass bitmap can be reused. No jumps, stencil writes or
        // stack state may cross the cut. The tail is always executed.
        private sealed class Background
        {
            public int[] Pixels;
            public readonly byte[] Commands = new byte[8192];
            public readonly BitmapInfo[] Maps = new BitmapInfo[32];
            public Context State;
            public int Length, Steps, Budget, Primitive, X, Y;
            public bool Paired;
        }
        private Background background;

        private void InvalidatePixels()
        {
            reusable = false;
            if (background != null) background.Length = 0;
        }

        // FT81x bitmap handle parameters survive DISPLAY and are outside SAVE_CONTEXT.
        // A second swap can arrive before the next TS frame is presented. Walk the
        // outgoing list in that case, without charging for pixels we won't display.
        private void AdvanceHandles()
        {
            if (pendingHandles)
            {
                Array.Copy(entryMaps,maps,maps.Length);
                g = new Context();
                budget = int.MaxValue;
                WalkList(0,0,0,0,0,false);
                pendingHandles = false;
            }
            for (int h = 0; h < maps.Length; ++h)
            {
                if (maps[h].SameLayout(ref entryMaps[h])) continue;
                Array.Copy(maps,entryMaps,maps.Length);
                // Cached pixels and cached prefix state depend on the input layouts.
                InvalidatePixels();
                dirty = true;
                break;
            }
        }

        private static bool SameCommands(byte[] first, byte[] second, int count)
        {
            for (int i=0; i<count; i+=4)
                if (Get(first,i) != Get(second,i)) return false;
            return true;
        }

        private int PrefixLength()
        {
            if (tang && active[3] == 0x3e) return 20; // internal GRADIENT + 4 operands
            int depth = 0;
            bool composite = false;
            for (int i=0; i<active.Length; i+=4)
            {
                switch (active[i+3])
                {
                    case 0x25: return depth == 0 && i >= 64 ? i : 0;
                    // ONE_MINUS_DST_ALPHA,ONE is a useful hint for where
                    // compositing ends. Cache hits still require identical
                    // instructions, input layouts, memory and screen size.
                    case 11:
                        if (!tang && (active[i] & 63) == 41) composite = true;
                        break;
                    case 32:
                        if (composite && depth == 0 && (active[i] & 15) == 15) return i;
                        break;
                    case 34:
                        if (tang || ++depth > 4) return 0;
                        break;
                    case 35:
                        if (depth == 0) return 0;
                        if (--depth == 0 && composite) return i+4;
                        break;
                    case 0: case 10: case 12: case 17: case 19:
                    case 29: case 30: case 36: case 0x3e:
                        return 0;
                }
            }
            return 0;
        }

        private void SaveBackground(int length, int steps)
        {
            if (background == null) background = new Background();
            var b = background;
            if (b.Pixels == null || b.Pixels.Length != target.Length) b.Pixels = new int[target.Length];
            Array.Copy(target,b.Pixels,target.Length);
            Array.Copy(maps,b.Maps,maps.Length);
            Buffer.BlockCopy(active,0,b.Commands,0,length);
            b.State = g;
            b.Primitive = primitive;
            b.Paired = paired;
            b.X = px;
            b.Y = py;
            b.Budget = budget;
            b.Steps = steps;
            b.Length = length;
        }

        // Full software path retained for pixel-by-pixel tests and diagnostics.
        private bool scalarBitmaps;

        private void Render(int width, int height, int[] pixels, int left, int right)
        {
            scalarBitmaps = true;
            try { DrawList(width,height,pixels,left,right,0); }
            finally { scalarBitmaps = false; }
        }

        private void DrawList(int width, int height, int[] pixels, int left, int right, int cut)
        {
            target = pixels;
            stride = width;
            if (tags != null)
            {
                if (tags.Length != pixels.Length) tags = new byte[pixels.Length];
                else Array.Clear(tags,0,tags.Length);
                tagFrame = Get(reg,4);
            }
            if (stencil != null && stencil.Length != pixels.Length) stencil = null;
            if (stencil != null) Array.Clear(stencil,0,stencil.Length);
            int pc = 0, steps = 0;
            var b = background;
            if (cut != 0 && b != null && b.Length == cut && SameCommands(active,b.Commands,cut))
            {
                Array.Copy(b.Pixels,pixels,pixels.Length);
                Array.Copy(b.Maps,maps,maps.Length);
                g = b.State;
                primitive = b.Primitive;
                paired = b.Paired;
                px = b.X;
                py = b.Y;
                budget = b.Budget;
                steps = b.Steps;
                pc = cut;
                cut = 0;
            }
            else
            {
                budget = Math.Max(2000000, pixels.Length*16);
                Array.Copy(entryMaps,maps,maps.Length);
                if (right-left == width) Array.Clear(target,0,target.Length);
                else for (int row = 0; row < height; ++row) Array.Clear(target,row*width+left,right-left);
                g = new Context
                {
                    Rgb = 0xffffff, Alpha = 255, Blend = 20, Mask = -1, Tag = 255,
                    Point = 16, Line = 16, Precision = 4, X0 = left, X1 = right, Y1 = height,
                    A = 256, E = 256, AlphaTest = 7 << 8,
                    StencilFunc = 0x700ff, StencilOp = 9, StencilMask = 255, TestFragments = tags != null
                };
                primitive = 0;
                paired = false;
            }
            WalkList(width,height,pc,steps,cut,true);
        }

        private void WalkList(int width, int height, int pc, int steps, int cut, bool draw)
        {
            int context = 0, depth = 0;
            // Preserve both execution limits when skipping cached instructions.
            for (; pc <= 8188 && steps < 8192 && budget > 0; ++steps)
            {
                if (cut != 0 && pc == cut)
                {
                    SaveBackground(cut,steps);
                    cut = 0;
                }
                int w = Get(active,pc);
                pc += 4;
                if ((w >> 24) == 0x25) w = Get(reg,0xd8 + 4*(w & 1));
                if (!draw && (w & -1073741824) != 0) continue;
                if (w < 0)
                {
                    Vertex(((w >> 21) & 511)*16 + g.Tx, ((w >> 12) & 511)*16 + g.Ty,
                           (w >> 7) & 31, w & 127);
                    continue;
                }
                if ((w & 0x40000000) != 0)
                {
                    Vertex((Signed(w >> 15,15) << (4-g.Precision)) + g.Tx,
                           (Signed(w,15) << (4-g.Precision)) + g.Ty, g.Handle,g.Cell);
                    continue;
                }
                int op = w >> 24;
                int h = g.Handle;
                switch (op)
                {
                    case 0: return;
                    case 1: maps[h].Addr = w & 0x3fffff; break;
                    case 2: g.Clear = w & 0xffffff; break;
                    case 3: g.Tag = w & 255; break;
                    case 4: g.Rgb = w & 0xffffff; break;
                    case 5: g.Handle = w & 31; g.Face = 0; break;
                    case 6: g.Cell = w & 127; break;
                    case 7:
                        maps[h].Format = (w >> 19) & 31;
                        maps[h].Stride = (maps[h].Stride & 3072) | ((w >> 9) & 1023);
                        maps[h].Rows = (maps[h].Rows & 1536) | (w & 511);
                        break;
                    case 8:
                        maps[h].Width = (maps[h].Width & 1536) | ((w >> 9) & 511);
                        maps[h].Height = (maps[h].Height & 1536) | (w & 511);
                        maps[h].Wrap = (w >> 18) & 7;
                        break;
                    case 9: g.AlphaTest = w & 2047; UpdateFragmentTests(); break;
                    case 10: g.StencilFunc = w & 0x7ffff; UpdateFragmentTests(); break;
                    case 11: g.Blend = w & 63; break;
                    case 12: g.StencilOp = w & 63; UpdateFragmentTests(); break;
                    case 13: g.Point = w & 8191; break;
                    case 14: g.Line = w & 4095; break;
                    case 15: g.ClearAlpha = w & 255; break;
                    case 16: g.Alpha = w & 255; break;
                    case 17: g.StencilClear = w & 255; break;
                    case 18: g.ClearTag = w & 255; break;
                    case 20: g.NoTag = (w & 1) == 0; break;
                    case 19: g.StencilMask = w & 255; break;
                    case 21: g.A = Signed(w,17); break;
                    case 22: g.B = Signed(w,17); break;
                    case 23: g.C = Signed(w,24); break;
                    case 24: g.D = Signed(w,17); break;
                    case 25: g.E = Signed(w,17); break;
                    case 26: g.F = Signed(w,24); break;
                    case 27:
                        g.X0 = (w >> 11) & 2047; g.Y0 = w & 2047;
                        break;
                    case 28:
                        g.X1 = Math.Min(width,g.X0 + ((w >> 12) & 4095));
                        g.Y1 = Math.Min(height,g.Y0 + (w & 4095));
                        break;
                    case 29:
                        if (depth == 4) return;
                        calls[depth++] = pc;
                        // FT812 CALL and JUMP name a 32-bit instruction, not a byte.
                        pc = tang ? w & 8188 : (w & 65535) * 4;
                        break;
                    case 30: pc = tang ? w & 8188 : (w & 65535) * 4; break;
                    case 31: primitive = w & 15; paired = false; break;
                    case 32:
                        g.Mask = ((w & 8) == 0 ? 0 : 0xff0000) | ((w & 4) == 0 ? 0 : 0xff00) |
                            ((w & 2) == 0 ? 0 : 255) | ((w & 1) == 0 ? 0 : -16777216);
                        break;
                    case 33: primitive = 0; paired = false; break;
                    case 34: if (context < 4) saved[context++] = g; break;
                    case 35: if (context > 0) g = saved[--context]; break;
                    case 36: if (depth == 0) return; pc = calls[--depth]; break;
                    case 38: if (draw) Clear(w); break;
                    case 39: g.Precision = Math.Min(4,w & 7); break;
                    case 40:
                        maps[h].Stride = (maps[h].Stride & 1023) | ((w & 12) << 8);
                        maps[h].Rows = (maps[h].Rows & 511) | ((w & 3) << 9);
                        break;
                    case 41:
                        maps[h].Width = (maps[h].Width & 511) | ((w & 12) << 7);
                        maps[h].Height = (maps[h].Height & 511) | ((w & 3) << 9);
                        break;
                    case 42: g.Palette = w & 0x3fffff; break;
                    case 43: g.Tx = Signed(w,17); break;
                    case 44: g.Ty = Signed(w,17); break;
                    case 0x3d: g.Face = w & 63; break;
                    case 0x3e:
                        if (!tang) break;
                        if (pc > 8176) return;
                        if (draw) Gradient(Get(active,pc),Get(active,pc+4),Get(active,pc+8),Get(active,pc+12));
                        pc += 16;
                        break;
                }
            }
        }

        private void Clear(int flags)
        {
            int color = g.Clear | (g.ClearAlpha << 24);
            bool clearStencil = (flags & 2) != 0 && (stencil != null || g.StencilClear != 0);
            if (clearStencil && stencil == null) stencil = new byte[target.Length];
            for (int y = g.Y0; y < g.Y1 && budget > 0; ++y)
            {
                int start = y*stride + g.X0, end = y*stride + g.X1;
                budget -= Math.Max(1,end-start);
                if ((flags & 4) != 0)
                {
                    if (g.Mask == -1) for (int i = start; i < end; ++i) target[i] = color;
                    else for (int i = start; i < end; ++i)
                        target[i] = (target[i] & ~g.Mask) | (color & g.Mask);
                }
                if (tags != null && !g.NoTag && (flags & 1) != 0)
                    for (int i = start; i < end; ++i) tags[i] = (byte)g.ClearTag;
                if (clearStencil)
                    for (int i = start; i < end; ++i)
                        stencil[i] = (byte)((stencil[i] & ~g.StencilMask) | (g.StencilClear & g.StencilMask));
            }
        }

        private static bool Test(int func, int x, int y)
        {
            switch (func)
            {
                case 0: return false;
                case 1: return x < y;
                case 2: return x <= y;
                case 3: return x > y;
                case 4: return x >= y;
                case 5: return x == y;
                case 6: return x != y;
                default: return true;
            }
        }

        private bool Stencil(int i)
        {
            if (stencil == null) stencil = new byte[target.Length];
            int old = stencil[i], mask = g.StencilFunc & 255, value = (g.StencilFunc >> 8) & 255;
            bool pass = Test(g.StencilFunc >> 16,value & mask,old & mask);
            int next = old;
            switch ((pass ? g.StencilOp : g.StencilOp >> 3) & 7)
            {
                case 0: next = 0; break;
                case 2: next = value; break;
                case 3: next = Math.Min(255,old+1); break;
                case 4: next = Math.Max(0,old-1); break;
                case 5: next = ~old; break;
            }
            stencil[i] = (byte)((old & ~g.StencilMask) | (next & g.StencilMask));
            return pass;
        }

        private static int Factor(int mode, int alpha, int dst)
        {
            switch (mode)
            {
                case 1: return 255;
                case 2: return alpha;
                case 3: return dst;
                case 4: return 255-alpha;
                case 5: return 255-dst;
                default: return 0;
            }
        }

        private int Mix(int a, int b, int fa, int fb)
        {
            if (tang && primitive == 2) return Math.Min(255,(a & 255)*fa/255 + (b & 255)*fb/255);
            return Math.Min(255, ((a & 255)*fa + (b & 255)*fb + 127)/255);
        }

        // Most lists use the default alpha/stencil state and never read TAG.
        // Decide once per state change. SAVE/RESTORE and cached prefixes carry
        // this flag with the context. Enabling the tag plane invalidates them.
        private void UpdateFragmentTests()
        {
            g.TestFragments = tags != null || g.AlphaTest != 1792 ||
                g.StencilFunc != 0x700ff || g.StencilOp != 9;
        }

        private void Pixel(int i, int rgb, int alpha)
        {
            if (g.TestFragments)
            {
                if (g.AlphaTest != 1792 && !Test(g.AlphaTest >> 8,alpha,g.AlphaTest & 255)) return;
                if ((g.StencilFunc != 0x700ff || g.StencilOp != 9) && !Stencil(i)) return;
                if (tags != null && !g.NoTag) tags[i] = (byte)g.Tag;
            }
            int old = target[i], a = (int)((uint)old >> 24), color;
            if (g.Blend == 8 || g.Blend == 20 && alpha == 255)
                color = (rgb & 0xffffff) | (alpha << 24);
            else
            {
                int src = Factor(g.Blend >> 3,alpha,a), dst = Factor(g.Blend & 7,alpha,a);
                color = Mix(rgb,old,src,dst) | (Mix(rgb >> 8,old >> 8,src,dst) << 8) |
                    (Mix(rgb >> 16,old >> 16,src,dst) << 16) | (Mix(alpha,a,src,dst) << 24);
            }
            target[i] = (old & ~g.Mask) | (color & g.Mask);
        }

        private void Vertex(int u, int v, int handle, int cell)
        {
            int x = (u+8) >> 4, y = (v+8) >> 4;
            switch (primitive)
            {
                case 1: Blit(x,y,handle,cell); return;
                case 2:
                    // Tang references pixel centers at multiples of 16.
                    if (tang) { if (g.Point == 0) return; u += 8; v += 8; }
                    Shape(u,v,u,v,g.Point,false);
                    return;
                case 3: case 4: case 9:
                    if (paired) Shape(px,py,u,v,g.Line,primitive == 9);
                    paired = primitive == 4 || !paired;
                    px = u; py = v;
                    break;
                case 5: case 6: case 7: case 8:
                    if (paired) Edge(px,py,x,y);
                    paired = true;
                    px = x; py = y;
                    break;
            }
        }

        private void Edge(int x0, int y0, int x1, int y1)
        {
            bool vertical = primitive <= 6;
            if (vertical)
            {
                int a = x0; x0 = y0; y0 = a;
                a = x1; x1 = y1; y1 = a;
            }
            int low = vertical ? g.Y0 : g.X0, high = vertical ? g.Y1 : g.X1;
            int min = vertical ? g.X0 : g.Y0, max = vertical ? g.X1 : g.Y1;
            for (int x = Math.Max(low,Math.Min(x0,x1)); x < Math.Min(high,Math.Max(x0,x1)) && budget > 0; ++x)
            {
                int stop = y0 + (int)((long)(y1-y0)*(x-x0)/(x1-x0));
                bool back = primitive == 6 || primitive == 7;
                int from = back ? min : Math.Max(stop,min), to = back ? Math.Min(stop,max) : max;
                budget -= Math.Max(1,to-from);
                for (int y = from; y < to; ++y) Pixel(vertical ? x*stride+y : y*stride+x,g.Rgb,g.Alpha);
            }
        }

        // Coordinates in 1/16 pixels. Measure distance to a segment or box,
        // with a one-pixel coverage ramp for round caps and corners.
        private void Shape(int x0, int y0, int x1, int y1, int radius, bool box)
        {
            int l = Math.Min(x0,x1), t = Math.Min(y0,y1), r = Math.Max(x0,x1), b = Math.Max(y0,y1);
            int from = Math.Max(g.X0,(l-radius-8) >> 4), to = Math.Min(g.X1,(r+radius+23) >> 4);
            int start = Math.Max(g.Y0,(t-radius-8) >> 4), end = Math.Min(g.Y1,(b+radius+23) >> 4);
            if (to <= from) return;
            double vx = x1-x0, vy = y1-y0, length = vx*vx+vy*vy;
            for (int y = start; y < end && budget > 0; ++y)
            {
                budget -= to-from;
                // Solid interiors need neither distance tests nor blending.
                int solidStart = to, solidEnd = to;
                if (tags == null && length == 0 && radius >= 8 && g.Alpha == 255 && g.Mask == -1 &&
                    (g.Blend == 20 || g.Blend == 8) && g.AlphaTest == 1792 &&
                    g.StencilFunc == 0x700ff && g.StencilOp == 9)
                {
                    int dy0 = y*16+8-y0;
                    int d = (radius-8)*(radius-8)-dy0*dy0;
                    if (d >= 0)
                    {
                        int half = (int)Math.Sqrt(d);
                        solidStart = Math.Max(from,(x0-half+7) >> 4);
                        solidEnd = Math.Min(to,((x0+half-8) >> 4)+1);
                    }
                }
                for (int x = from; x < to; ++x)
                {
                    if (x == solidStart && solidEnd > solidStart)
                    {
                        int color = g.Rgb | -16777216, stop = y*stride+solidEnd;
                        for (int i = y*stride+x; i < stop; ++i) target[i] = color;
                        x = solidEnd-1;
                        continue;
                    }
                    int u = x*16+8, v = y*16+8;
                    double dx = u-x0, dy = v-y0;
                    if (box)
                    {
                        dx = Math.Max(0,Math.Max(l-u,u-r));
                        dy = Math.Max(0,Math.Max(t-v,v-b));
                    }
                    else if (length > 0)
                    {
                        double f = Math.Max(0,Math.Min(1,(dx*vx+dy*vy)/length));
                        dx -= vx*f; dy -= vy*f;
                    }
                    double sq = dx*dx+dy*dy;
                    if (sq >= (radius+8)*(radius+8)) continue;
                    int alpha = radius >= 8 && sq <= (radius-8)*(radius-8) ? g.Alpha :
                        (int)(g.Alpha * Math.Min(1,(radius+8-Math.Sqrt(sq))/16));
                    if (tang && primitive == 2)
                    {
                        int coverage = Math.Min(256,(radius+8)*16-(int)Math.Sqrt(sq*256));
                        alpha = (g.Alpha*coverage) >> 8;
                    }
                    Pixel(y*stride+x,g.Rgb,alpha);
                }
            }
        }

        private readonly int[] gradient = new int[256];

        private void Gradient(int start, int a, int end, int b)
        {
            int x0 = (short)start, y0 = start >> 16, dx = (short)end-x0, dy = (end >> 16)-y0;
            double scale = 255.0/Math.Max(1,dx*(double)dx+dy*(double)dy);
            for (int i = 0; i < 256; ++i)
                gradient[i] = Mix(a,b,255-i,i) | (Mix(a >> 8,b >> 8,255-i,i) << 8) |
                    (Mix(a >> 16,b >> 16,255-i,i) << 16);
            bool opaque = g.Blend == 20 && g.Mask == -1 && g.Alpha == 255 &&
                g.StencilFunc == 0x700ff && g.StencilOp == 9 && g.AlphaTest == 1792;
            for (int y = g.Y0; y < g.Y1 && budget > 0; ++y)
            {
                budget -= Math.Max(1,g.X1-g.X0);
                double f = ((g.X0-x0)*(double)dx+(y-y0)*(double)dy)*scale;
                for (int x = g.X0; x < g.X1; ++x, f += dx*scale)
                {
                    int rgb = gradient[f < 0 ? 0 : f >= 255 ? 255 : (int)f];
                    if (opaque) target[y*stride+x] = rgb | -16777216;
                    else Pixel(y*stride+x,rgb,g.Alpha);
                }
            }
        }

        private int ByteAt(int a)
        {
            a &= 0x3fffff;
            return a < ramBytes ? ram[a] : a < 0x300000 ? FontByte(a) : 0;
        }

        // Tang ft_rd_exec.sv (3a0ab774): exact equivalents of all entries
        // in ex3..ex6. Only the alpha nibble saturates to 255 at 0xf.
        private static int Tang3(int v) { return v*36 - (v >= 2 ? 1 : 0); }
        private static int Tang4(int v) { return v*17 - (v >= 2 ? 1 : 0); }
        private static int TangAlpha4(int v) { return v == 15 ? 255 : Tang4(v); }
        private static int Tang5(int v) { return (v*263) >> 5; }
        private static int Tang6(int v) { return (v*259) >> 6; }

        private int Decode(int fmt, int raw)
        {
            switch (fmt)
            {
                case 0:
                    if (tang) return ((raw & 32768) == 0 ? 0 : -16777216) |
                        (Tang5((raw >> 10) & 31) << 16) | (Tang5((raw >> 5) & 31) << 8) | Tang5(raw & 31);
                    return ((raw & 32768) == 0 ? 0 : -16777216) |
                        (((raw >> 10) & 31)*255/31 << 16) | (((raw >> 5) & 31)*255/31 << 8) | ((raw & 31)*255/31);
                case 4:
                    if (tang) return -16777216 | (Tang3((raw >> 5) & 7) << 16) |
                        (Tang3((raw >> 2) & 7) << 8) | ((raw & 3)*85);
                    return -16777216 | (((raw >> 5) & 7)*255/7 << 16) | (((raw >> 2) & 7)*255/7 << 8) | ((raw & 3)*85);
                case 5:
                    return (((raw >> 6) & 3)*85 << 24) | (((raw >> 4) & 3)*85 << 16) |
                        (((raw >> 2) & 3)*85 << 8) | ((raw & 3)*85);
                case 6: case 15:
                    if (tang) return (TangAlpha4((raw >> 12) & 15) << 24) | (Tang4((raw >> 8) & 15) << 16) |
                        (Tang4((raw >> 4) & 15) << 8) | Tang4(raw & 15);
                    return (((raw >> 12) & 15)*17 << 24) | (((raw >> 8) & 15)*17 << 16) |
                        (((raw >> 4) & 15)*17 << 8) | ((raw & 15)*17);
                case 7: case 14:
                    if (tang) return -16777216 | (Tang5((raw >> 11) & 31) << 16) |
                        (Tang6((raw >> 5) & 63) << 8) | Tang5(raw & 31);
                    return -16777216 | (((raw >> 11) & 31)*255/31 << 16) |
                        (((raw >> 5) & 63)*255/63 << 8) | ((raw & 31)*255/31);
                default: return 0;
            }
        }

        private int Texel(ref BitmapInfo map, int source, int x, int y, int width)
        {
            if ((map.Wrap & 2) != 0) x = (x%width+width)%width;
            if ((map.Wrap & 1) != 0) y = (y%map.Rows+map.Rows)%map.Rows;
            if ((uint)x >= (uint)width || (uint)y >= (uint)map.Rows) return 0;
            int p = source + y*map.Stride;
            int alpha;
            switch (map.Format)
            {
                case 1: alpha = (ByteAt(p+(x >> 3)) & (128 >> (x & 7))) == 0 ? 0 : 255; break;
                case 17: alpha = ((ByteAt(p+(x >> 2)) >> (6-2*(x & 3))) & 3)*85; break;
                case 2:
                    alpha = (ByteAt(p+(x >> 1)) >> (4-4*(x & 1))) & 15;
                    alpha = tang ? TangAlpha4(alpha) : alpha*17;
                    break;
                case 3: alpha = ByteAt(p+x); break;
                case 4: case 5: return Decode(map.Format,ByteAt(p+x));
                case 9:
                    int code = ByteAt(source+(y >> 3)*map.Stride+(x >> 3));
                    alpha = (FtCp437.Small[code*8+(y & 7)] & (128 >> (x & 7))) == 0 ? 0 : 255;
                    break;
                case 10:
                    int addr = source+(y >> 4)*map.Stride+(x >> 3)*2;
                    int attr = ByteAt(addr+1);
                    int mask = FtCp437.Tall[ByteAt(addr)*16+(y & 15)];
                    // Even a zero-alpha background has RGB for BLEND_FUNC(ONE,ZERO).
                    return (mask & (128 >> (x & 7))) == 0 ? FtCp437.Colors[attr >> 4] :
                        FtCp437.Colors[attr & 15] | -16777216;
                case 11:
                    alpha = ByteAt(source+x) < y ? 255 : 0;
                    break;
                case 0: case 6: case 7:
                    p += 2*x;
                    return Decode(map.Format,ByteAt(p) | ByteAt(p+1) << 8);
                case 14: case 15:
                    p = g.Palette + 2*ByteAt(p+x);
                    if (tang) p &= ~1;
                    return Decode(map.Format,ByteAt(p) | ByteAt(p+1) << 8);
                case 16:
                    if (tang)
                    {
                        // Tang reads a full BGRA word using address bits 21:2.
                        p = (g.Palette + 4*ByteAt(p+x)) & 0x3ffffc;
                        if (p <= ramBytes-4) return Get(ram,p);
                        return ByteAt(p) | ByteAt(p+1) << 8 | ByteAt(p+2) << 16 | ByteAt(p+3) << 24;
                    }
                    // VDAC2 PALETTED8: one component of an ARGB8888 entry per pass.
                    // PALETTE_SOURCE already includes the component byte offset.
                    return ByteAt(g.Palette + 4*ByteAt(p+x)) * 0x01010101;
                default: return 0;
            }
            return 0xffffff | (alpha << 24);
        }

        private static int Lerp(int x, int y, int f)
        {
            uint a = (uint)x, b = (uint)y, v = (uint)f, u = 256-v;
            const uint mask = 0xff00ff;
            uint rb = (u*(a & mask)+v*(b & mask)) >> 8;
            uint ga = u*((a >> 8) & mask)+v*((b >> 8) & mask);
            return (int)((rb & mask) | (ga & ~mask));
        }

        // Managed fallback only for the existing zx3d_bitmap_v1 operation
        // (VDAC4-3D/bitmap.c). Truncate each filter and blend term separately.
        // Weights sum to 256, so packed channel sums cannot carry.
        private static uint Weighted1555(int color, int weight)
        {
            const uint mask = 0xff00ff;
            uint c = (uint)color, w = (uint)weight;
            return ((((c & mask)*w) >> 8) & mask) | ((((c >> 8) & mask)*w) & ~mask);
        }

        private static uint Mix1555(uint c, uint d, uint a)
        {
            return (c & 255)*a/255 + (d & 255)*(255-a)/255;
        }

        private static int Filter1555(int p, int q, int r, int s, int fx, int fy, int old)
        {
            if ((p|q|r|s) >= 0) return old;
            int w = (fx*fy) >> 8;
            uint c = Weighted1555(p,256-fx-fy+w) + Weighted1555(q,fx-w) +
                     Weighted1555(r,fy-w) + Weighted1555(s,w);
            uint a = c >> 24, d = (uint)old;
            if (a == 255) return (int)c;
            if (a == 0) return old;
            return (int)(Mix1555(c,d,a) | (Mix1555(c >> 8,d >> 8,a) << 8) |
                (Mix1555(c >> 16,d >> 16,a) << 16) | (Mix1555(a,d >> 24,a) << 24));
        }

        private void Blit(int left, int top, int handle, int cell)
        {
            if (g.Face != 0) { Glyph(left,top,g.Face,cell); return; }
            BitmapInfo map = maps[handle];
            if (map.Stride == 0 && handle >= 16) { Glyph(left,top,handle,cell); return; }
            int width = map.Format == 1 ? map.Stride*8 : map.Format == 17 ? map.Stride*4 :
                map.Format == 2 ? map.Stride*2 : map.Format == 0 || map.Format == 6 || map.Format == 7 ?
                map.Stride/2 : map.Stride;
            int baseAddr = map.Addr+cell*map.Stride*map.Rows;
            // CELL steps through the stored layout. Only the local sampling
            // bounds are in pixels for text. BARGRAPH is one threshold per x.
            if (map.Format >= 9 && map.Format <= 11)
            {
                if (tang) return;
                if (map.Format == 11) map.Rows = 2048;
                else
                {
                    width = (map.Format == 9 ? map.Stride : map.Stride/2)*8;
                    map.Rows = (map.Rows == 0 ? 2048 : map.Rows)*(map.Format == 9 ? 8 : 16);
                }
            }
            // FT812's full-panel gradient uses a 512 x 1 ROM ramp.
            // Zero bitmap dimensions here encode the full 2048-pixel span.
            if (!tang && map.Format == 3 && map.Addr == 0x200065)
            {
                if (map.Width == 0) map.Width = 2048;
                if (map.Height == 0) map.Height = 2048;
            }
            if (width <= 0 || map.Rows == 0) return;
            int x0 = Math.Max(left,g.X0), x1 = Math.Min(left+map.Width,g.X1);
            int y0 = Math.Max(top,g.Y0), y1 = Math.Min(top+map.Height,g.Y1);
            if (x1 <= x0) return;
            // Use the short paths only when every pixel fits the execution
            // budget. The general renderer still handles stencil, alpha tests,
            // partial draws, RAM_G wraparound, ROM and transformed images.
            int cost = (x1-x0)*(y1-y0);
            if (tang && cost >= 256 && cost <= budget && TryTangL1(ref map,baseAddr,width,left,top,x0,x1,y0,y1))
            {
                budget -= cost;
                return;
            }
            // Share the row traversal, preserving the chip-specific decoder.
            // On Tang use it only for BORDER and default compositing.
            bool rowCandidate = !tang || (g.Mask == -1 && g.Blend == 20 &&
                ((map.Format == 7 || map.Format == 14) && map.Wrap == 0 ||
                 map.Format == 14 && map.Wrap == 4));
            if (rowCandidate && tags == null && !scalarBitmaps && cost >= 256 && cost <= budget &&
                g.AlphaTest == 1792 && g.StencilFunc == 0x700ff && g.StencilOp == 9)
            {
                int u0 = (x0-left)*g.A+(y0-top)*g.B+g.C;
                int v0 = (x0-left)*g.D+(y0-top)*g.E+g.F;
                if ((g.B == 0 && g.D == 0 && (cost >= 2048 || map.Format == 16) &&
                     BlitRows(ref map,baseAddr,width,x0,x1,y0,y1,u0,v0)) ||
                    ((map.Format == 6 || map.Format == 15) &&
                     Blit4444(ref map,baseAddr,width,x0,x1,y0,y1,u0,v0)))
                {
                    budget -= cost;
                    return;
                }
            }
            bool tang1555 = tang && map.Format == 0 && map.Wrap == 4 && tags == null && g.B == 0 && g.D == 0 &&
                g.Rgb == 0xffffff && g.Alpha == 255 && g.Mask == -1 && g.Blend == 20 &&
                g.AlphaTest == 1792 && g.StencilFunc == 0x700ff && g.StencilOp == 9 &&
                cost > 0 && cost <= budget && baseAddr >= 0 && baseAddr <= ramBytes-map.Stride*map.Rows &&
                stride > 0 && x0 >= 0 && x1 <= stride && y0 >= 0 && y1 <= target.Length/stride;
            if (tang1555 && !scalarBitmaps && SceneState.Blit != null &&
                SceneState.Blit(ram,ramBytes,baseAddr,map.Stride,map.Rows,target,target.Length,
                    stride,x0,x1,y0,y1,(x0-left)*g.A+g.C,(y0-top)*g.E+g.F,g.A,g.E) != 0)
            {
                budget -= cost;
                return;
            }
            for (int y = y0; y < y1 && budget > 0; ++y)
            {
                budget -= x1-x0;
                int u = (x0-left)*g.A+(y-top)*g.B+g.C, v = (x0-left)*g.D+(y-top)*g.E+g.F;
                for (int x = x0; x < x1; ++x, u += g.A, v += g.D)
                {
                    int sx = u >> 8, sy = v >> 8;
                    int c = Texel(ref map,baseAddr,sx,sy,width);
                    if ((map.Wrap & 4) != 0)
                    {
                        int d = Texel(ref map,baseAddr,sx+1,sy,width), e = Texel(ref map,baseAddr,sx,sy+1,width);
                        int f = Texel(ref map,baseAddr,sx+1,sy+1,width);
                        if (tang1555)
                        {
                            int i = y*stride+x;
                            target[i] = Filter1555(c,d,e,f,u & 255,v & 255,target[i]);
                            continue;
                        }
                        c = Lerp(Lerp(c,d,u & 255),Lerp(e,f,u & 255),v & 255);
                    }
                    int rgb = g.Rgb == 0xffffff ? c & 0xffffff :
                        ((((c >> 16) & 255)*(g.Rgb >> 16)/255) << 16) |
                        ((((c >> 8) & 255)*((g.Rgb >> 8) & 255)/255) << 8) |
                        ((c & 255)*(g.Rgb & 255)/255);
                    Pixel(y*stride+x,rgb,(int)((uint)c >> 24)*g.Alpha/255);
                }
            }
        }

    }
}
