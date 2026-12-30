using System;
using System.Runtime.CompilerServices;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        // Work space for one command, never a cache of RAM_G between commands.
        // FT812 HSIZE is 11 bits. A scaled row can serve several output rows.
        private readonly int[] rowOffsets = new int[2048], rowPixels = new int[2048];
        private readonly int[] rowTable = new int[256];

        // For nearest BORDER sampling, only a contiguous interval on each
        // unrotated axis can contain nonzero texels. This also handles flips,
        // negative origins and a zero step, without rounding divisions.
        private static void ClipAxis(ref int start, ref int end, ref int origin, int step, int size)
        {
            int last = origin + (end-start-1)*step;
            while (start < end && (uint)(origin >> 8) >= (uint)size)
            {
                ++start;
                origin += step;
            }
            while (start < end && (uint)(last >> 8) >= (uint)size)
            {
                --end;
                last -= step;
            }
        }

        // Two independent pairs of channels. Each weighted sum is at most
        // 65025. The correction after adding 128 gives exactly (sum+127)/255.
        // Alpha is blended just like the three colour channels in Pixel.
        private static int SourceOver(int color, int old)
        {
            const uint mask = 0xff00ff;
            uint s = (uint)color, d = (uint)old;
            uint a = s >> 24, b = 255-a;
            uint rb = (s & mask)*a + (d & mask)*b + 0x800080;
            uint ag = ((s >> 8) & mask)*a + ((d >> 8) & mask)*b + 0x800080;
            rb += (rb >> 8) & mask;
            ag += (ag >> 8) & mask;
            return (int)(((rb >> 8) & mask) | (ag & 0xff00ff00));
        }

        // VDAC2 PALETTED8 contains one component per pass. Do not combine passes:
        // the destination alpha may have been modified by a previous command.
        private bool ComponentRows(ref BitmapInfo map, int source, int x0, int n,
                                   int y0, int y1, int u, int v)
        {
            if (map.Wrap != 0 || g.A != 256 || g.E != 256 ||
                (uint)g.Palette > (uint)(ramBytes-1021)) return false;
            bool alpha = g.Mask == -16777216 && g.Blend == 8;
            int mask = g.Mask;
            if (!alpha && (g.Blend != 29 || g.Rgb != 0xffffff ||
                (mask != 255 && mask != 65280 && mask != 16711680))) return false;

            int shift = mask == 255 ? 0 : mask == 65280 ? 8 : 16;
            int p = source + (v >> 8)*map.Stride + (u >> 8);
            int palette = g.Palette;
            for (int y=y0; y<y1; ++y,p+=map.Stride)
            {
                int dst = y*stride+x0;
                if (alpha)
                {
                    for (int x=0; x<n; ++x)
                    {
                        int c = ram[palette + 4*ram[p+x]];
                        target[dst+x] = (target[dst+x] & 0xffffff) | (c*g.Alpha/255 << 24);
                    }
                }
                else
                {
                    for (int x=0; x<n; ++x)
                    {
                        int old = target[dst+x], a = (int)((uint)old >> 24);
                        if (a == 0) continue;
                        int c = ram[palette + 4*ram[p+x]];
                        if (a != 255) c = (c*a + ((old >> shift) & 255)*(255-a) + 127)/255;
                        target[dst+x] = (old & ~mask) | (c << shift);
                    }
                }
            }
            return true;
        }

        private static int Expand4444(int raw)
        {
            // Spread the nibbles into separate bytes, then duplicate each.
            int pairs = (raw & 255) | ((raw & 65280) << 8);
            return unchecked(((pairs & 0x000f000f) | ((pairs & 0x00f000f0) << 4))*17);
        }

        // Nearest, BORDER, SRC_ALPHA / ONE_MINUS_SRC_ALPHA. For affine
        // transforms test both coordinates before reading RAM_G. Outside the
        // image transparent black leaves every destination channel unchanged.
        private bool Blit4444(ref BitmapInfo map, int source, int width, int x0, int x1,
                              int y0, int y1, int u0, int v0)
        {
            if (map.Wrap != 0 || g.Blend != 20 || g.Mask != -1 ||
                source < 0 || source > ramBytes-map.Stride*map.Rows) return false;
            bool indexed = map.Format == 15;
            if (indexed)
            {
                if ((uint)g.Palette > (uint)(ramBytes-512)) return false;
                for (int i=0,p=g.Palette; i<256; ++i,p+=2)
                {
                    int c = Expand4444(ram[p] | (ram[p+1] << 8));
                    if (g.Rgb == 0xffffff && g.Alpha == 255)
                    {
                        rowTable[i] = c;
                        continue;
                    }
                    int a = (int)((uint)c >> 24)*g.Alpha/255;
                    int rgb = g.Rgb == 0xffffff ? c & 0xffffff : g.Rgb == 0 ? 0 :
                        ((((c >> 16) & 255)*(g.Rgb >> 16)/255) << 16) |
                        ((((c >> 8) & 255)*((g.Rgb >> 8) & 255)/255) << 8) |
                        ((c & 255)*(g.Rgb & 255)/255);
                    rowTable[i] = (a << 24) | rgb;
                }
            }
            else if (map.Format != 6 || g.Rgb != 0xffffff || g.Alpha != 255) return false;
            int dx = g.A, dy = g.D, pitch = map.Stride, rows = map.Rows;
            for (int y=y0; y<y1; ++y,u0+=g.B,v0+=g.E)
            {
                int u=u0, v=v0, dst=y*stride+x0;
                for (int x=x0; x<x1; ++x,u+=dx,v+=dy,++dst)
                {
                    int sx = u >> 8, sy = v >> 8;
                    if ((uint)sx >= (uint)width || (uint)sy >= (uint)rows) continue;
                    int p = source+sy*pitch;
                    int color;
                    if (indexed) color = rowTable[ram[p+sx]];
                    else
                    {
                        p += 2*sx;
                        color = Expand4444(ram[p] | (ram[p+1] << 8));
                    }
                    if ((color >> 24) == -1) target[dst] = color;
                    else if ((color >> 24) != 0) target[dst] = SourceOver(color,target[dst]);
                }
            }
            return true;
        }


        // Same two-stage rounding as the scalar Lerp. Each pair of byte
        // lanes fits its 16-bit cells since weights sum to 256. Evaluate
        // a*(256-f)+b*f as (a<<8)+(b-a)*f modulo 2^32, including alpha.
        [MethodImpl((MethodImplOptions)256)] // AggressiveInlining, named from .NET 4.5
        private static int BlendRowPair(int x, int y, int f)
        {
            unchecked
            {
                const uint mask = 0xff00ff;
                uint rb = (uint)x & mask, ga = ((uint)x >> 8) & mask;
                rb = (rb << 8) + (uint)f * (((uint)y & mask) - rb);
                ga = (ga << 8) + (uint)f * ((((uint)y >> 8) & mask) - ga);
                return (int)(((rb >> 8) & mask) | (ga & ~mask));
            }
        }

        private readonly int[] secondRow = new int[2048];

        // PALETTED565, magnified with BORDER. Decode the palette once per draw.
        // Keep the original horizontal-then-vertical rounding and transparent
        // samples at the bottom and right edges. No reuse across RAM writes.
        private void PaletteRow(int[] dst, int source, int width, int n, int u)
        {
            for (int j=0; j<n; ++j,u+=g.A)
            {
                int x = u >> 8, i = source+x;
                int a = rowTable[ram[i]];
                int b = x+1 == width ? 0 : rowTable[ram[i+1]];
                dst[j] = BlendRowPair(a,b,u & 255);
            }
        }

        private bool PaletteLinear(ref BitmapInfo map, int source, int width, int x0,
                                   int n, int y0, int y1, int u, int v)
        {
            int palette = g.Palette & ~1; // Tang reads halfwords, ignoring bit 0
            if (g.TestFragments || palette < 0 || palette > ramBytes-512 ||
                g.Rgb != 0xffffff || g.Alpha != 255 || g.A <= 0 || g.A > 256 ||
                g.E <= 0 || g.E > 256 || n > rowPixels.Length) return false;
            for (int i=0,p=palette; i<256; ++i,p+=2)
                rowTable[i] = Decode(14,ram[p] | (ram[p+1] << 8));
            // Interior pixels have alpha 255. Only a border interpolation
            // needs to read and blend with the destination.
            int interior = n;
            while (interior > 0 && ((u+(interior-1)*g.A) >> 8) == width-1) --interior;
            int[] a = rowPixels, b = secondRow;
            int sy = v >> 8;
            PaletteRow(a,source+sy*map.Stride,width,n,u);
            for (int y=y0; y<y1; ++y,v+=g.E)
            {
                if (y == y0 || (v >> 8) != sy)
                {
                    if (y != y0)
                    {
                        int[] old = a; a = b; b = old;
                        ++sy; // 0 < E <= 256, so at most one new source row
                    }
                    if (sy+1 == map.Rows) Array.Clear(b,0,n);
                    else PaletteRow(b,source+(sy+1)*map.Stride,width,n,u);
                }
                int dst = y*stride+x0, f = v & 255;
                int opaque = sy+1 == map.Rows ? 0 : interior;
                int j = 0;
                // Two scanlines can share the same horizontal samples. Keep
                // the exact 8.8 interpolation and blend each border separately.
                int next = f + g.E;
                if (opaque > 0 && y+1 < y1 && next < 256)
                {
                    int dst2 = dst + stride;
                    int[] pixels = target;
                    unchecked
                    {
                        const uint mask = 0xff00ff;
                        for (; j<opaque; ++j)
                        {
                            uint c0 = (uint)a[j], c1 = (uint)b[j];
                            uint rb = c0 & mask, ga = (c0 >> 8) & mask;
                            uint dr = (c1 & mask) - rb, dg = ((c1 >> 8) & mask) - ga;
                            uint r = (rb << 8) + (uint)f * dr;
                            uint g0 = (ga << 8) + (uint)f * dg;
                            pixels[dst+j] = (int)(((r >> 8) & mask) | (g0 & ~mask));
                            r = (rb << 8) + (uint)next * dr;
                            g0 = (ga << 8) + (uint)next * dg;
                            pixels[dst2+j] = (int)(((r >> 8) & mask) | (g0 & ~mask));
                        }
                    }
                    for (; j<n; ++j)
                    {
                        int c = BlendRowPair(a[j],b[j],f);
                        Pixel(dst+j,c & 0xffffff,(int)((uint)c >> 24));
                        c = BlendRowPair(a[j],b[j],next);
                        Pixel(dst2+j,c & 0xffffff,(int)((uint)c >> 24));
                    }
                    ++y;
                    v += g.E;
                    continue;
                }
                for (; j<opaque; ++j) target[dst+j] = BlendRowPair(a[j],b[j],f);
                for (; j<n; ++j)
                {
                    int c = BlendRowPair(a[j],b[j],f);
                    Pixel(dst+j,c & 0xffffff,(int)((uint)c >> 24));
                }
            }
            return true;
        }

        private bool BlitRows(ref BitmapInfo map, int source, int width, int x0, int x1,
                              int y0, int y1, int u, int v)
        {
            // ROM and wrapped addresses still use Texel. Never bypass its
            // address checks on those paths.
            if (source < 0 || source > ramBytes - map.Stride*map.Rows) return false;
            // Transparent black preserves all destination channels with
            // SRC_ALPHA, ONE_MINUS_SRC_ALPHA. Charge the original cost in Blit.
            if (map.Wrap == 0 && g.Blend == 20 &&
                (map.Format == 7 || map.Format == 14 || map.Format == 15))
            {
                ClipAxis(ref x0,ref x1,ref u,g.A,width);
                ClipAxis(ref y0,ref y1,ref v,g.E,map.Rows);
                if (x0 == x1 || y0 == y1) return true;
            }
            int n = x1-x0;
            int uLast = u+(n-1)*g.A, vLast = v+(y1-y0-1)*g.E;
            bool wrapX = (map.Wrap & 2) != 0, wrapY = (map.Wrap & 1) != 0;
            if (!wrapX && (Math.Min(u,uLast) < 0 || Math.Max(u,uLast) >> 8 >= width)) return false;
            if (!wrapY && (Math.Min(v,vLast) < 0 || Math.Max(v,vLast) >> 8 >= map.Rows)) return false;

            if (tang && map.Format == 14 && map.Wrap == 4)
                return PaletteLinear(ref map,source,width,x0,n,y0,y1,u,v);

            if (map.Format == 16) return ComponentRows(ref map,source,x0,n,y0,y1,u,v);

            if (map.Format == 1 || map.Format == 2 || map.Format == 3)
            {
                if (wrapX || wrapY) return false;
                bool add = g.Blend == 17 && g.Mask == -1;
                if (!add && !(g.Mask == -16777216 && (g.Blend == 8 || g.Blend == 9))) return false;
                bool filter = (map.Wrap & 4) != 0;
                // At a BORDER edge bilinear sampling also modulates the RGB of an
                // L bitmap. The alpha-only path is independent of those components.
                if (add && filter && (Math.Max(u,uLast) >> 8 >= width-1 ||
                    Math.Max(v,vLast) >> 8 >= map.Rows-1)) return false;
                AlphaRows(ref map,source,width,x0,n,y0,y1,u,v,add,filter);
                return true;
            }

            if ((map.Wrap & 4) != 0 || g.Rgb != 0xffffff || g.Alpha != 255) return false;
            bool normal = g.Mask == -1 && g.Blend == 20;
            if (!normal && !(g.Mask == 0xffffff && (g.Blend == 24 || g.Blend == 41))) return false;
            bool indexed = map.Format == 14 || map.Format == 15;
            if (indexed)
            {
                int palette = tang ? g.Palette & ~1 : g.Palette;
                if (palette > ramBytes-512) return false;
                for (int j=0,p=palette; j<256; ++j,p+=2)
                {
                    int raw = ram[p] | (ram[p+1] << 8);
                    rowTable[j] = map.Format == 15 ? Expand4444(raw) : Decode(14,raw);
                }
            }
            else if (map.Format != 7 || (map.Stride & 1) != 0) return false;

            for (int j=0; j<n; ++j,u+=g.A)
            {
                int sx = u >> 8;
                if (wrapX && (uint)sx >= (uint)width)
                {
                    sx %= width;
                    if (sx < 0) sx += width;
                }
                rowOffsets[j] = indexed ? sx : 2*sx;
            }
            int prev = -1;
            bool opaque = false, transparent = false;
            for (int y=y0; y<y1; ++y,v+=g.E)
            {
                int sy = v >> 8;
                if (wrapY && (uint)sy >= (uint)map.Rows)
                {
                    sy %= map.Rows;
                    if (sy < 0) sy += map.Rows;
                }
                if (sy != prev)
                {
                    int start = source + sy*map.Stride, all = -1, any = 0;
                    for (int j=0; j<n; ++j)
                    {
                        int p = start+rowOffsets[j];
                        int color = indexed ? rowTable[ram[p]] : Decode(7,ram[p] | ram[p+1]<<8);
                        rowPixels[j] = color;
                        all &= color;
                        any |= color;
                    }
                    opaque = (all >> 24) == -1;
                    transparent = (any >> 24) == 0;
                    prev = sy;
                }
                int dst = y*stride+x0;
                if (normal && transparent) continue;
                if (normal && opaque) Array.Copy(rowPixels,0,target,dst,n);
                else if (normal)
                {
                    for (int j=0; j<n; ++j)
                    {
                        int color = rowPixels[j], a = (int)((uint)color >> 24);
                        if (a == 255) target[dst+j] = color;
                        else if (a != 0) target[dst+j] = SourceOver(color,target[dst+j]);
                    }
                }
                else
                {
                    // RGB only: DST_ALPHA,ZERO or ONE_MINUS_DST_ALPHA,ONE.
                    bool plus = g.Blend == 41;
                    for (int j=0; j<n; ++j)
                    {
                        int old = target[dst+j], a = (int)((uint)old >> 24);
                        int c = ScaleRgb(rowPixels[j],plus ? 255-a : a);
                        target[dst+j] = plus ? SaturatingAdd(old,c) : (old & -16777216) | c;
                    }
                }
            }
            return true;
        }

        // Two independent 16-bit lanes. For 0..65025 this is exactly (x+127)/255.
        private static int ScaleRgb(int rgb, int a)
        {
            uint rb = (uint)(rgb & 0xff00ff)*(uint)a+0x800080;
            int green = (((rgb >> 8) & 255)*a+127)/255;
            return (int)(((rb + ((rb >> 8) & 0xff00ff)) >> 8) & 0xff00ff) | (green << 8);
        }

        private static int SaturatingAdd(int x, int y)
        {
            int rb = (x & 0xff00ff) + (y & 0xff00ff);
            int ga = ((x >> 8) & 0xff00ff) + ((y >> 8) & 0xff00ff);
            int r = rb & 0x1000100, gCarry = ga & 0x1000100;
            return ((rb | (r-(r >> 8))) & 0xff00ff) | (((ga | (gCarry-(gCarry >> 8))) & 0xff00ff) << 8);
        }

        private int MaskAt(int fmt, int p, int x)
        {
            if (fmt == 3) return ram[p+x];
            if (fmt == 2) return ((ram[p+(x >> 1)] >> (4-4*(x & 1))) & 15)*17;
            return (ram[p+(x >> 3)] & (128 >> (x & 7))) == 0 ? 0 : 255;
        }

        // Interpolate horizontally once per source row. Keep the two separate
        // truncations of Lerp so that a scaled mask has the same edge pixels.
        private void SampleMask(int[] result, ref BitmapInfo map, int p, int width,
                                int n, int u, bool filter)
        {
            for (int j=0; j<n; ++j,u+=g.A)
            {
                int sx = u >> 8, alpha = MaskAt(map.Format,p,sx);
                if (filter)
                {
                    int b = sx+1 < width ? MaskAt(map.Format,p,sx+1) : 0;
                    alpha += ((b-alpha)*(u & 255)) >> 8;
                }
                result[j] = alpha;
            }
        }

        private void AlphaRows(ref BitmapInfo map, int source, int width, int x0,
                               int n, int y0, int y1, int u, int v, bool add, bool filter)
        {
            for (int a=0; a<256; ++a)
            {
                int alpha = a*g.Alpha/255;
                rowTable[a] = add ? ScaleRgb(g.Rgb,alpha) | (((alpha*alpha+127)/255) << 24) : alpha << 24;
            }
            int prev = -2;
            int[] top = rowPixels, bottom = rowOffsets;
            bool replace = g.Blend == 8, alphaOnly = !add || g.Rgb == 0;
            for (int y=y0; y<y1; ++y,v+=g.E)
            {
                int sy = v >> 8, fy = v & 255, p = source+sy*map.Stride;
                if (sy != prev)
                {
                    if (filter && sy == prev+1)
                    {
                        int[] tmp = top; top = bottom; bottom = tmp;
                    }
                    else SampleMask(top,ref map,p,width,n,u,filter);
                    if (filter)
                    {
                        if (sy+1 == map.Rows) Array.Clear(bottom,0,n);
                        else SampleMask(bottom,ref map,p+map.Stride,width,n,u,true);
                    }
                    prev = sy;
                }
                int dst = y*stride+x0;
                for (int j=0; j<n; ++j)
                {
                    int old = target[dst+j];
                    if (!replace && alphaOnly && (old >> 24) == -1) continue;
                    int alpha = top[j];
                    if (filter) alpha += ((bottom[j]-alpha)*fy) >> 8;
                    int value = rowTable[alpha];
                    if (replace) target[dst+j] = (old & 0xffffff) | value;
                    else if (value != 0) target[dst+j] = alphaOnly ?
                        ((uint)(old+value) < (uint)old ? old | -16777216 : old+value) :
                        SaturatingAdd(old,value);
                }
            }
        }
    }
}
