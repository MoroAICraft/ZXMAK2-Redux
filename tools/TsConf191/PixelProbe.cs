// Standalone x86 integration probe. Use a disposable Clean directory (see README).
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using ZXMAK2.Host.Entities;
using System.Runtime.CompilerServices;
using ZXMAK2.Dependency;
using ZXMAK2.Host.WinForms.Views;
using ZXMAK2.Host.WinForms.Tools;
using ZXMAK2.Host.WinForms.Controls;
using ZXMAK2.Host.Presentation.Interfaces;
using ZXMAK2.Host.WinForms.Services;
using ZXMAK2.Host.WinForms.Mdx;
using ZXMAK2.Host.WinForms.Mdx.Renderers;
using ZXMAK2.DirectX;
using ZXMAK2.DirectX.Direct3D;

internal class PixelProbe
{
    const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
    [StructLayout(LayoutKind.Sequential)] struct Surface { public int pitch; public IntPtr pixels; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Lock(IntPtr p, out Surface s, IntPtr rect, int flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Unlock(IntPtr p);
    static T Slot<T>(IntPtr p, int i) where T:class
    {
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p), i*IntPtr.Size),typeof(T));
    }
    static void Check(bool ok,string s) { if(!ok) throw new Exception(s); }

    static double Reference(int pixel,int size,int target)
    {
        double lo = (double)pixel*size/target;
        double hi = (double)(pixel+1)*size/target;
        double areas = 0;
        for(int i = (int)lo;i<hi;++i)
            if ((i%3)==1) areas += Math.Min(i+1,hi) - Math.Max(i,lo);
        return 255 * areas/(hi-lo);
    }

    static void Layout()
    {
        int count = 0;
        var method = typeof(ScaleHelper).GetMethod("GetVideoRect", BindingFlags.Static|BindingFlags.NonPublic);
        foreach (var size in new[]{new Size(1366,768),new Size(320,200),new Size(640,480),new Size(512,256)})
        foreach (var window in new[]{new Size(320,240),new Size(563,424),new Size(1366,768),new Size(1920,1080)})
        foreach (ScaleMode mode in Enum.GetValues(typeof(ScaleMode)))
        foreach (float ratio in new[]{1f, 0.94f, 1.2f})
        {
            SizeF src=new SizeF(size.Width, size.Height*ratio);
            RectangleF legacy=(RectangleF)method.Invoke(null,new object[]{mode,window,src,false});
            RectangleF fit=(RectangleF)method.Invoke(null,new object[]{mode,window,src,true});
            Check(legacy.Equals(ScaleHelper.GetDestinationRect(mode,window,src)),"old geometry");
            Check(fit.Left>=0 && fit.Top>=0 && fit.Right<=window.Width && fit.Bottom<=window.Height,"outside");
            if (mode!=ScaleMode.Stretch && (window.Width<src.Width || window.Height<src.Height)) {
                Check(Math.Abs(fit.Width*src.Height-src.Width*fit.Height) <= Math.Max(src.Width,src.Height)*0.51, "aspect");
            }
            count++;
        }
        Console.WriteLine("PASS {0} layout cases with and without filter",count);
    }

    static void Interface()
    {
        RuntimeHelpers.RunClassConstructor(typeof(MainView).TypeHandle);
        var resolver = Locator.Resolve<IResolver>();
        using(var view = new MainView(resolver))
        {
            var menu=(ToolStripMenuItem)typeof(MainView).GetField("menuView",Internal).GetValue(view);
            var item=(ToolStripMenuItem)menu.DropDownItems["menuViewPixelScaling"];
            var output=(RenderVideo)typeof(MainView).GetField("renderVideo",Internal).GetValue(view);
            Check(!item.Checked && !output.PixelScaling,"expected default off");
            var cfg=(SettingService)resolver.Resolve<ISettingService>();
            Check(!cfg.RenderPixelScaling,"default setting");
            bool smooth=cfg.RenderSmooth;
            item.PerformClick();
            Check(output.PixelScaling && (new SettingService()).RenderPixelScaling,"first enable");
            item.PerformClick();
            Check(!output.PixelScaling && !(new SettingService()).RenderPixelScaling,"disable");
            item.PerformClick();
            Check(output.PixelScaling && (new SettingService()).RenderPixelScaling && (new SettingService()).RenderSmooth==smooth,"enable");
            Check((string)typeof(RenderVideo).GetProperty("ScalingStatus",Internal).GetValue(output,null)=="Lite - GDI","GDI status");
            var frame=new FrameVideo(500,400,1);
            for (int i=0;i<frame.Buffer.Length;i++) frame.Buffer[i]=unchecked((int)0xffaa44aa);
            typeof(RenderVideo).GetMethod("UpdateGdi",Internal).Invoke(output,new object[]{frame});
            using(var bmp=new Bitmap(250,250))
            using(var g=Graphics.FromImage(bmp))
            {
                output.ScaleMode=ScaleMode.SquarePixelSize;
                typeof(RenderVideo).GetMethod("RenderGdi",Internal).Invoke(output,new object[]{g,new Rectangle(0,0,250,250)});
                Check(bmp.GetPixel(125,125).R==170 && bmp.GetPixel(125,20).R==0,"GDI fit");
            }
            Console.WriteLine("PASS hidden WinForms View menu, toggle, settings persistence, GDI fallback");
        }
    }

    static void Draw(Direct3DDevice9 dev,VideoRenderer layer,int dx,int dy)
    {
        dev.Clear(D3DCLEAR.TARGET, 0, 1, 0).CheckError();
        dev.BeginScene().CheckError();
        try { layer.Render(dx,dy); }
        finally { dev.EndScene().CheckError(); }
    }

    static void Probe(Form window, int sx,int sy, int dx, int dy, bool cropped)
    {
        var pp = new D3DPRESENT_PARAMETERS();
        pp.Windowed=true;
        pp.hDeviceWindow=window.Handle;
        pp.SwapEffect=D3DSWAPEFFECT.D3DSWAPEFFECT_DISCARD;
        pp.BackBufferFormat=D3DFORMAT.D3DFMT_A8R8G8B8;
        pp.BackBufferWidth=dx;
        pp.BackBufferHeight=dy;
        pp.BackBufferCount=1;
        pp.Flags=D3DPRESENTFLAG.LOCKABLE_BACKBUFFER;
        using(var d3d = new Direct3D9())
        using(var dev=d3d.CreateDevice(0,D3DDEVTYPE.D3DDEVTYPE_HAL,window.Handle,
                D3DCREATE.D3DCREATE_SOFTWARE_VERTEXPROCESSING|D3DCREATE.D3DCREATE_NOWINDOWCHANGES|D3DCREATE.D3DCREATE_FPU_PRESERVE,pp))
        using(var chain=dev.GetSwapChain(0))
        using(var target=chain.GetBackBuffer(0))
        {
            var allocator=new AllocatorPresenter();
            typeof(AllocatorPresenter).GetField("_device",Internal).SetValue(allocator,dev);
            typeof(AllocatorPresenter).GetMethod("OnDeviceInit",Internal).Invoke(allocator,null);
            using(var layer=new VideoRenderer(allocator))
            {
                layer.IsVisible=true;
                layer.Load();
                layer.ScaleMode=ScaleMode.Stretch;
                layer.NoBorder=cropped;
                int b=cropped?3:0;
                var frame=new FrameVideo(sx+2*b,sy+2*b,1,new Rectangle(b,b,sx,sy));
                for(int y=0;y<sy;y++)
                for(int x=0;x<sx;x++)
                    frame.Buffer[(y+b)*frame.Size.Width+x+b] = unchecked((int)0xff0000ff) | (x%3==1?0xff0000:0) | (y%3==1?0xff00:0);
                layer.Update(frame);
                double baseline=0, measured=0;
                foreach(bool enabled in new[]{false,true,false})
                {
                    typeof(VideoRenderer).GetField("PixelScalingEnabled",Internal).SetValue(layer, enabled);
                    Draw(dev,layer,dx,dy);
                    var state=(string)typeof(VideoRenderer).GetProperty("ScalingStatus",Internal).GetValue(layer,null);
                    var pixels=target.NativePointer;
                    Surface s;
                    Marshal.ThrowExceptionForHR(Slot<Lock>(pixels,13)(pixels,out s,IntPtr.Zero,16));
                    int[] row=new int[dx];
                    double max=0, error=0; int bleed=0;
                    try {
                        double[] expected=new double[dx];
                        for(int x=0;x<dx;x++) expected[x]=Reference(x,sx,dx);
                        for(int y=0;y<dy;y++)
                        {
                            double gy=Reference(y,sy,dy);
                            Marshal.Copy(IntPtr.Add(s.pixels,y*s.pitch),row,0,dx);
                            for(int x=0;x<dx;x++)
                            {
                                int v=row[x];
                                var red=Math.Abs(((v>>16)&255)-expected[x]);
                                var green=Math.Abs(((v>>8)&255)-gy);
                                if ((v&255)<253) bleed++;
                                error+=red+green; max=Math.Max(max,Math.Max(red,green));
                            }
                        }
                    } finally { Marshal.ThrowExceptionForHR(Slot<Unlock>(pixels,14)(pixels)); }
                    error/=(2*dx*dy);
                    Console.WriteLine("{0}x{1} -> {2}x{3}, cropped={4}, mode={5}, meanError={6:F4} max={7:F3} bleed={8}",sx,sy,dx,dy,cropped,enabled?state:"legacy",error,max,bleed);
                    if (sx==1366 && dx==640)
                    {
                        var times=new double[120];
                        var read=Slot<Lock>(pixels,13);
                        var release=Slot<Unlock>(pixels,14);
                        Stopwatch clock = Stopwatch.StartNew();
                        for (int i=0;i<times.Length;i++)
                        {
                            clock.Restart();
                            layer.Update(frame);
                            Draw(dev,layer,dx,dy);
                            Marshal.ThrowExceptionForHR(read(pixels,out s,IntPtr.Zero,16));
                            Marshal.ThrowExceptionForHR(release(pixels));
                            times[i]=clock.Elapsed.TotalMilliseconds;
                        }
                        Array.Sort(times);
                        Console.WriteLine("GPU synthetic upload+draw+read fence, ms n=120 mode={0} median={1:F3} p95={2:F3} p99={3:F3}",enabled?state:"legacy",times[59],times[113],times[118]);
                    }
                    if(enabled)
                    {
                        measured=error;
                        Check(state==((dx%sx==0 && dy%sy==0)?"Integer":"GPU"),"gpu shader inactive");
                        Check(max<4.0 && bleed==0,"area filter failed");
                    }
                    else if(baseline==0)baseline=error;
                    else Check(Math.Abs(baseline-error)<0.0001,"old mode differs after switching back");
                }
                Check(measured<=baseline+0.15,"area coverage regression");
                var watch=typeof(VideoRenderer).GetField("_scaling",Internal).GetValue(layer);
                var tick=watch.GetType().GetMethod("Presented",Internal);
                typeof(VideoRenderer).GetField("PixelScalingEnabled",Internal).SetValue(layer,true);
                Draw(dev,layer,dx,dy);
                if(dx%sx!=0 || dy%sy!=0)
                {
                    for(int i=1;i<=61;i++) tick.Invoke(watch,new object[]{Stopwatch.Frequency*i/25,60});
                    Draw(dev,layer,dx,dy);
                    Check(((string)watch.GetType().GetProperty("State").GetValue(watch,null)).StartsWith("Lite"),"no fallback");
                    typeof(VideoRenderer).GetField("PixelScalingEnabled",Internal).SetValue(layer,false);
                    Draw(dev,layer,dx,dy);
                    typeof(VideoRenderer).GetField("PixelScalingEnabled",Internal).SetValue(layer,true);
                    Draw(dev,layer,dx,dy);
                    Check((string)watch.GetType().GetProperty("State").GetValue(watch,null)=="GPU","no recovery");
                }
                layer.Unload();
                layer.Load();
                Draw(dev,layer,dx,dy);
            }
            typeof(AllocatorPresenter).GetField("_device",Internal).SetValue(allocator,null);
            allocator.Dispose();
        }
    }

    [STAThread] static int Main()
    {
        try {
            Layout();
            Interface();
            using(var window=new Form())
            {
                window.ClientSize=new Size(640,480);
                Probe(window,320,200,640,400,false);
                Probe(window,320,200,751,456,true);
                Probe(window,640,480,451,371,false);
                Probe(window,1366,768,640,360,true);
                Probe(window,1366,768,401,205,false);
                Probe(window,512,256,1024,215,true);
            }
            Console.WriteLine("PASS area coverage, active bounds, toggle, watchdog, device reload");
            return 0;
        } catch(Exception e) { Console.WriteLine(e); return 1; }
    }
}
