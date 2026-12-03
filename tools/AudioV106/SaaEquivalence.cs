using System;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;

// Standalone x86 test: never loads or writes user media or configuration.
// Black-box equivalence is a finite test, not proof of hidden-state identity.
class SaaEquivalence
{
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32",CharSet=CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr dll,string name);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr dll);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Create();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void One(IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void Param(IntPtr s,uint v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void ByteParam(IntPtr s,byte v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void Generate(IntPtr s,[Out]byte[] pcm,uint n);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate ulong StateHash(IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate ulong Value(int index);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Label(int index);
    sealed class Api : IDisposable
    {
        IntPtr dll;
        public IntPtr chip;
        public One Clear,Destroy;
        public Param Parameters,Rate,Clock,Oversample,Mask;
        public ByteParam Address,Data;
        public Generate Render;
        public StateHash State;
        public Value StateValue;public Label StateLabel;
        T Bind<T>(string name) where T:class {
            var p=GetProcAddress(dll,name);if(p==IntPtr.Zero)throw new Exception("Missing "+name);
            return Marshal.GetDelegateForFunctionPointer(p,typeof(T)) as T;
        }
        public Api(string path) {
            dll=LoadLibraryW(Path.GetFullPath(path));if(dll==IntPtr.Zero)throw new Exception("Load error "+Marshal.GetLastWin32Error());
            Clear=Bind<One>("SAASNDClear"); Destroy=Bind<One>("deleteSAASND");
            Parameters=Bind<Param>("SAASNDSetSoundParameters");Rate=Bind<Param>("SAASNDSetSampleRate");
            Clock=Bind<Param>("SAASNDSetClockRate");Oversample=Bind<Param>("SAASNDSetOversample");
            Mask=Bind<Param>("SAASNDSetOutputMixerBitmask");
            Address=Bind<ByteParam>("SAASNDWriteAddress");Data=Bind<ByteParam>("SAASNDWriteData");
            Render=Bind<Generate>("SAASNDGenerateMany");chip=Bind<Create>("newSAASND")();
            foreach(var name in new[]{"ReduxSaaState","ReduxSaaState@4","_ReduxSaaState@4"})
                if(GetProcAddress(dll,name)!=IntPtr.Zero){State=Bind<StateHash>(name);break;}
            if(State!=null){StateValue=Bind<Value>("ReduxSaaValue@4");StateLabel=Bind<Label>("ReduxSaaLabel@4");}
            if(chip==IntPtr.Zero)throw new Exception("Create failed");
            Parameters(chip,0x3f);Clock(chip,8000000);Rate(chip,44100);Oversample(chip,6);Clear(chip);
        }
        public void Write(byte reg,byte data){Address(chip,reg);Data(chip,data);}
        public void Dispose(){if(chip!=IntPtr.Zero)Destroy(chip);if(dll!=IntPtr.Zero)FreeLibrary(dll);chip=dll=IntPtr.Zero;}
    }
    static int Main(string[] args)
    {
        try {
            if(args.Length<2||args.Length>3)throw new Exception("baseline.dll candidate.dll [state|extended|state-extended|cost]");
            if(args.Length==3 && args[2]=="cost")return Cost(args[0],args[1]);
            bool audit=args.Length==3&&args[2].Contains("state");
            bool extended=args.Length==3&&args[2].Contains("extended");
            var random=new Random(106);
            byte[] a=new byte[4096],b=new byte[4096]; long samples=0;ulong hash=14695981039346656037UL;
            using(var old=new Api(args[0]))using(var next=new Api(args[1])) {
                if(audit && (old.State==null||next.State==null))throw new Exception("State audit export missing");
                // Upstream leaves disabled envelope fields uninitialized until the
                // first enable. Initialize through real registers before inspecting
                // those fields; never compare indeterminate bytes as chip state.
                if(audit) {
                    old.Write(0x18,0x80);old.Write(0x19,0x80);old.Clear(old.chip);
                    next.Write(0x18,0x80);next.Write(0x19,0x80);next.Clear(next.chip);
                }
                for(int test=0;test<30000;test++) {
                    // deterministic tones and envelopes before fuzzing; max-frequency and
                    // unmute-after-silence states occur among all 32 register writes.
                    if(test==0)for(byte ch=0;ch<6;ch++){old.Write(ch,0xff);next.Write(ch,0xff);}
                    if(test==1){old.Write(0x14,0x3f);next.Write(0x14,0x3f);old.Write(0x1c,1);next.Write(0x1c,1);}
                    if(test%997==0){old.Clear(old.chip);next.Clear(next.chip);}
                    byte r=(byte)random.Next(32),v=(byte)random.Next(256);
                    old.Address(old.chip,r);next.Address(next.chip,r);
                    if(test%5!=0){old.Data(old.chip,v);next.Data(next.chip,v);}
                    if(test%23==0){old.Write(0x1c,1);next.Write(0x1c,1);}
                    if(test%2500==0) {
                        uint rate=new uint[]{44100,22050,48000,11025}[test/2500%4];
                        old.Rate(old.chip,rate);next.Rate(next.chip,rate);
                    }
                    if(extended && test%111==0) {
                        uint clock=new uint[]{0,8000000,4000000,16000000,8000000}[test/111%5];
                        uint over=new uint[]{6,0,1,3,5,6,7}[test/111%7];
                        old.Clock(old.chip,clock);next.Clock(next.chip,clock);
                        old.Oversample(old.chip,over);next.Oversample(next.chip,over);
                        uint mask=(uint)(test/111%64);old.Mask(old.chip,mask);next.Mask(next.chip,mask);
                        // Force maximum tone frequency and cover all envelope shapes,
                        // external clocks, sync/mute, and future audio after clock=0.
                        for(byte ch=0;ch<6;ch++){old.Write((byte)(8+ch),255);next.Write((byte)(8+ch),255);}
                        for(byte reg=16;reg<19;reg++){old.Write(reg,0x77);next.Write(reg,0x77);}
                        byte env=(byte)(0x80 | (test/111%128));
                        old.Write(24,env);next.Write(24,env);old.Write(25,env);next.Write(25,env);
                        byte sync=(byte)(test/111%4);old.Write(28,sync);next.Write(28,sync);
                    }
                    uint n=(uint)(test%5==0?882:random.Next(0,65));
                    old.Render(old.chip,a,n);
                    if(extended) {
                        // Same events, different partition of every render call.
                        byte[] part=new byte[4096];uint offset=0;
                        next.Render(next.chip,part,0);
                        while(offset<n){uint size=Math.Min(n-offset,(uint)(1+random.Next(79)));next.Render(next.chip,part,size);Buffer.BlockCopy(part,0,b,(int)offset*4,(int)size*4);offset+=size;}
                    } else next.Render(next.chip,b,n);
                    if(audit && old.State(old.chip)!=next.State(next.chip)) {
                        for(int f=0;f<(int)old.StateValue(-1);f++)if(old.StateValue(f)!=next.StateValue(f))
                            Console.WriteLine("STATE_DIFF index={0} field={1} old={2} next={3}",f,Marshal.PtrToStringAnsi(old.StateLabel(f)),old.StateValue(f),next.StateValue(f));
                        throw new Exception("Hidden state differs at test="+test);
                    }
                    for(int i=0;i<n*4;i++) {
                        if(a[i]!=b[i])throw new Exception("PCM mismatch test="+test+" sample="+(samples+i/4)+" byte="+i+" old="+a[i]+" new="+b[i]);
                        unchecked {hash=(hash^a[i])*1099511628211UL;}
                    }
                    samples+=n;
                }
            }
            Console.WriteLine("PASS samples={0} hash={1:X16}; chip state compared={2}; extended clocks/oversampling/partition={3}; output-filter internal state not directly inspected",samples,hash,audit,extended);
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }

    static int Cost(string baseline,string candidate)
    {
        byte[] a=new byte[882*4],b=new byte[882*4];
        string[] labels={"low-tones","max-tones","mixed-tones","fast-noise","tone-clock-noise","envelopes","muted-running","sync"};
        using(var old=new Api(baseline))using(var next=new Api(candidate))
        for(int mode=0;mode<labels.Length;mode++) {
            foreach(var api in new[]{old,next}) {
                api.Clear(api.chip);
                for(byte ch=0;ch<6;ch++){
                    api.Write(ch,0xff);
                    api.Write((byte)(8+ch),(byte)(mode==0?0:mode==2?31*ch:255));
                }
                for(byte r=16;r<19;r++)api.Write(r,(byte)(mode==0?0:mode==2?(r-16)*0x22:0x77));
                api.Write(20,0x3f);api.Write(21,(byte)(mode>=3?0x3f:0));
                api.Write(22,(byte)(mode==4?0x33:0));
                if(mode==5){api.Write(24,0x8e);api.Write(25,0x96);}
                api.Write(28,(byte)(mode==6?0:mode==7?3:1));
            }
            long oldTicks=0,newTicks=0;
            for(int frame=0;frame<320;frame++){
                long x,y;
                if((frame&1)==0){x=Stopwatch.GetTimestamp();old.Render(old.chip,a,882);oldTicks+=frame<20?0:Stopwatch.GetTimestamp()-x;y=Stopwatch.GetTimestamp();next.Render(next.chip,b,882);newTicks+=frame<20?0:Stopwatch.GetTimestamp()-y;}
                else {y=Stopwatch.GetTimestamp();next.Render(next.chip,b,882);newTicks+=frame<20?0:Stopwatch.GetTimestamp()-y;x=Stopwatch.GetTimestamp();old.Render(old.chip,a,882);oldTicks+=frame<20?0:Stopwatch.GetTimestamp()-x;}
                for(int i=0;i<a.Length;i++)if(a[i]!=b[i])throw new Exception("Cost pattern PCM differs "+labels[mode]);
            }
            Console.WriteLine("NATIVE_PATTERN {0} baseline_ms={1:F6} candidate_ms={2:F6} reduction_percent={3:F3} exact_PCM=True",labels[mode],oldTicks*1000.0/Stopwatch.Frequency/300,newTicks*1000.0/Stopwatch.Frequency/300,100.0*(1.0-(double)newTicks/oldTicks));
        }
        Console.WriteLine("PASS native pattern cost check:44100Hz,8MHz,64x,alternating order,20warm+300measured frames/pattern. Microbenchmark,not whole emulator.");
        return 0;
    }
}
