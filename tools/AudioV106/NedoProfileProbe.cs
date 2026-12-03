using System;
using System.IO;
using System.Xml;
using System.Drawing;
using System.Reflection;
using System.Reflection.Emit;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Hardware.General;
using ZXMAK2.Hardware.Circuits.SecureDigital;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;

// Runs the original VM ROM, NedoOS SD boot and unmodified player.
// Host keys are supplied to the emulated keyboard, not a Windows UI.
internal static class ProfileNedoProbe
{
    private sealed class Keys : IKeyboardState
    {
        public Key? Held;
        public bool this[Key key] { get { return Held == key; } }
    }
    private static Spectrum spec;
    private static KeyboardDevice keyboard;
    private static Keys keys = new Keys();
    private static UlaPentEvo ula;
    private static MemoryPentEvo memory;
    private static CmosPentEvo cmos;
    private static StreamWriter trace;
    private static int rows;
    private static int audioPeak;
    private static string phase = "boot";
    private static bool noTrace;
    private static bool hashIo;
    private static bool frozenInputs;
    private static ulong ioHash, ioCount;
    private static readonly BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool GetThreadTimes(IntPtr thread, out long created,
        out long exited, out long kernel, out long user);
    private static long ThreadCpuTicks()
    {
        long created, exited, kernel, user;
        return GetThreadTimes(GetCurrentThread(), out created, out exited,
            out kernel, out user) ? kernel + user : -1;
    }
    private static double Percentile(long[] values, double percentile)
    {
        var sorted=(long[])values.Clone(); Array.Sort(sorted);
        return sorted[Math.Min(sorted.Length-1,(int)Math.Ceiling(sorted.Length*percentile)-1)]*1000.0/Stopwatch.Frequency;
    }
    private static void PrintAudioProperties(object device)
    {
        var type=device.GetType();
        foreach(string name in new[]{"Volume","YmEnabled","SaaEnabled","GeneralSoundEnabled",
            "SoundDriveEnabled","EffectiveYmEnabled","EffectiveSaaEnabled",
            "EffectiveGeneralSoundEnabled","EffectiveSoundDriveEnabled",
            "ClockEnabled","Enabled","OutputGainPercent","AutomaticConfiguration",
            "ChipFrequency","InputClock"})
        {
            var property=type.GetProperty(name);
            if(property!=null&&property.GetIndexParameters().Length==0)
                Console.Write(" "+name+"="+property.GetValue(device,null));
        }
        Console.WriteLine();
    }
    private static void PrintDeviceState()
    {
        foreach(var device in spec.BusManager.FindDevices<ZXMAK2.Engine.Entities.BusDeviceBase>())
        {
            var type=device.GetType();
            Console.Write("DEVICE "+type.FullName);
            PrintAudioProperties(device);
        }
        var sources=spec.BusManager.FindDevices<ISoundRenderer>().Concat(
            spec.BusManager.FindDevices<IAdditionalSoundRenderers>().SelectMany(x=>x.SoundRenderers)).ToArray();
        for(int i=0;i<sources.Length;i++) {
            Console.Write("RENDERER "+i+" "+sources[i].GetType().FullName);
            PrintAudioProperties(sources[i]);
        }
    }

    private static void WriteWavHeader(BinaryWriter output,int rate,int samples)
    {
        output.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); output.Write(36+samples*4);
        output.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); output.Write(16);
        output.Write((short)1); output.Write((short)2); output.Write(rate); output.Write(rate*4);
        output.Write((short)4); output.Write((short)16);
        output.Write(System.Text.Encoding.ASCII.GetBytes("data")); output.Write(samples*4);
    }
    private static void CaptureAudio(string output,string name,int count)
    {
        var bm=spec.BusManager;
        var sources=bm.FindDevices<ISoundRenderer>()
            .Concat(bm.FindDevices<IAdditionalSoundRenderers>().SelectMany(x=>x.SoundRenderers)).ToArray();
        var writers=new BinaryWriter[sources.Length+1]; var sums=new double[writers.Length];
        var squares=new double[writers.Length]; var peaks=new int[writers.Length];
        int rate=bm.SoundFrame.SampleRate, samples=rate/50;
        ioHash=14695981039346656037UL; ioCount=0;
        try {
            for(int i=0;i<writers.Length;i++) {
                string label=i==sources.Length ? "mixed" : i+"-"+sources[i].GetType().Name;
                writers[i]=new BinaryWriter(File.Create(Path.Combine(output,name+"-"+label+".wav")));
                WriteWavHeader(writers[i],rate,count*samples);
            }
            for(int frame=0;frame<count;frame++) {
                keyboard.KeyboardState=keys; if(cmos!=null)cmos.KeyboardState=keys;
                spec.ExecuteFrame();
                for(int i=0;i<writers.Length;i++) {
                    var buffer=i==sources.Length ? bm.SoundFrame.GetBuffer() : sources[i].AudioBuffer;
                    if(buffer.Length!=samples) throw new Exception("Unexpected PCM length");
                    foreach(uint packed in buffer) {
                        writers[i].Write(packed); int l=(short)packed,r=(short)(packed>>16);
                        sums[i]+=l+r; squares[i]+=(double)l*l+(double)r*r;
                        peaks[i]=Math.Max(peaks[i],Math.Max(Math.Abs(l),Math.Abs(r)));
                    }
                }
            }
            for(int i=0;i<writers.Length;i++) {
                double mean=sums[i]/(count*(double)samples*2), square=squares[i]/(count*(double)samples*2);
                Console.WriteLine("CAPTURE {0} source={1} rate={2} frames={3} mean={4:F3} RMS={5:F3} ACrms={6:F3} peak={7}",
                    name,i==sources.Length ? "mixed" : i+"-"+sources[i].GetType().Name,rate,count,mean,
                    Math.Sqrt(square),Math.Sqrt(Math.Max(0,square-mean*mean)),peaks[i]);
            }
            if(hashIo) Console.WriteLine("IOHASH count={0} hash={1:X16} tact={2} PC={3:X4}",
                ioCount,ioHash,spec.CPU.Tact,spec.CPU.regs.PC);
        } finally {foreach(var writer in writers) if(writer!=null) writer.Dispose();}
    }

    private static void Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            keyboard.KeyboardState = keys; if (cmos != null) cmos.KeyboardState = keys; spec.ExecuteFrame();
            var board = spec.BusManager.FindDevice<ZxmMoonSoundDevice>();
            if (board != null) foreach (uint s in board.AudioBuffer)
            { audioPeak = Math.Max(audioPeak, Math.Max(Math.Abs((int)(short)s), Math.Abs((int)(short)(s >> 16)))); }
        }
    }
    private static void Press(Key key)
    {
        keys.Held = key; Frames(8); keys.Held = null; Frames(8);
    }
    private static void Command(string command)
    {
        foreach (char c in command)
        {
            Key key;
            if (c == ' ') key = Key.Space;
            else if (c == '.') key = Key.Period;
            else if (c == '/') key = Key.Slash;
            else if (c == '-') key = Key.Minus;
            else if (char.IsDigit(c)) key = (Key)Enum.Parse(typeof(Key), "D" + c);
            else key = (Key)Enum.Parse(typeof(Key), char.ToUpperInvariant(c).ToString());
            Press(key);
        }
        Press(Key.Return);
    }
    private static void Screen(string path)
    {
        ula.ForceRedrawFrame(); var video = ula.VideoData;
        using (var image = new Bitmap(video.Size.Width, video.Size.Height))
        {
            for (int y = 0; y < image.Height; y++) for (int x = 0; x < image.Width; x++)
                image.SetPixel(x, y, Color.FromArgb(video.Buffer[y * image.Width + x]));
            image.Save(path);
        }
        Console.WriteLine("SCREEN {0} PC={1:X4} DOSEN={2} CPM={3} clock={4} moonPeak={5}", path, spec.CPU.regs.PC, memory.DOSEN, memory.CPM, memory.CpuClockMultiplier, audioPeak);
        trace.Flush();
    }
    private static bool Target(ushort p)
    { int b = p & 255; return (b >= 0xC2 && b <= 0xC7) || b == 0x7E || b == 0x7F; }
    private static void HashIo(bool write,ushort port,byte value,bool handled)
    {
        unchecked {
            ioHash=(ioHash^(write?1UL:0UL))*1099511628211UL;
            ioHash=(ioHash^port)*1099511628211UL;
            ioHash=(ioHash^value)*1099511628211UL;
            ioHash=(ioHash^(handled?1UL:0UL))*1099511628211UL;
            ioHash=(ioHash^(ulong)spec.CPU.Tact)*1099511628211UL;
            ioHash=(ioHash^spec.CPU.regs.PC)*1099511628211UL;
            ioCount++;
        }
    }
    private static void InstallIoHash()
    {
        var events=((IBusManager)spec.BusManager).Events;
        var reads=(BusReadIoProc[])events.GetType().GetField("m_mapReadPort",flags).GetValue(events);
        var writes=(BusWriteIoProc[])events.GetType().GetField("m_mapWritePort",flags).GetValue(events);
        for(int i=0;i<65536;i++) {
            var read=reads[i]; var write=writes[i];
            if(read!=null) reads[i]=delegate(ushort p,ref byte v,ref bool h){read(p,ref v,ref h);HashIo(false,p,v,h);};
            if(write!=null) writes[i]=delegate(ushort p,byte v,ref bool h){write(p,v,ref h);HashIo(true,p,v,h);};
        }
    }

    // Optional validation fixture: remove host wall-clock input while calling
    // the real CMOS callback for its remaining behavior. Guest code is untouched.
    // This is NOT installed in production and is not used in normal timings.
    private static void FreezeRtcInput()
    {
        if(cmos==null)return;
        var events=((IBusManager)spec.BusManager).Events;
        var reads=(BusReadIoProc[])events.GetType().GetField("m_mapReadPort",flags).GetValue(events);
        var addrField=typeof(CmosPentEvo).GetField("addr",flags);
        // Read the private byte without FieldInfo.GetValue boxing on every
        // keyboard poll. This changes the fixture, NOT production RTC logic.
        var getter=new DynamicMethod("FixtureReadCmosAddress",typeof(byte),
            new[]{typeof(CmosPentEvo)},typeof(CmosPentEvo),true);
        var il=getter.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Ldfld,addrField);il.Emit(OpCodes.Ret);
        var readAddress=(Func<CmosPentEvo,byte>)getter.CreateDelegate(typeof(Func<CmosPentEvo,byte>));
        var cache=new Dictionary<BusReadIoProc,BusReadIoProc>();
        for(int i=0;i<reads.Length;i++) {
            var old=reads[i];if(old==null)continue;
            BusReadIoProc replacement;
            if(!cache.TryGetValue(old,out replacement)) {
                foreach(BusReadIoProc callback in old.GetInvocationList()) {
                    BusReadIoProc original=callback;
                    if(original.Target!=cmos||original.Method.Name!="RdPortF7") {replacement+=original;continue;}
                    replacement+=delegate(ushort p,ref byte v,ref bool h) {
                        original(p,ref v,ref h);
                        bool shadow=cmos.SHADOW;
                        if((shadow?(p&0x0100)!=0:(p&0x0100)==0)||!(shadow||memory.CMOSEN)||(p&0x4000)!=0)return;
                        byte index=readAddress(cmos);
                        switch(index) {
                            case 0x00: v=0x00;break;
                            case 0x02: v=0x00;break;
                            case 0x04: v=0x12;break;
                            case 0x06: v=0x05;break;
                            case 0x07: v=0x13;break;
                            case 0x08: v=0x11;break;
                            case 0x09: v=0x26;break;
                            case 0x0C: v=0x0C;break;
                        }
                    };
                }
                cache.Add(old,replacement);
            }
            reads[i]=replacement;
        }
        Console.WriteLine("FIXTURE: RTC input frozen to 2026-11-13 12:00:00 with no update flag; other CMOS behavior unchanged.");
    }
    private static void Record(string op, ushort p, byte value, bool before, bool after, ZxmMoonSoundDevice board)
    {
        if (rows++ >= 1500) return;
        var gate = typeof(ZxmMoonSoundDevice).GetMethod("AreExpansionPortsAvailable", flags);
        bool available = gate != null ? (bool)gate.Invoke(board, new object[] { p }) :
            (bool)typeof(ZxmMoonSoundDevice).GetProperty("AreExpansionPortsAvailable", flags).GetValue(board, null);
        trace.WriteLine("{0},{1},{2:X4},{3:X4},{4},{5},{6},{7},{8:X2},{9},{10}", phase, op, p,
            spec.CPU.regs.PC, memory.DOSEN, available, before, after, value, !available ? "GATE" : "", memory.CpuClockMultiplier);
    }
    private static void TracePorts()
    {
        var events = ((IBusManager)spec.BusManager).Events;
        var reads = (BusReadIoProc[])events.GetType().GetField("m_mapReadPort", flags).GetValue(events);
        var writes = (BusWriteIoProc[])events.GetType().GetField("m_mapWritePort", flags).GetValue(events);
        for (int i = 0; i < 65536; i++)
        {
            if (!Target((ushort)i) && i != 0x0CBE) continue;
            var originalRead = reads[i]; var originalWrite = writes[i];
            if (originalRead != null) reads[i] = delegate(ushort p, ref byte v, ref bool h)
            {
                foreach (BusReadIoProc handler in originalRead.GetInvocationList())
                {
                    bool was = h; handler(p, ref v, ref h);
                    var board = handler.Target as ZxmMoonSoundDevice;
                    if (board != null) Record("R", p, v, was, h, board);
                    else if (p == 0x0CBE && handler.Target == memory)
                        trace.WriteLine("{0},R,{1:X4},{2:X4},{3},n/a,{4},{5},{6:X2},,{7}", phase,
                            p, spec.CPU.regs.PC, memory.DOSEN, was, h, v, memory.CpuClockMultiplier);
                }
            };
            if (originalWrite != null) writes[i] = delegate(ushort p, byte v, ref bool h)
            {
                foreach (BusWriteIoProc handler in originalWrite.GetInvocationList())
                {
                    bool was = h; handler(p, v, ref h);
                    var board = handler.Target as ZxmMoonSoundDevice;
                    if (board != null) Record("W", p, v, was, h, board);
                }
            };
        }
    }

    // Research harness only. Reflection wrappers preserve original callback order.
    // Sampling estimates are inclusive subsets, not additive CPU attribution.
    // Plain and sampled runs start at identical guest state in separate processes.
    private sealed class Cost
    {
        public string Name;
        public long Calls, Samples, Ticks;
        public uint State = 0xA341316C;
        public bool Sample(int mask)
        {
            Calls++;
            // Deterministic pseudo-random selector avoids periodic aliasing
            // against the guest instruction/port patterns.
            unchecked { State ^= State << 13; State ^= State >> 17; State ^= State << 5; }
            return (State & (uint)mask) == 0;
        }
    }
    private sealed class HookSet : IDisposable
    {
        private readonly List<Action> undo = new List<Action>();
        public readonly List<Cost> Costs = new List<Cost>();
        private readonly object events;
        private delegate void Complete(ushort a, CpuMemoryAccess access, ref byte value);
        public HookSet(bool sample)
        {
            events = ((IBusManager)spec.BusManager).Events;
            if (!sample) return;
            HookChain("m_beginFrame",0);
            HookChain("m_endFrame",0);
            HookChain("m_preCycle",1023);
            HookAction("SyncCpuClock",1023);
            HookAction("InvalidateMemoryBuffer",1023);
            var pf=events.GetType().GetField("ApplyPortTiming",flags);
            var port=(Action<ushort>)pf.GetValue(events);
            if(port!=null) {
                var c=New("ApplyPortTiming");
                Action<ushort> wrap=delegate(ushort a) {
                    if(!c.Sample(63)){port(a);return;}
                    long start=Stopwatch.GetTimestamp();port(a);c.Ticks+=Stopwatch.GetTimestamp()-start;c.Samples++;
                };
                pf.SetValue(events,wrap);undo.Add(delegate{pf.SetValue(events,port);});
            }
            var mf=events.GetType().GetField("CompleteMemoryAccess",flags);
            var memory=(Delegate)mf.GetValue(events);
            if(memory!=null) {
                var original=(Complete)Delegate.CreateDelegate(typeof(Complete),memory.Target,memory.Method);
                var c=New("CompleteMemoryAccess");
                Complete wrap=delegate(ushort a,CpuMemoryAccess access,ref byte v) {
                    if(!c.Sample(1023)){original(a,access,ref v);return;}
                    long start=Stopwatch.GetTimestamp();original(a,access,ref v);c.Ticks+=Stopwatch.GetTimestamp()-start;c.Samples++;
                };
                mf.SetValue(events,Delegate.CreateDelegate(mf.FieldType,wrap.Target,wrap.Method));
                undo.Add(delegate{mf.SetValue(events,memory);});
            }
            var wf=events.GetType().GetField("m_mapWritePort",flags);
            var oldWrites=(BusWriteIoProc[])wf.GetValue(events);
            var writes=(BusWriteIoProc[])oldWrites.Clone();
            var cache=new Dictionary<BusWriteIoProc,BusWriteIoProc>();
            var metrics=new Dictionary<string,Cost>();
            for(int i=0;i<writes.Length;i++) {
                var old=writes[i];if(old==null)continue;
                BusWriteIoProc replacement;
                if(!cache.TryGetValue(old,out replacement)) {
                    foreach(BusWriteIoProc callback in old.GetInvocationList()) {
                        BusWriteIoProc original=callback;
                        string label="WritePort:"+original.Target.GetType().Name+"."+original.Method.Name;
                        Cost c;if(!metrics.TryGetValue(label,out c)){c=New(label);metrics.Add(label,c);}
                        replacement+=delegate(ushort p,byte v,ref bool handled) {
                            if(!c.Sample(63)){original(p,v,ref handled);return;}
                            long start=Stopwatch.GetTimestamp();original(p,v,ref handled);c.Ticks+=Stopwatch.GetTimestamp()-start;c.Samples++;
                        };
                    }
                    cache.Add(old,replacement);
                }
                writes[i]=replacement;
            }
            wf.SetValue(events,writes);undo.Add(delegate{wf.SetValue(events,oldWrites);});
        }
        private Cost New(string label){var c=new Cost{Name=label};Costs.Add(c);return c;}
        private Action Wrap(Action original,string label,int mask)
        {
            var c=New(label);
            return delegate {
                if(!c.Sample(mask)){original();return;}
                long start=Stopwatch.GetTimestamp();original();c.Ticks+=Stopwatch.GetTimestamp()-start;c.Samples++;
            };
        }
        private void HookAction(string name,int mask)
        {
            var f=events.GetType().GetField(name,flags);var original=(Action)f.GetValue(events);if(original==null)return;
            f.SetValue(events,Wrap(original,name,mask));undo.Add(delegate{f.SetValue(events,original);});
        }
        private void HookChain(string name,int mask)
        {
            var f=events.GetType().GetField(name,flags);var original=(Action)f.GetValue(events);if(original==null)return;
            Action replacement=null;
            foreach(Action a in original.GetInvocationList())
                replacement+=Wrap(a,name+":"+a.Target.GetType().Name+"."+a.Method.Name,mask);
            f.SetValue(events,replacement);undo.Add(delegate{f.SetValue(events,original);});
        }
        public void Dispose(){for(int i=undo.Count-1;i>=0;i--)undo[i]();}
    }
    // Correctness-only observation of already rendered PCM. Per-channel ranges
    // distinguish active waveforms from a constant DC offset (including a
    // different constant offset in each stereo channel). Never used in perf.
    private sealed class PcmRange
    {
        public int MinL=Int32.MaxValue, MaxL=Int32.MinValue;
        public int MinR=Int32.MaxValue, MaxR=Int32.MinValue;
        public long Samples;
        public void Observe(uint sample)
        {
            int l=(short)sample, r=(short)(sample>>16);
            if(l<MinL)MinL=l;if(l>MaxL)MaxL=l;
            if(r<MinR)MinR=r;if(r>MaxR)MaxR=r;
            Samples++;
        }
        public bool Active {get{return Samples>1&&(MinL<MaxL||MinR<MaxR);}}
        public void Print(string label)
        {
            Console.WriteLine("PCM_RANGE {0} samples={1} L={2}..{3} R={4}..{5} varying={6}",
                label,Samples,MinL,MaxL,MinR,MaxR,Active);
        }
    }
    private static void RunProfile(string mode,int frames)
    {
        if(mode!="plain"&&mode!="sample"&&mode!="perf")throw new ArgumentException("profile mode must be plain, sample or perf");
        if(!noTrace)throw new ArgumentException("profiling requires no-trace");
        if(mode=="perf"&&hashIo)throw new ArgumentException("perf excludes I/O instrumentation");
        var ay=spec.BusManager.FindDevices<ZXMAK2.Hardware.General.AY8910>().FirstOrDefault();
        if(ay!=null) {
            var chip=typeof(ZXMAK2.Hardware.General.AY8910).GetField("m_chip",flags).GetValue(ay);
            var freq=chip.GetType().GetProperty("ChipFrequency").GetValue(chip,null);
            Console.WriteLine("AY type={0} frequency={1} regs={2}",ay.GetType().FullName,freq,
                string.Join(" ",Enumerable.Range(0,16).Select(x=>ay.GetReg(x).ToString("X2")).ToArray()));
        }
        Console.WriteLine("PROFILE mode={0} frames={1} clock={2} maxClock={3} sampleRate={4} ioHash={5} stopwatchFreq={6} frozenInputs={7}",
            mode,frames,memory.CpuClockMultiplier,memory.MaxCpuClockMultiplier,spec.BusManager.SoundFrame.SampleRate,hashIo,Stopwatch.Frequency,frozenInputs);
        Console.WriteLine("LIMIT: normal process priority; affinity={0}. Headless, no DirectSound/UI. perf has no PCM/IO hashing; plain/sample are correctness/profile modes. Inclusive sampled estimates are NOT additive.", Environment.GetEnvironmentVariable("ZXMAK2_BENCH_AFFINITY") ?? "default");
        PrintDeviceState();
        MeasurementCounters(false);
        ulong pcm=14695981039346656037UL;long mix=0;
        var sourceRenderers=spec.BusManager.FindDevices<ISoundRenderer>().Concat(
            spec.BusManager.FindDevices<IAdditionalSoundRenderers>().SelectMany(x=>x.SoundRenderers)).ToArray();
        var sourceHashes=Enumerable.Repeat(14695981039346656037UL,sourceRenderers.Length).ToArray();
        var sourceRanges=mode=="perf"?null:Enumerable.Range(0,sourceRenderers.Length).Select(x=>new PcmRange()).ToArray();
        var mixedRange=mode=="perf"?null:new PcmRange();
        var frameTicks=new long[frames];
        ioHash=14695981039346656037UL;ioCount=0;
        int gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2);
        using(var hooks=new HookSet(mode=="sample")) {
            var process=Process.GetCurrentProcess();
            Console.WriteLine("MEASURE_BEGIN pid={0} utc={1:O}",process.Id,DateTime.UtcNow);
            var cpuBefore=process.TotalProcessorTime;
            long threadBefore=ThreadCpuTicks();
            long allocatedBefore=AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
            var watch=Stopwatch.StartNew();
            for(int frame=0;frame<frames;frame++) {
                long frameStart=Stopwatch.GetTimestamp();
                keyboard.KeyboardState=keys;if(cmos!=null)cmos.KeyboardState=keys;
                spec.ExecuteFrame();
                long start=Stopwatch.GetTimestamp();var data=spec.BusManager.SoundFrame.GetBuffer();mix+=Stopwatch.GetTimestamp()-start;
                if(mode!="perf") unchecked {
                    foreach(uint sample in data){pcm=(pcm^sample)*1099511628211UL;mixedRange.Observe(sample);}
                    for(int s=0;s<sourceRenderers.Length;s++)
                        foreach(uint sample in sourceRenderers[s].AudioBuffer) {
                            sourceHashes[s]=(sourceHashes[s]^sample)*1099511628211UL;
                            sourceRanges[s].Observe(sample);
                        }
                }
                frameTicks[frame]=Stopwatch.GetTimestamp()-frameStart;
            }
            watch.Stop();
            long threadAfter=ThreadCpuTicks();
            long allocated=AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize-allocatedBefore;
            Console.WriteLine("MEASURE_END pid={0} utc={1:O}",process.Id,DateTime.UtcNow);
            Console.WriteLine("PROFILE_RESULT wall_ms={0:F3} process_cpu_ms={1:F3} mix_ms={2:F3} gc={3}/{4}/{5}",
                watch.Elapsed.TotalMilliseconds,(process.TotalProcessorTime-cpuBefore).TotalMilliseconds,
                mix*1000.0/Stopwatch.Frequency,GC.CollectionCount(0)-gc0,GC.CollectionCount(1)-gc1,GC.CollectionCount(2)-gc2);
            Console.WriteLine("PER_FRAME mean_ms={0:F6} p50_ms={1:F6} p95_ms={2:F6} p99_ms={3:F6} thread_cpu_ms={4:F3} allocated_bytes={5} allocated_per_frame={6:F1} max_ms={7:F6}",
                watch.Elapsed.TotalMilliseconds/frames,Percentile(frameTicks,.50),Percentile(frameTicks,.95),Percentile(frameTicks,.99),
                threadBefore<0||threadAfter<0 ? -1 : (threadAfter-threadBefore)/10000.0,allocated,allocated/(double)frames,Percentile(frameTicks,1));
            foreach(var c in hooks.Costs)
                Console.WriteLine("COST {0} calls={1} samples={2} measured_ms={3:F6} estimated_ms={4:F3}",
                    c.Name,c.Calls,c.Samples,c.Ticks*1000.0/Stopwatch.Frequency,
                    c.Samples==0?0:c.Ticks*1000.0/Stopwatch.Frequency*c.Calls/c.Samples);
        }
        MeasurementCounters(true);
        string ram;
        using(var hash=SHA256.Create()) {
            foreach(var page in memory.RamPages)hash.TransformBlock(page,0,page.Length,page,0);
            hash.TransformFinalBlock(new byte[0],0,0);ram=BitConverter.ToString(hash.Hash).Replace("-","");
        }
        var r=spec.CPU.regs;
        if(mode!="perf")for(int i=0;i<sourceRenderers.Length;i++)
            Console.WriteLine("SOURCE_PCM {0} {1} {2:X16}",i,sourceRenderers[i].GetType().FullName,sourceHashes[i]);
        else Console.WriteLine("PERF_NO_PCM_HASH: final RAM/CPU fingerprint below is outside timed loop; PCM field is not calculated.");
        Console.WriteLine("FINGERPRINT PCM={0:X16} RAM={1} Tact={2} PC={3:X4} AF={4:X4} BC={5:X4} DE={6:X4} HL={7:X4} SP={8:X4} IX={9:X4} IY={10:X4} IR={11:X4} IOCount={12} IOHash={13:X16}",
            pcm,ram,spec.CPU.Tact,r.PC,r.AF,r.BC,r.DE,r.HL,r.SP,r.IX,r.IY,r.IR,ioCount,ioHash);
        Console.WriteLine("CPU_STATE AF2={0:X4} BC2={1:X4} DE2={2:X4} HL2={3:X4} MW={4:X4} IFF1={5} IFF2={6} IM={7} HALTED={8}",
            r._AF,r._BC,r._DE,r._HL,r.MW,spec.CPU.IFF1,spec.CPU.IFF2,spec.CPU.IM,spec.CPU.HALTED);
        if(mode!="perf") {
            for(int s=0;s<sourceRenderers.Length;s++)
                sourceRanges[s].Print("source="+s+":"+sourceRenderers[s].GetType().Name);
            mixedRange.Print("mixed");
            bool sourceActive=sourceRanges.Any(x=>x.Active);
            Console.WriteLine("AUDIO_ACTIVITY sourceVarying={0} mixedVarying={1}",sourceActive,mixedRange.Active);
            if(!sourceActive||!mixedRange.Active)
                throw new Exception("Music fixture produced no varying source or mixed PCM; DC is not active audio.");
        }
    }

    // These fields exist only in the separately instrumented profile DLL.
    // No reflection or counters on the measured baseline/candidate hot path.
    private static void MeasurementCounters(bool print)
    {
        foreach(var type in typeof(MemoryPentEvo).Assembly.GetTypes())
        foreach(var f in type.GetFields(BindingFlags.Public|BindingFlags.Static)) {
            if(!f.Name.StartsWith("Perf106")||f.FieldType!=typeof(long[]))continue;
            var counts=(long[])f.GetValue(null);
            if(print)Console.WriteLine("COUNTERS {0} {1}",f.Name,string.Join(",",counts.Select(x=>x.ToString()).ToArray()));
            else Array.Clear(counts,0,counts.Length);
        }
        foreach(var f in memory.GetType().GetFields(BindingFlags.Public|BindingFlags.Static))
        {
            if(!f.Name.StartsWith("Perf105")||f.FieldType!=typeof(long[]))continue;
            var counts=(long[])f.GetValue(null);
            if(print)Console.WriteLine("COUNTERS {0} {1}",f.Name,string.Join(",",counts.Select(x=>x.ToString()).ToArray()));
            else Array.Clear(counts,0,counts.Length);
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            AppDomain.MonitoringIsEnabled = true;
            string affinity = Environment.GetEnvironmentVariable("ZXMAK2_BENCH_AFFINITY");
            if (!String.IsNullOrEmpty(affinity)) {
                long mask = Int64.Parse(affinity, CultureInfo.InvariantCulture);
                if (mask <= 0 || mask > Int32.MaxValue) throw new ArgumentException("Invalid x86 benchmark affinity mask");
                Process.GetCurrentProcess().ProcessorAffinity = new IntPtr(mask);
            }
            string output = args[2]; Directory.CreateDirectory(output);
            spec = new Spectrum(); spec.BusManager.Init(spec, true);
            var config = new XmlDocument(); config.Load(args[0]);
            var sd = config.SelectSingleNode("//Device[contains(@type,'ZsdPentEvo')]");
            sd.Attributes["sdPath"].Value = args[1];
            if (Array.IndexOf(args, "board:OmniSound") >= 0)
            {
                config.SelectSingleNode("//Device[contains(@type,'UlaPentEvo')]")
                    .Attributes["zxBusSlot1Device"].Value = "OmniSound";
                // Mirror the UI's board transition, not an invalid XML mix:
                // Omni owns YM; an explicit internal AY/TSFM node must go too.
                ((XmlElement)config.SelectSingleNode("//Device[contains(@type,'UlaPentEvo')]"))
                    .SetAttribute("internalSound", "None");
                foreach (XmlNode internalMusic in config.SelectNodes("//Device[contains(@type,'TurboSoundFmPro') or contains(@type,'AYCHRV') or contains(@type,'AY8910')]"))
                    internalMusic.ParentNode.RemoveChild(internalMusic);
                config.SelectSingleNode("//Device[contains(@type,'ZxmMoonSoundDevice')]")
                    .Attributes["type"].Value = typeof(ZxOmniSoundDevice).AssemblyQualifiedName;
            }
            spec.BusManager.LoadConfigXml(config.SelectSingleNode("//Bus"));
            memory = spec.BusManager.FindDevice<MemoryPentEvo>();
            ula = spec.BusManager.FindDevice<UlaPentEvo>();
            keyboard = spec.BusManager.FindDevice<KeyboardDevice>();
            cmos = spec.BusManager.FindDevice<CmosPentEvo>();
            // Sandbox avoids opening the original profile media. Mount only
            // our copied SD explicitly; guest firmware remains unchanged.
            if (File.Exists(args[1]))
                spec.BusManager.FindDevice<ZsdPentEvo>().MountCard(Path.GetFullPath(args[1]));
            else
                spec.BusManager.FindDevice<ZsdPentEvo>().MountHostFolder(Path.GetFullPath(args[1]));
            trace = new StreamWriter(Path.Combine(output, "ports.csv"));
            trace.WriteLine("phase,op,port,PC,DOSEN,available,handled_before,handled_after,value,rejected,clock");
            noTrace = Array.IndexOf(args, "no-trace") >= 0;
            hashIo = Array.IndexOf(args, "iohash") >= 0;
            frozenInputs = Array.IndexOf(args, "frozen-inputs") >= 0;
            if(frozenInputs) FreezeRtcInput();
            if(hashIo) InstallIoHash();
            if (!noTrace) TracePorts(); foreach (byte[] page in memory.RamPages) Array.Clear(page, 0, page.Length);
            spec.DebugReset(); spec.CPU.Tact = 0; Frames(180); Screen(Path.Combine(output, "00-ers.png"));
            for (int i = 3; i < args.Length; i++)
            {
                phase = args[i]; rows = 0; audioPeak = 0;
                if (phase.StartsWith("board:")) continue;
                if (phase == "no-trace") continue;
                if (phase == "iohash") continue;
                if (phase == "frozen-inputs") continue;
                if (phase.StartsWith("key:")) Press((Key)Enum.Parse(typeof(Key), phase.Substring(4)));
                else if (phase.StartsWith("keys:"))
                {
                    var sequence = phase.Split(':');
                    for (int k = 0; k < int.Parse(sequence[2]); k++)
                        Press((Key)Enum.Parse(typeof(Key), sequence[1]));
                }
                else if (phase.StartsWith("wait:")) Frames(int.Parse(phase.Substring(5)));
                else if (phase.StartsWith("clock:"))
                {
                    int rate = int.Parse(phase.Substring(6));
                    var mode = memory.GetType().GetField("m_pFF77", flags);
                    mode.SetValue(memory, ((int)mode.GetValue(memory) & ~8) | (rate == 4 ? 8 : 0));
                    memory.TURBO = rate == 1; memory.LatchClockAtRefresh();
                }
                else if (phase.StartsWith("disk:"))
                    typeof(FddController).GetMethod("MountFloppy", flags).Invoke(
                        spec.BusManager.FindDevice<FddPentEvo>(),
                        new object[] { 0, Path.GetFullPath(phase.Substring(5)), true });
                else if (phase.StartsWith("audio:"))
                {
                    var capture=phase.Split(':'); CaptureAudio(output,capture[1],int.Parse(capture[2]));
                }
                else if (phase.StartsWith("profile:"))
                {
                    var parts = phase.Split(':');
                    RunProfile(parts[1], int.Parse(parts[2]));
                }
                else if (phase.StartsWith("bench:"))
                {
                    // Genuine OS/player state, measured WITHOUT trace wrappers
                    // or per-sample peak telemetry. No output algorithm changes.
                    if (!noTrace) throw new Exception("Use no-trace for real workload benchmark");
                    if (hashIo) throw new Exception("Do not benchmark instrumented I/O");
                    Process.GetCurrentProcess().ProcessorAffinity = new IntPtr(1);
                    Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High;
                    int count = int.Parse(phase.Substring(6));
                    for (int round=-1;round<3;round++) {
                        var watch = Stopwatch.StartNew();
                        for(int frame=0;frame<(round<0?50:count);frame++) {
                            keyboard.KeyboardState=keys; if(cmos!=null)cmos.KeyboardState=keys;
                            spec.ExecuteFrame();spec.BusManager.SoundFrame.GetBuffer();
                        }
                        watch.Stop();
                        if(round>=0) Console.WriteLine("REAL NedoOS/player round={0} frames={1} time={2}ms clock={3}",
                            round,count,watch.ElapsedMilliseconds,memory.CpuClockMultiplier);
                    }
                    int peak=0; ulong hash=14695981039346656037UL;
                    foreach(uint sample in spec.BusManager.SoundFrame.GetBuffer()) {
                        peak=Math.Max(peak,Math.Max(Math.Abs((int)(short)sample),Math.Abs((int)(short)(sample>>16))));
                        unchecked {hash=(hash^sample)*1099511628211UL;}
                    }
                    Console.WriteLine("REAL PCM peak={0} hash={1:X16}",peak,hash);
                }
                else if (phase == "cold")
                {
                    foreach (byte[] page in memory.RamPages) Array.Clear(page, 0, page.Length);
                    spec.DebugReset(); spec.CPU.Tact = 0;
                }
                else Command(phase);
                Frames(120); Screen(Path.Combine(output, i.ToString("D2") + ".png"));
            }
            trace.Dispose();
            // This harness uses disposable copied media, never user sources.
            var imageSession = (SdCard)typeof(ZsdPentEvo).GetField("card", flags)
                .GetValue(spec.BusManager.FindDevice<ZsdPentEvo>());
            if (imageSession.ImageSessionStream != null) imageSession.ImageSessionStream.DiscardChanges();
            spec.BusManager.Disconnect(); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}


