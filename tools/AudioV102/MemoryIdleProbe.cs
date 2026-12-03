// Independent finite-state oracle plus exact production idle replay checks.
// Reads only isolated prototype DLLs; never launches a VM or opens media.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;

internal static class MemoryIdleProbe
{
    const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static Type memoryType, arbiterType, rasterType;
    static FieldInfo blockField, videoField, stallField, cursorField, originField, rasterField, modeField, pentField, arbiterField;
    static long checks;
    static ulong hash = 14695981039346656037UL;
    static volatile int sink;
    delegate void AdvanceProc(long masterTact);
    delegate int SkipProc(long availableCycles);
    delegate void FetchProc(long cycle, out bool go, out int bandwidth);
    delegate bool RomProc(byte[] page);
    struct State
    {
        public int Block, Video;
        public bool Stall;
        // Verbatim independent baseline transition, not candidate simplification.
        public void Step(bool go, int bandwidth)
        {
            const bool cpuRequest = false;
            int next = Block == 0 ?
                (!go ? (cpuRequest ? 1 : 2) : bandwidth == 3 ? 0 : cpuRequest ? 1 : 0) :
                Stall || Video == Block ? 0 : cpuRequest ? 1 : Video != 0 ? 0 : 2;
            int nextVideo = Video;
            if (go && Block == 0)
            {
                int max = (1 << bandwidth) & 7;
                nextVideo = cpuRequest ? max : (max - 1) & 7;
            }
            else if (next == 0 && nextVideo != 0) nextVideo--;
            if (Block == 0) Stall = go && bandwidth == 3;
            Block = Block == 0 ? (go ? 7 : 0) : Block - 1;
            Video = nextVideo;
        }
    }
    static FieldInfo Field(Type type, string name)
    {
        for (; type != null; type = type.BaseType)
        {
            FieldInfo field = type.GetField(name, F | BindingFlags.DeclaredOnly);
            if (field != null) return field;
        }
        throw new MissingFieldException(name);
    }
    static void Check(bool condition, string why)
    { checks++; if (!condition) throw new Exception(why); }
    static void Hash(long value)
    {
        unchecked { for(int i=0;i<8;i++){hash^=(byte)value;hash*=1099511628211UL;value>>=8;} }
    }
    static object Raster(int mode)
    { return rasterType.GetMethod("ForMode").Invoke(null, new object[]{mode}); }
    static State Read(object arbiter)
    {
        return new State {Block=(int)blockField.GetValue(arbiter),Video=(int)videoField.GetValue(arbiter),Stall=(bool)stallField.GetValue(arbiter)};
    }
    static void Write(object arbiter, State state)
    {blockField.SetValue(arbiter,state.Block);videoField.SetValue(arbiter,state.Video);stallField.SetValue(arbiter,state.Stall);}
    static void Same(State expected, State actual, string context)
    { Check(expected.Block==actual.Block && expected.Video==actual.Video && expected.Stall==actual.Stall, context); }
    static uint Random(ref uint s)
    {unchecked{s^=s<<13;s^=s>>17;s^=s<<5;return s;}}
    static void CheckHelper()
    {
        MethodInfo helper=arbiterType.GetMethod("AdvanceIdleBlock",F);
        if(helper==null){Console.WriteLine("HELPER absent: baseline/other prototype");return;}
        object arbiter=FormatterServices.GetUninitializedObject(arbiterType);
        var skip=(SkipProc)Delegate.CreateDelegate(typeof(SkipProc),arbiter,helper);
        long cases=0;
        for(int block=0;block<8;block++)for(int video=0;video<8;video++)for(int stall=0;stall<2;stall++)
        for(int bw=0;bw<4;bw++)for(int gate=0;gate<2;gate++)for(int available=0;available<=33;available++)
        {
            var initial=new State{Block=block,Video=video,Stall=stall!=0};
            var expected=initial;
            int count=Math.Min(block,available);
            for(int i=0;i<count;i++)expected.Step(((gate+i)&1)!=0,bw);
            Write(arbiter,initial);
            Check(skip(available)==count,"skip count");
            Same(expected,Read(arbiter),"finite-state idle transition");
            cases++;
        }
        Console.WriteLine("HELPER exhaustive-cases={0}",cases);
    }
    static void CheckReplay()
    {
        object memory=FormatterServices.GetUninitializedObject(memoryType);
        object arbiter=FormatterServices.GetUninitializedObject(arbiterType);
        arbiterField.SetValue(memory,arbiter);
        var advance=(AdvanceProc)Delegate.CreateDelegate(typeof(AdvanceProc),memory,memoryType.GetMethod("AdvanceDramIdle",F));
        var fetch=(FetchProc)Delegate.CreateDelegate(typeof(FetchProc),memory,memoryType.GetMethod("GetVideoFetch",F));
        uint rng=0xA13DE557;
        long[] origins={0,13,1L<<45,(1L<<50)+17};
        int[] lengths={0,1,2,3,7,8,9,15,16,31,100,513,1025};
        long cases=0;
        for(int raster=0;raster<4;raster++)for(int mode=0;mode<8;mode++)for(int pent=0;pent<4;pent++)
        {
            object timing=Raster(raster);rasterField.SetValue(memory,timing);
            int period=(int)timing.GetType().GetProperty("FrameCycles").GetValue(timing,null);
            modeField.SetValue(memory,mode);pentField.SetValue(memory,pent);
            for(int test=0;test<512;test++)
            {
                long origin=origins[test%origins.Length];
                // Includes negative-relative epochs, line/frame boundaries and very long monotonic times.
                long cycle=origin+(long)(Random(ref rng)%(uint)(period*3))-period;
                if(cycle<0)cycle=0;
                if(test<16)cycle=Math.Max(0,origin+period+(test-8));
                int length=lengths[test%lengths.Length];
                long master=(cycle+length)*4+(test&3);
                State expected=new State{Block=test&7,Video=(test>>3)&7,Stall=(test&64)!=0};
                Write(arbiter,expected);originField.SetValue(memory,origin);cursorField.SetValue(memory,cycle);
                long expectedCycle=cycle;
                while(expectedCycle*4+3<master)
                { bool go;int bw;fetch(expectedCycle,out go,out bw);expected.Step(go,bw);expectedCycle++; }
                advance(master);
                Same(expected,Read(arbiter),"production idle replay");
                Check((long)cursorField.GetValue(memory)==expectedCycle,"production idle cursor");
                Hash(expectedCycle);Hash(expected.Block);Hash(expected.Video);Hash(expected.Stall?1:0);
                cases++;
            }
        }
        // Exact no-work behavior and negative validation in a loop that is entered.
        Write(arbiter,new State{Block=7,Video=4,Stall=true});cursorField.SetValue(memory,100L);
        advance(0);Same(new State{Block=7,Video=4,Stall=true},Read(arbiter),"no-op behind cursor");
        Check((long)cursorField.GetValue(memory)==100,"no-op cursor");
        cursorField.SetValue(memory,-1L);
        bool caught=false;try{advance(0);}catch(ArgumentOutOfRangeException){caught=true;}
        Check(caught,"negative-cycle exception");
        Console.WriteLine("REPLAY cases={0} hash={1:X16}",cases,hash);
    }
    static void CheckRomMembership()
    {
        object memory=FormatterServices.GetUninitializedObject(memoryType);
        FieldInfo pagesField=memoryType.BaseType.GetField("m_romPages",F | BindingFlags.DeclaredOnly);
        var contains=(RomProc)Delegate.CreateDelegate(typeof(RomProc),memory,memoryType.GetMethod("IsRomPage",F));
        byte[] absent=new byte[1];
        long before=checks;
        for(int length=0;length<=65;length++)
        {
            byte[][] pages=new byte[length][];
            for(int i=0;i<length;i++)pages[i]=(i%3)==0?null:new byte[1];
            if(length>3)pages[length-1]=pages[1];
            pagesField.SetValue(memory,pages);
            Check(contains(null)==(Array.IndexOf(pages,null)>=0),"null ROM entries");
            Check(!contains(absent),"absent ROM page");
            for(int i=0;i<length;i++)
            {
                Check(contains(pages[i]),"every unrolled/tail position");
                byte[] previous=pages[i];pages[i]=new byte[1];
                Check(contains(pages[i]),"live entry replacement");
                Check(contains(previous)==(Array.IndexOf(pages,previous)>=0),"removed or duplicated page");
            }
            pagesField.SetValue(memory,new byte[][]{absent});
            Check(contains(absent),"live whole array replacement");
        }
        Console.WriteLine("ROM extra-checks={0}",checks-before);
    }
    static void Benchmark(string label)
    {
        object memory=FormatterServices.GetUninitializedObject(memoryType);
        object arbiter=FormatterServices.GetUninitializedObject(arbiterType);arbiterField.SetValue(memory,arbiter);
        rasterField.SetValue(memory,Raster(0));modeField.SetValue(memory,3);pentField.SetValue(memory,0);
        var advance=(AdvanceProc)Delegate.CreateDelegate(typeof(AdvanceProc),memory,memoryType.GetMethod("AdvanceDramIdle",F));
        byte[][] rom=new byte[32][];for(int i=0;i<rom.Length;i++)rom[i]=new byte[1];
        // MemoryPentEvo retains a legacy shadow field; the property uses its base field.
        memoryType.BaseType.GetField("m_romPages",F | BindingFlags.DeclaredOnly).SetValue(memory,rom);
        var isRom=(RomProc)Delegate.CreateDelegate(typeof(RomProc),memory,memoryType.GetMethod("IsRomPage",F));
        byte[] ram=new byte[1];
        for(int workload=0;workload<5;workload++)for(int round=0;round<5;round++)
        {
            cursorField.SetValue(memory,0L);Write(arbiter,new State());long stamp=0;int total=0;
            var timer=Stopwatch.StartNew();
            if(workload<4)
            {
                int step=new[]{0,4,12,64}[workload];
                for(int i=0;i<1000000;i++){stamp+=step;advance(stamp);}
            }
            else for(int i=0;i<3000000;i++){if(isRom((i&15)==0?rom[(i>>4)&31]:ram))total++;}
            timer.Stop();sink=total;
            Console.WriteLine(String.Format(System.Globalization.CultureInfo.InvariantCulture,
                "BENCH,{0},{1},{2},{3:F4}",label,workload,round,timer.Elapsed.TotalMilliseconds));
        }
    }
    static int Main(string[] args)
    {
        try
        {
            string directory=Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve+=delegate(object sender,ResolveEventArgs e)
            { string file=Path.Combine(directory,new AssemblyName(e.Name).Name+".dll");return File.Exists(file)?Assembly.LoadFrom(file):null; };
            var hardware=Assembly.LoadFrom(Path.Combine(directory,"ZXMAK2.Hardware.dll"));
            memoryType=hardware.GetType("ZXMAK2.Hardware.Evo.MemoryPentEvo",true);
            rasterType=hardware.GetType("ZXMAK2.Hardware.Evo.EvoRasterTiming",true);
            arbiterType=memoryType.GetNestedType("EvoDramArbiter",BindingFlags.NonPublic);
            blockField=Field(arbiterType,"blockRemaining");videoField=Field(arbiterType,"videoRemaining");stallField=Field(arbiterType,"stallBlock");
            cursorField=Field(memoryType,"m_dramNextCycle");originField=Field(memoryType,"m_dramRasterOrigin");rasterField=Field(memoryType,"m_dramRaster");
            modeField=Field(memoryType,"m_dramProfileMode");pentField=Field(memoryType,"m_dramProfilePent");arbiterField=Field(memoryType,"m_dramArbiter");
            if(args.Length>1 && args[1]=="bench")Benchmark(args.Length>2?args[2]:"unnamed");
            else {CheckHelper();CheckReplay();CheckRomMembership();Console.WriteLine("PASS checks={0}",checks);}
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
