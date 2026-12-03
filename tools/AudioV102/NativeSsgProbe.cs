// Isolated x86 .NET 4 probe. Loads baseline and candidate C ABI side by side.
// No emulator, user media or installed DLL is modified by this program.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

static class NativeSsgProbe
{
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr LoadLibrary(string name);
    [DllImport("kernel32.dll", CharSet=CharSet.Ansi, SetLastError=true)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr CreateFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void HandleFn(IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ByteFn(IntPtr p, byte value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte ReadFn(IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ClockFn(IntPtr p, uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void GenerateFn(IntPtr p, [Out] short[] output, uint count, uint rate);

    sealed class Chip : IDisposable
    {
        IntPtr module, instance;
        readonly HandleFn destroy, reset;
        readonly ByteFn address, data;
        readonly ReadFn status, irq;
        readonly ClockFn clock;
        readonly GenerateFn generate;
        T Symbol<T>(string name) where T : class
        {
            IntPtr p=GetProcAddress(module,"omni_opn_"+name);
            if(p==IntPtr.Zero) throw new Exception("Missing export "+name);
            return Marshal.GetDelegateForFunctionPointer(p,typeof(T)) as T;
        }
        public Chip(string path)
        {
            module=LoadLibrary(System.IO.Path.GetFullPath(path));
            if(module==IntPtr.Zero)throw new Exception("LoadLibrary failed "+Marshal.GetLastWin32Error()+": "+path);
            destroy=Symbol<HandleFn>("destroy");reset=Symbol<HandleFn>("reset");
            address=Symbol<ByteFn>("address");data=Symbol<ByteFn>("data");
            status=Symbol<ReadFn>("status");irq=Symbol<ReadFn>("irq");
            clock=Symbol<ClockFn>("set_clock");generate=Symbol<GenerateFn>("generate");
            instance=Symbol<CreateFn>("create")();
            if(instance==IntPtr.Zero)throw new Exception("Native create failed");
        }
        public void Address(int r){address(instance,(byte)r);}
        public void Data(int d){data(instance,(byte)d);}
        public void Reg(int r,int d){Address(r);Data(d);}
        public void Reset(){reset(instance);}
        public void Clock(uint hz){clock(instance,hz);}
        public byte Status(){return status(instance);}
        public byte Irq(){return irq(instance);}
        public void Generate(short[] output,int count,int rate){generate(instance,output,(uint)count,(uint)rate);}
        public void Dispose(){if(instance!=IntPtr.Zero){destroy(instance);instance=IntPtr.Zero;}if(module!=IntPtr.Zero){FreeLibrary(module);module=IntPtr.Zero;}}
    }
    static long samples, checks, nonzero;
    static ulong hash=14695981039346656037UL;
    static void Check(bool ok,string label){checks++;if(!ok)throw new Exception(label);}
    static void Status(Chip a,Chip b,string label)
    {
        Check(a.Status()==b.Status(),label+" status");
        Check(a.Irq()==b.Irq(),label+" IRQ");
    }
    static void Both(Chip a,Chip b,int r,int d)
    {
        a.Address(r);b.Address(r);Status(a,b,"address "+r);
        a.Data(d);b.Data(d);Status(a,b,"data "+r);
    }
    static void Pcm(Chip a,Chip b,int count,int rate,bool split)
    {
        var x=new short[count];var y=new short[count];
        a.Generate(x,count,rate);
        if(!split)b.Generate(y,count,rate);
        else
        {
            int pos=0;
            while(pos<count){int n=Math.Min(count-pos,1+(pos*13%113));var chunk=new short[n];b.Generate(chunk,n,rate);Array.Copy(chunk,0,y,pos,n);pos+=n;}
        }
        for(int i=0;i<count;i++)
        {
            Check(x[i]==y[i],"PCM sample "+samples+" rate "+rate+" offset "+i+": "+x[i]+" != "+y[i]);
            if(x[i]!=0)nonzero++;
            unchecked{hash^=(ushort)x[i];hash*=1099511628211UL;}samples++;
        }
        Status(a,b,"after "+count+" samples");
    }
    static void Tone(Chip a,Chip b,int algorithm,int variant)
    {
        for(int channel=0;channel<3;channel++)
        {
            foreach(int slot in new[]{0,4,8,12})
            {
                Both(a,b,0x30+slot+channel,((variant&7)<<4)|(1+slot/4));
                Both(a,b,0x40+slot+channel,0x10+(slot*2));
                Both(a,b,0x50+slot+channel,((variant&3)<<6)|31);
                Both(a,b,0x60+slot+channel,4+(variant&7));
                Both(a,b,0x70+slot+channel,2);
                Both(a,b,0x80+slot+channel,0x27);
                Both(a,b,0x90+slot+channel,(variant&1)!=0?8+(variant&7):0);
            }
            Both(a,b,0xA4+channel,0x22+channel);
            Both(a,b,0xA0+channel,0x69+channel*17);
            Both(a,b,0xB0+channel,((variant&7)<<3)|algorithm);
            Both(a,b,0x28,0xF0|channel);
        }
        // Exercise discarded SSG at the same time, including I/O and envelope.
        for(int r=0;r<16;r++)Both(a,b,r,(r*29+variant*19)&255);
    }
    static void Differential(string baseline,string candidate)
    {
        foreach(int rate in new[]{22050,44100,48000,96000})
        foreach(uint clock in new uint[]{2000000,3500000,4000000,8000000})
        for(int algorithm=0;algorithm<8;algorithm++)
        using(var a=new Chip(baseline))using(var b=new Chip(candidate))
        {
            a.Clock(clock);b.Clock(clock);Tone(a,b,algorithm,algorithm);
            foreach(int prescale in new[]{0x2D,0x2E,0x2F,0x2E,0x2D})
            {
                a.Address(prescale);b.Address(prescale);Status(a,b,"prescale");
                Both(a,b,0x24,255);Both(a,b,0x25,3);Both(a,b,0x26,254);
                Both(a,b,0x27,algorithm%2==0?15:0x8F); // Timer A/B and CSM.
                Pcm(a,b,1,rate,true);Pcm(a,b,73,rate,true);Pcm(a,b,2049,rate,true);
                Both(a,b,0x27,0x30);Pcm(a,b,137,rate,false);
                // Change oscillator with live voices and pending deadlines.
                uint other=clock==4000000?3500000U:4000000U;
                a.Clock(other);b.Clock(other);Pcm(a,b,1009,rate,true);
                a.Clock(clock);b.Clock(clock);
            }
            for(int channel=0;channel<3;channel++)Both(a,b,0x28,channel);
            Pcm(a,b,rate/3,rate,true); // release tails must not freeze
            a.Reset();b.Reset();Status(a,b,"reset");Pcm(a,b,131,rate,true);
            Tone(a,b,(algorithm+3)%8,7-algorithm);Pcm(a,b,4001,rate,true);
        }
        Check(nonzero>100000,"Probe failed to produce substantial FM audio");
        Console.WriteLine("DIFFERENTIAL PASS samples={0} nonzero={1} assertions={2} hash={3:X16}",samples,nonzero,checks,hash);
    }
    static void Fuzz(string baseline,string candidate)
    {
        var random=new Random(0x2203);
        using(var a=new Chip(baseline))using(var b=new Chip(candidate))
        {
            Tone(a,b,7,3);
            for(int i=0;i<20000;i++)
            {
                switch(random.Next(8))
                {
                    case 0: a.Reset();b.Reset();Tone(a,b,random.Next(8),random.Next(8));break;
                    case 1: uint hz=(uint)new[]{2000000,3500000,4000000,8000000}[random.Next(4)];a.Clock(hz);b.Clock(hz);break;
                    case 2: int p=0x2D+random.Next(3);a.Address(p);b.Address(p);break;
                    case 3: Both(a,b,random.Next(16),random.Next(256));break;
                    default: Both(a,b,random.Next(256),random.Next(256));break;
                }
                Pcm(a,b,random.Next(1,161),new[]{22050,44100,48000,96000}[random.Next(4)],true);
            }
        }
        Console.WriteLine("FUZZ PASS total_samples={0} nonzero={1} assertions={2} hash={3:X16}",samples,nonzero,checks,hash);
    }
    static void Benchmark(string baseline,string candidate)
    {
        // Only run while the parent has reserved exclusive benchmark time.
        foreach(bool active in new[]{false,true})
        {
            var elapsed=new double[2,7];
            for(int round=-1;round<7;round++)for(int order=0;order<2;order++)
            {
                int which=(order+Math.Max(0,round))&1;
                using(var c=new Chip(which==0?baseline:candidate))
                {
                    if(active)Tone(c,c,5,6);
                    var data=new short[882];
                    for(int i=0;i<100;i++)c.Generate(data,882,44100);
                    var watch=Stopwatch.StartNew();
                    for(int i=0;i<6000;i++)c.Generate(data,882,44100);
                    watch.Stop();if(round>=0)elapsed[which,round]=watch.Elapsed.TotalMilliseconds;
                }
            }
            double[] x=new double[7],y=new double[7];for(int i=0;i<7;i++){x[i]=elapsed[0,i];y[i]=elapsed[1,i];}
            Console.WriteLine("BENCH active={0} baseline_ms={1} candidate_ms={2}",active,String.Join(";",Array.ConvertAll(x,v=>v.ToString("F3",System.Globalization.CultureInfo.InvariantCulture))),String.Join(";",Array.ConvertAll(y,v=>v.ToString("F3",System.Globalization.CultureInfo.InvariantCulture))));
            Array.Sort(x);Array.Sort(y);Console.WriteLine("BENCH MEDIAN active={0} baseline={1:F3} candidate={2:F3} change_pct={3:F2}",active,x[3],y[3],100*(y[3]/x[3]-1));
        }
    }
    static int Main(string[] args)
    {
        try
        {
            if(IntPtr.Size!=4)throw new Exception("Probe must be x86");
            if(args.Length<2)throw new Exception("Usage: NativeSsgProbe baseline.dll candidate.dll [--benchmark]");
            if(args.Length>2&&args[2]=="--benchmark")Benchmark(args[0],args[1]);
            else{Differential(args[0],args[1]);Fuzz(args[0],args[1]);}
            return 0;
        }
        catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
}
