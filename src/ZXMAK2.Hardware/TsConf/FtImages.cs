using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using ZipLib.Checksums;
using ZipLib.Zip.Compression;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        internal static byte[] MotionJpeg(byte[] data, int length, out int width, out int height, out bool inserted)
        {
            return LoadJob.MotionJpeg(data,length,out width,out height,out inserted);
        }

        // One workspace per VIDEO session. Only the current validated extent
        // is exposed to GDI+ or consumed by the scaler, even after a short
        // or rejected image. FT LOADIMAGE and VDAC2 keep their RGB result.
        internal sealed class MovieBuffers
        {
            internal byte[] Compressed, Bgr;

            internal byte[] Decode(byte[] data, int length, out int width, out int height, out bool inserted)
            {
                return LoadJob.MotionJpeg(data,length,out width,out height,out inserted,this);
            }
        }

        private sealed partial class LoadJob
        {
            // ITU T.81 K.3 (vp_dht_std.svh). The preceding FF is already in
            // the stream. The final FF introduces the original SOS marker.
            private static readonly byte[] DefaultDht = Convert.FromBase64String(
                "xAGiAAABBQEBAQEBAQAAAAAAAAAAAQIDBAUGBwgJCgsQAAIBAwMCBAMFBQQEAAABfQECAwAEEQUSITFBBhNRYQcicRQygZGh"+
                "CCNCscEVUtHwJDNicoIJChYXGBkaJSYnKCkqNDU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6g4SFhoeI"+
                "iYqSk5SVlpeYmZqio6Slpqeoqaqys7S1tre4ubrCw8TFxsfIycrS09TV1tfY2drh4uPk5ebn6Onq8fLz9PX29/j5+gEAAwEB"+
                "AQEBAQEBAQAAAAAAAAECAwQFBgcICQoLEQACAQIEBAMEBwUEBAABAncAAQIDEQQFITEGEkFRB2FxEyIygQgUQpGhscEJIzNS"+
                "8BVictEKFiQ04SXxFxgZGiYnKCkqNTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqCg4SFhoeIiYqSk5SV"+
                "lpeYmZqio6Slpqeoqaqys7S1tre4ubrCw8TFxsfIycrS09TV1tfY2dri4+Tl5ufo6ery8/T19vf4+fr/");

            private LoadJob()
            {
                capacity = CanvasBytes;
                canvas = true;
            }

            internal static byte[] MotionJpeg(byte[] data, int count, out int w, out int h, out bool inserted, MovieBuffers work = null)
            {
                Require(count >= 4 && count <= MaxEncoded && count <= data.Length && data[0] == 255 && data[1] == 216);
                int needed = count+DefaultDht.Length;
                byte[] compressed = work == null ? null : work.Compressed;
                if (compressed == null || compressed.Length < needed)
                {
                    compressed = new byte[needed];
                    if (work != null) work.Compressed = compressed;
                }
                var job = new LoadJob { image = compressed, length = 2 };
                job.image[0] = 255;
                job.image[1] = 216;
                bool huffman = false;
                inserted = false;
                for (int i=2; i<count; i++)
                {
                    byte value = data[i];
                    if (job.jpegState == 1)
                    {
                        if (value == 196) huffman = true;
                        if (value == 218 && !huffman)
                        {
                            Buffer.BlockCopy(DefaultDht,0,job.image,job.length,DefaultDht.Length);
                            job.length += DefaultDht.Length;
                            inserted = huffman = true;
                        }
                    }
                    job.image[job.length++] = value;
                    if (!job.JpegByte(value)) continue;
                    w = job.width;
                    h = job.height;
                    Require(w <= 2048 && h <= 1536);
                    return job.DecodeJpeg(work);
                }
                throw new InvalidDataException();
            }
            // FT81x PM 5.19. Bound both the encoded input and its decoded
            // footprint. Look for an actual end of stream, not byte patterns
            // inside PNG data, JPEG tables, comments or EXIF thumbnails.
            private const int MaxEncoded = 4 << 20;
            private const int L8 = 3, Argb4 = 6, Rgb565 = 7, Pal565 = 14, Pal4444 = 15;
            private const int Header = 0x49484452, Palette = 0x504c5445, Transparency = 0x74524e53,
                              Pixels = 0x49444154, End = 0x49454e44;
            private byte[] image;
            private int received, length, width, height, format, pitch, paletteSize, encodedSize;
            private int chunk, next, channels, jpegState, segment, marker;
            private bool png, scan;
            private static void Require(bool ok)
            {
                if (!ok) throw new InvalidDataException();
            }

            private int Big16(int p) { return image[p]*256 + image[p+1]; }
            private int Big32(int p) { return (Big16(p)<<16) | Big16(p+2); }

            private void Layout(int w, int h, int fmt)
            {
                // Fullscreen sources are decoded in host memory. Only the
                // finished RGB565 canvas has to fit in the guest RAM_G.
                int limit = canvas || box != 0 ? 4096 : 2047;
                Require(w > 0 && h > 0 && w <= limit && h <= limit);
                if (canvas || box != 0) Require(w*h <= 8*1024*1024);
                // IMAGEINFO retains the header dimensions through all resize stages.
                if (width == 0) encodedSize = w | (h << 16);
                width = w;
                height = h;
                format = fmt;
                pitch = width * (fmt == Rgb565 || fmt == Argb4 ? 2 : 1);
                paletteSize = fmt == Pal565 || fmt == Pal4444 ? 512 : 0;
                if (box == 0) Require(Inside(Address,canvas ? CanvasBytes : paletteSize+pitch*height,capacity));
            }

            private bool AcceptImage(Ft812 ft, byte[] input, int offset)
            {
                if (image == null) image = new byte[8192];
                for (int i=0; i<4; ++i)
                {
                    Require(++received <= MaxEncoded);
                    if (length == image.Length) Array.Resize(ref image,image.Length*2);
                    byte value = input[offset+i];
                    image[length++] = value;
                    if (length < 2) continue;
                    if (length == 2)
                    {
                        png = Big16(0) == 0x8950;
                        Require(png || Big16(0) == 0xffd8);
                        chunk = 8;
                        continue;
                    }
                    if (!(png ? PngByte() : JpegByte(value))) continue;
                    byte[] pixels = png ? DecodePng() : DecodeJpeg();
                    if (canvas) pixels = Fit(pixels);
                    if (scaled) pixels = Area(pixels);
                    Require(Inside(Address,pixels.Length,Math.Min(capacity,ft.ramBytes)) && (box == 0 || pixels.Length <= room));
                    Buffer.BlockCopy(pixels,0,ft.ram,Address,pixels.Length);
                    // BL616 loadimage_done: PNG reports the first free byte,
                    // JPEG reports the beginning of the bitmap.
                    ft.imageAddress = vdac4 && png && box == 0 ? Address+pixels.Length : Address;
                    ft.sourceSize = encodedSize;
                    ft.imageLayout = (pitch<<16) | format | (format == Argb4 || format == Pal4444 ? 256 : 0);
                    ft.imagePalette = paletteSize;
                    ft.imageWidth = width;
                    ft.imageHeight = height;
                    ft.InvalidatePixels();
                    ft.dirty = true;
                    if ((Options & 2) == 0)
                    {
                        if (paletteSize != 0) ft.Emit(0x2a000000 | Address);
                        ft.BitmapSetup(Address+paletteSize,format,pitch,width,height,vdac4);
                    }
                    return true;
                }
                return false;
            }

            private bool PngByte()
            {
                if (length == 8) Require(Big16(2) == 0x4e47 && Big32(4) == 0x0d0a1a0a);
                if (length == chunk+8)
                {
                    int size = Big32(chunk);
                    Require(size >= 0 && size <= MaxEncoded-chunk-12);
                    next = chunk+12+size;
                    if (chunk == 8) Require(Big32(chunk+4) == Header && size == 13);
                }
                if (length != next) return false;
                int type = Big32(chunk+4);
                if (type == End) { Require(Big32(chunk) == 0); return true; }
                chunk = next;
                return false;
            }

            private byte[] DecodePng()
            {
                int colors = 0, count = 0, compressed = 0;
                var crc = new Crc32();
                // Concatenate IDAT in place. The write position never reaches
                // the unread chunk; preserve PLTE and tRNS separately.
                byte[] entries = null, opacity = null;
                int depth = 8, interlace = 0;
                long transparent = -1;
                for (int p=8; p<length; )
                {
                    int n = Big32(p), type = Big32(p+4), start = p+8;
                    crc.Reset();
                    crc.Update(image,p+4,n+4);
                    Require((uint)crc.Value == (uint)Big32(start+n));
                    switch (type)
                    {
                        case Header:
                            depth = image[start+8];
                            interlace = image[start+12];
                            int t = image[start+9];
                            Require(p == 8 && image[start+10] == 0 && image[start+11] == 0 &&
                                    interlace <= (vdac4 ? 1 : 0));
                            Require(t == 0 || t == 2 || t == 3 || t == 6 || (vdac4 && t == 4));
                            Require(depth == 8 || vdac4 && (depth == 16 && t != 3 ||
                                (t == 0 || t == 3) && (depth == 1 || depth == 2 || depth == 4)));
                            channels = t == 6 ? 4 : t == 2 ? 3 : t == 4 ? 2 : 1;
                            Layout(Big32(start),Big32(start+4),t == 3 ? Pal565 : t == 0 ? L8 : t == 2 ? Rgb565 : Argb4);
                            break;
                        case Palette:
                            Require(entries == null && n > 0 && n <= 768 && n%3 == 0 && compressed == 0);
                            colors = n/3;
                            Require(paletteSize == 0 || colors <= (1 << depth));
                            entries = new byte[n];
                            Buffer.BlockCopy(image,start,entries,0,n);
                            break;
                        case Transparency:
                            if (format == Pal565 || format == Pal4444)
                            {
                                Require(opacity == null && n > 0 && n <= colors && compressed == 0);
                                count = n;
                                opacity = new byte[n];
                                Buffer.BlockCopy(image,start,opacity,0,n);
                                format = Pal4444;
                            }
                            else if (canvas || box != 0)
                            {
                                Require(compressed == 0 && transparent < 0 && (channels == 1 || channels == 3) && n == channels*2);
                                transparent = 0;
                                for (int i=0; i<n; i+=2)
                                {
                                    int sample = Big16(start+i);
                                    Require(sample < (1 << depth));
                                    transparent = (transparent<<16) | (uint)sample;
                                }
                            }
                            break;
                        case Pixels:
                            Buffer.BlockCopy(image,start,image,compressed,n);
                            compressed += n;
                            break;
                        case End: break;
                        default: Require((type & 0x20000000) != 0); break;
                    }
                    p += n+12;
                }
                Require(compressed != 0 && (paletteSize == 0 || entries != null));
                if (box != 0)
                {
                    if (transparent >= 0) { format = Argb4; pitch = width*2; }
                    if (paletteSize != 0) paletteSize = colors*2;
                    BoxTarget();
                }
                var z = new Inflater();
                z.SetInput(image,0,compressed);
                byte[] dst = new byte[scaled ? width*height*4 : canvas ? width*height*3 : paletteSize+pitch*height];
                if (!canvas && !scaled && paletteSize != 0)
                    for (int i=0; i<colors; ++i)
                        Pack(dst,i*2,entries[i*3],entries[i*3+1],entries[i*3+2],i<count ? opacity[i] : 255);

                // Each Adam7 pass has its own previous row. Filters operate on
                // packed bytes. Scatter directly into the final bitmap.
                for (int pass=interlace; pass<=(interlace == 0 ? 0 : 7); ++pass)
                {
                    int x0=PassX[pass], y0=PassY[pass], dx=StepX[pass], dy=StepY[pass];
                    if (x0>=width || y0>=height) continue;
                    int bits=channels*depth, stride=(bits+7)/8;
                    int row=1+(((width-x0+dx-1)/dx)*bits+7)/8;
                    var prev=new byte[row];
                    var line=new byte[row];
                    for (int y=y0; y<height; y+=dy)
                    {
                        Require(z.Inflate(line)==row && line[0]<=4);
                        int filter=line[0];
                        if (filter!=0) for (int i=1;i<row;++i)
                        {
                            int a=i>stride ? line[i-stride] : 0;
                            int b=prev[i], c=i>stride ? prev[i-stride] : 0;
                            int add=filter==1 ? a : filter==2 ? b : filter==3 ? (a+b)/2 : Paeth(a,b,c);
                            line[i]=unchecked((byte)(line[i]+add));
                        }
                        for (int x=x0,bit=0;x<width;x+=dx,bit+=bits)
                        {
                            int p=1+(bit>>3), step=depth==16 ? 2 : 1;
                            int r=line[p], g, b, alpha=255;
                            if (depth<8) r=(r>>(8-depth-(bit&7))) & ((1<<depth)-1);
                            int idx=y*width+x;
                            if (paletteSize!=0)
                            {
                                Require(r<colors);
                                if (!canvas && !scaled) {dst[paletteSize+idx]=(byte)r; continue;}
                                if (r<count) alpha=opacity[r];
                                g=entries[r*3+1]; b=entries[r*3+2]; r=entries[r*3];
                            }
                            else
                            {
                                // Compare the full tRNS sample before discarding the low byte.
                                if (transparent>=0)
                                {
                                    long key=0;
                                    for (int k=0;k<channels;k++)
                                    {
                                        int i=p+k*step;
                                        int v=depth==16 ? (line[i]<<8)|line[i+1] : depth==8 ? line[i] : r;
                                        key=(key<<16)|(uint)v;
                                    }
                                    if (transparent==key) alpha=0;
                                }
                                if (depth<8) r*=255/((1<<depth)-1);
                                g=channels<3 ? r : line[p+step];
                                b=channels<3 ? r : line[p+2*step];
                                if (channels==2 || channels==4) alpha=line[p+(channels-1)*step];
                            }
                            if (scaled)
                            {
                                dst[4*idx]=(byte)r; dst[4*idx+1]=(byte)g;
                                dst[4*idx+2]=(byte)b; dst[4*idx+3]=(byte)alpha;
                            }
                            else if (canvas)
                            {
                                dst[3*idx]=(byte)((r*alpha+127)/255);
                                dst[3*idx+1]=(byte)((g*alpha+127)/255);
                                dst[3*idx+2]=(byte)((b*alpha+127)/255);
                            }
                            else if (format==L8) dst[idx]=(byte)r;
                            else Pack(dst,idx*2,r,g,b,alpha);
                        }
                        var tmp=prev; prev=line; line=tmp;
                    }
                }
                Require(z.Inflate(new byte[1])==0 && z.IsFinished && z.RemainingInput==0);
                return dst;
            }

            // Index 0 is an ordinary non-interlaced image.
            private static readonly int[] PassX={0,0,4,0,2,0,1,0}, PassY={0,0,0,4,0,2,0,1};
            private static readonly int[] StepX={1,8,8,4,4,2,2,1}, StepY={1,8,8,8,4,4,2,2};

            private static int Paeth(int a,int b,int c)
            {
                int x = Math.Abs(b-c), y = Math.Abs(a-c), z = Math.Abs(a+b-2*c);
                return x <= y && x <= z ? a : y <= z ? b : c;
            }

            private void Pack(byte[] dst,int p,int r,int g,int b,int a)
            {
                int pixel = format == Argb4 || format == Pal4444 ?
                    ((a & 240)<<8) | ((r & 240)<<4) | (g & 240) | (b>>4) :
                    ((r & 248)<<8) | ((g & 252)<<3) | (b>>3);
                dst[p] = (byte)pixel;
                dst[p+1] = (byte)(pixel>>8);
            }

            private int targetWidth, targetHeight, replaySpace;
            private bool scaled;

            private void ProgressiveSpace(int sample)
            {
                // BL616 43/44 prog_plan. Estimate the additional copy for replay
                // from the padded MCU grid, not the size of the compressed file.
                int maxH=0, maxV=0, blocks=0;
                for (int i=0;i<channels;i++)
                {
                    int h=image[sample+i*3]>>4, v=image[sample+i*3]&15;
                    Require(h>=1 && h<=4 && v>=1 && v<=4);
                    maxH=Math.Max(maxH,h); maxV=Math.Max(maxV,v);
                    blocks+=h*v;
                }
                int across=(width+8*maxH-1)/(8*maxH);
                int total=blocks*across*((height+8*maxV-1)/(8*maxV));
                // Conservative pool bound from the 32-bit layout. Host decoding
                // does not spill draft bytes into guest RAM or simulate DMA time.
                const int pool=294600-22608;
                const int checkpoints=64*44+8, tables=2756+8, replay=1024;
                int copy=4096+12*total;
                if (total*128>pool && copy+1024<room && checkpoints+tables+replay+blocks*across*128<pool)
                    replaySpace=copy;
            }

            private void BoxTarget()
            {
                int bw=Math.Min(box&65535,2047), bh=Math.Min((int)((uint)box>>16),2047);
                int w=width,h=height,available=room-replaySpace;
                if (w<=bw && h<=bh && paletteSize+pitch*h<=available) return;
                if (w>bw || h>bh)
                {
                    if (width*bh>=height*bw)
                    {
                        w=bw;
                        h=Math.Max(1,(height*bw+width/2)/width);
                    }
                    else
                    {
                        h=bh;
                        w=Math.Max(1,(width*bh+height/2)/height);
                    }
                }
                int bpp=format == L8 ? 1 : 2;
                while (w*h*bpp>available)
                {
                    Require(w>1 || h>1);
                    w=Math.Max(1,w*15/16);
                    h=Math.Max(1,h*15/16);
                }
                targetWidth=w;
                targetHeight=h;
                scaled=true;
            }

            // Integrate source cells in integer units of 1/targetWidth and
            // 1/targetHeight. Weight by alpha before reducing to the FT format.
            private byte[] Area(byte[] src)
            {
                int sw=width,sh=height,w=targetWidth,h=targetHeight;
                int output=format==Pal565 ? Rgb565 : format==Pal4444 ? Argb4 : format;
                Layout(w,h,output);
                byte[] dst=new byte[pitch*h];
                int offset=0;
                long area=sw*sh;
                for (int y=0;y<h;y++)
                {
                    int top=y*sh,bottom=top+sh;
                    for (int x=0;x<w;x++)
                    {
                        int left=x*sw,right=left+sw;
                        long r=0,g=0,b=0,a=0;
                        for (int j=top/h;j*h<bottom;j++)
                        {
                            int dy=Math.Min((j+1)*h,bottom)-Math.Max(j*h,top);
                            for (int i=left/w;i*w<right;i++)
                            {
                                int dx=Math.Min((i+1)*w,right)-Math.Max(i*w,left);
                                int p=4*(j*sw+i);
                                long weight=(long)dy*dx*src[p+3];
                                r+=weight*src[p]; g+=weight*src[p+1]; b+=weight*src[p+2]; a+=weight;
                            }
                        }
                        long norm=Math.Max(1L,a);
                        int red=(int)((r+a/2)/norm);
                        if (output==L8) dst[offset++]=(byte)red;
                        else
                        {
                            Pack(dst,offset,red,(int)((g+a/2)/norm),(int)((b+a/2)/norm),(int)((a+area/2)/area));
                            offset+=2;
                        }
                    }
                }
                return dst;
            }

            private bool JpegByte(byte b)
            {
                switch (jpegState)
                {
                    case 0:
                        if (b == 255) jpegState = 1;
                        else Require(scan);
                        break;
                    case 1:
                        if (b == 255) break;
                        if (b == 0 || (b >= 0xd0 && b <= 0xd7))
                        {
                            Require(scan);
                            jpegState = 0;
                            break;
                        }
                        if (b == 0xd9) { Require(scan && width > 0); return true; }
                        Require(b == 0xc0 || (vdac4 && b == 0xc2) || b == 0xc4 || b == 0xda || b == 0xdb || b == 0xdd ||
                                b == 0xfe || (b >= 0xe0 && b <= 0xef));
                        marker = b;
                        scan = false;
                        jpegState = 2;
                        break;
                    case 2: jpegState = 3; break;
                    case 3:
                        segment = length-2;
                        int n = Big16(segment);
                        Require(n >= 2 && n <= MaxEncoded-segment);
                        next = segment+n;
                        jpegState = 4;
                        break;
                }
                if (jpegState == 4 && length == next)
                {
                    if (marker == 0xc0 || marker == 0xc2)
                    {
                        Require(width == 0 && next-segment >= 11 && image[segment+2] == 8);
                        channels = image[segment+7];
                        Require((channels == 1 || channels == 3) && next-segment == 8+channels*3);
                        Layout(Big16(segment+5),Big16(segment+3),channels == 1 || (Options & 1) != 0 ? L8 : Rgb565);
                        if (box != 0 && marker == 0xc2) ProgressiveSpace(segment+9);
                    }
                    if (marker == 0xda)
                    {
                        Require(width > 0 && next-segment >= 8);
                        scan = true;
                    }
                    // Metadata is irrelevant to the FT bitmap. Do not send
                    // EXIF thumbnails or colour profiles to the host decoder.
                    if (marker >= 0xe0) length = segment-2;
                    jpegState = 0;
                }
                return false;
            }

            private static Bitmap OpenJpeg(Stream stream)
            {
                // GDI+ can also report an invalid image as OutOfMemory.
                // Restrict this translation to loading the validated, bounded JPEG.
                try { return new Bitmap(stream,false); }
                catch (OutOfMemoryException e) { throw new InvalidDataException("Invalid JPEG",e); }
            }

            // Only BOX requests use scaled JPEG decoding. Like the BL616,
            // reduce in the decoder before averaging the remaining area.
            // Rounding up here matters for non-MCU-aligned pictures.
            private byte[] DecodeReducedJpeg(int divisor)
            {
                int w=(width+divisor-1)/divisor, h=(height+divisor-1)/divisor;
                var pixels=new byte[w*h*4];
                using (var stream=new MemoryStream(image,0,length,false))
                {
                    var source=new BitmapImage();
                    source.BeginInit();
                    source.CacheOption=BitmapCacheOption.OnLoad;
                    source.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
                    source.StreamSource=stream;
                    source.DecodePixelWidth=w;
                    source.DecodePixelHeight=h;
                    source.EndInit();
                    Require(source.PixelWidth==w && source.PixelHeight==h);
                    var output=new FormatConvertedBitmap(source,System.Windows.Media.PixelFormats.Bgra32,null,0);
                    output.CopyPixels(pixels,4*w,0);
                }
                for (int i=0;i<pixels.Length;i+=4)
                {
                    byte b=pixels[i], g=pixels[i+1], r=pixels[i+2];
                    if (format==L8) r=g=b=(byte)((77*r+150*g+29*b+128)>>8);
                    pixels[i]=r; pixels[i+1]=g; pixels[i+2]=b; pixels[i+3]=255;
                }
                width=w;
                height=h;
                return pixels;
            }

            private byte[] DecodeJpeg(MovieBuffers work = null)
            {
                if (box != 0) BoxTarget();
                if (scaled)
                {
                    int ratio=Math.Min(width/targetWidth,height/targetHeight);
                    if (ratio>=2)
                    {
                        try { return DecodeReducedJpeg(ratio>=8 ? 8 : ratio>=4 ? 4 : 2); }
                        catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is FormatException)
                        { throw new InvalidDataException("Invalid reduced JPEG",ex); }
                    }
                }
                byte[] pixels = work == null ? new byte[height*(scaled ? width*4 : canvas ? width*3 : pitch)] : null;
                using (var stream = new MemoryStream(image,0,length,false))
                using (var bitmap = OpenJpeg(stream))
                {
                    Require(bitmap.Width == width && bitmap.Height == height);
                    var rows = bitmap.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
                    try
                    {
                        if (work != null)
                        {
                            // VIDEO can consume the native BGR layout directly.
                            // GDI+ may pad each row or return bottom-up data.
                            int row = width*3, size = row*height;
                            if (work.Bgr == null || work.Bgr.Length < size) work.Bgr = new byte[size];
                            if (rows.Stride == row)
                                Marshal.Copy(rows.Scan0,work.Bgr,0,size);
                            else
                                for (int y=0; y<height; ++y)
                                    Marshal.Copy(IntPtr.Add(rows.Scan0,y*rows.Stride),work.Bgr,y*row,row);
                            return work.Bgr;
                        }
                        byte[] line = new byte[width*3];
                        int o = 0;
                        for (int y=0; y<height; ++y)
                        {
                            Marshal.Copy(IntPtr.Add(rows.Scan0,y*rows.Stride),line,0,line.Length);
                            for (int i=0; i<line.Length; i+=3)
                            {
                                int r = line[i+2], g = line[i+1], b = line[i];
                                if (scaled)
                                {
                                    if (format == L8) r = g = b = (77*r+150*g+29*b+128)>>8;
                                    pixels[o++] = (byte)r; pixels[o++] = (byte)g;
                                    pixels[o++] = (byte)b; pixels[o++] = 255;
                                }
                                else if (canvas)
                                {
                                    pixels[o++] = (byte)r;
                                    pixels[o++] = (byte)g;
                                    pixels[o++] = (byte)b;
                                }
                                else if (format == L8) pixels[o++] = (byte)((77*r+150*g+29*b+128)>>8);
                                else { Pack(pixels,o,r,g,b,255); o+=2; }
                            }
                        }
                    }
                    finally { bitmap.UnlockBits(rows); }
                }
                return pixels;
            }
        }
    }
}
