namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        // Tang only. Caller additionally checks cost > 0 && cost <= budget.
        // L1 at 1:1 with source-over, fully opaque modulation, identity
        // transform, no tags, stencil or alpha test. 0 bits preserve the entire
        // destination, 1 bits replace RGBA. No palette or asset-specific test.
        private bool TryTangL1(ref BitmapInfo map, int source, int width, int left, int top,
                              int x0, int x1, int y0, int y1)
        {
            if (map.Format != 1 || scalarBitmaps || tags != null || g.TestFragments ||
                g.AlphaTest != 1792 || g.StencilFunc != 0x700ff || g.StencilOp != 9 ||
                g.Mask != -1 || g.Blend != 20 || g.Alpha != 255 || map.Wrap != 0 ||
                g.A != 256 || g.E != 256 || (g.B|g.C|g.D|g.F) != 0 ||
                x1-left > width || y1-top > map.Rows || ((x0-left | x1-left) & 7) != 0 ||
                source < 0 || (long)source + (y1-top-1)*map.Stride + ((x1-left)>>3) > ramBytes)
                return false;
            int color = g.Rgb | unchecked((int)0xff000000);
            for (int y=y0; y<y1; ++y)
            {
                int p = source + (y-top)*map.Stride + ((x0-left)>>3);
                int dst = y*stride+x0;
                for (int end=dst+x1-x0; dst<end; dst+=8)
                {
                    int bits = ram[p++];
                    if (bits == 0) continue;
                    if ((bits & 128)!=0) target[dst] = color;
                    if ((bits &  64)!=0) target[dst+1] = color;
                    if ((bits &  32)!=0) target[dst+2] = color;
                    if ((bits &  16)!=0) target[dst+3] = color;
                    if ((bits &   8)!=0) target[dst+4] = color;
                    if ((bits &   4)!=0) target[dst+5] = color;
                    if ((bits &   2)!=0) target[dst+6] = color;
                    if ((bits &   1)!=0) target[dst+7] = color;
                }
            }
            return true;
        }
    }
}
