using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        private sealed partial class LoadJob
        {
            // VDAC4 BL616 ft_image.c, OPT_FULLSCREEN. Work in RGB888 until
            // both passes are complete. Quantizing the input loses gradients.
            private const int CanvasWidth = 1024, CanvasHeight = 768;
            private const int CanvasBytes = CanvasWidth*CanvasHeight*2;

            private byte[] Fit(byte[] rgb)
            {
                int w = CanvasWidth, h = CanvasHeight;
                if (width*h >= height*w) h = Math.Max(1,(height*w+width/2)/width);
                else w = Math.Max(1,(width*h+height/2)/height);
                if (height > width*100 && h < height)
                {
                    rgb = ResizeAxis(rgb,height,h,width,true);
                    rgb = ResizeAxis(rgb,width,w,h,false);
                }
                else
                {
                    rgb = ResizeAxis(rgb,width,w,height,false);
                    rgb = ResizeAxis(rgb,height,h,w,true);
                }
                int left = (CanvasWidth-w)/2, top = (CanvasHeight-h)/2;
                Layout(CanvasWidth,CanvasHeight,Rgb565);
                byte[] result = new byte[CanvasBytes];
                for (int y=0, p=0; y<h; ++y)
                {
                    int dst = (y+top)*pitch+left*2;
                    for (int x=0; x<w; ++x, p+=3, dst+=2)
                        Pack(result,dst,rgb[p],rgb[p+1],rgb[p+2],255);
                }
                return result;
            }

            // Triangle filter, centre of each pixel, renormalized at the
            // edges. BL616 rounds to 8 bits after each pass (22-bit weights).
            private static byte[] ResizeAxis(byte[] input,int from,int to,int lines,bool vertical)
            {
                if (from == to) return input;
                double ratio = (double)from/to, radius = Math.Max(1.0,ratio);
                var output = new byte[lines*3*to];
                int stride = vertical ? lines*3 : 3;
                int[] weights = new int[2*(int)Math.Ceiling(radius)+1];
                for (int i=0; i<to; ++i)
                {
                    double center = (i+0.5)*ratio;
                    int lo = Math.Max(0,(int)(center-radius+0.5));
                    int hi = Math.Min(from,(int)(center+radius+0.5));
                    double sum = 0;
                    for (int j=lo; j<hi; ++j)
                        sum += Math.Max(0,1.0-Math.Abs((j+0.5-center)/radius));
                    for (int j=lo; j<hi; ++j)
                    {
                        double weight = Math.Max(0,1.0-Math.Abs((j+0.5-center)/radius));
                        weights[j-lo] = (int)(0.5+weight/sum*(1<<22));
                    }
                    int src = lo*stride, dst = i*stride;
                    for (int k=0; k<lines; ++k)
                    {
                        int r = 1<<21, g = r, b = r;
                        for (int j=0, p=src; j<hi-lo; ++j, p+=stride)
                        {
                            int weight = weights[j];
                            r += weight*input[p];
                            g += weight*input[p+1];
                            b += weight*input[p+2];
                        }
                        output[dst] = (byte)(r>>22);
                        output[dst+1] = (byte)(g>>22);
                        output[dst+2] = (byte)(b>>22);
                        src += vertical ? 3 : 3*from;
                        dst += vertical ? 3 : 3*to;
                    }
                }
                return output;
            }
        }
    }
}
