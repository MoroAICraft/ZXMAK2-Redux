using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;

// Production SynchronizeCpuClock vs the v103 integer formula. Private isolated
// objects only; no guest media, reset shortcuts or replacement chip models.
internal static class ClockScaleProbe
{
    const BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Set(object o,string n,object v) {o.GetType().GetField(n,F).SetValue(o,v);}
    static long Get(object o,string n) {return (long)o.GetType().GetField(n,F).GetValue(o);}
    static int Main(string[] args)
    {
        try {
            string dir=Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve+=delegate(object s,ResolveEventArgs e) {
                string p=Path.Combine(dir,new AssemblyName(e.Name).Name+".dll");
                return File.Exists(p)?Assembly.LoadFrom(p):null;
            };
            var engine=Assembly.LoadFrom(Path.Combine(dir,"ZXMAK2.Engine.dll"));
            var type=engine.GetType("ZXMAK2.Engine.BusManager",true);
            var bus=FormatterServices.GetUninitializedObject(type);
            var cpu=Activator.CreateInstance(type.GetField("m_cpu",F).FieldType);
            Set(bus,"m_cpu",cpu);Set(bus,"m_cpuClockBusActive",true);
            var tact=cpu.GetType().GetField("Tact",F);
            if(tact==null)throw new Exception("CPU tact field missing");
            var invoke=(Action)Delegate.CreateDelegate(typeof(Action),bus,type.GetMethod("SynchronizeCpuClock",F));
            var shiftField=type.GetField("m_cpuClockDivisorShift",F);
            var shiftMethod=type.GetMethod("GetClockDivisorShift",BindingFlags.Static|BindingFlags.NonPublic);
            var random=new Random(104);long checks=0;
            for(int current=1;current<=16;current++)for(int maximum=current;maximum<=16;maximum++) {
                Set(bus,"m_lastCpuClockMultiplier",current);Set(bus,"m_lastMaxCpuClockMultiplier",maximum);
                if(shiftField!=null)shiftField.SetValue(bus,shiftMethod.Invoke(null,new object[]{current}));
                if(type.GetField("m_cpuClockIntegralExtra",F)!=null)
                    Set(bus,"m_cpuClockIntegralExtra",maximum%current==0?maximum/current-1:-1);
                for(int trial=0;trial<1500;trial++) {
                    long start=trial<100?0:random.Next();
                    long delta=trial<100?trial:((long)random.Next()<<16)|((uint)random.Next()&0xffff);
                    if(trial%13==0)delta=long.MaxValue/16;
                    long rem=trial%17==0?long.MaxValue:trial%19==0?long.MinValue:random.Next(current);
                    long raw=unchecked(start+delta);
                    Set(bus,"m_cpuClockBusLastTact",start);Set(bus,"m_cpuClockRemainder",rem);tact.SetValue(cpu,raw);
                    long accumulator=unchecked(rem+delta*(maximum-current));
                    long expected=unchecked(raw+accumulator/current), remainder=accumulator%current;
                    invoke();
                    if((long)tact.GetValue(cpu)!=expected||Get(bus,"m_cpuClockBusLastTact")!=expected||Get(bus,"m_cpuClockRemainder")!=remainder)
                        throw new Exception("Clock arithmetic differs: "+current+"/"+maximum+" trial="+trial);
                    checks++;
                }
            }
            Set(bus,"m_cpuClockBusLastTact",50L);tact.SetValue(cpu,49L);
            bool rejected=false;try {invoke();}catch(InvalidOperationException){rejected=true;}
            if(!rejected)throw new Exception("Backwards-clock guard lost");
            Console.WriteLine("PASS clock exact cases="+checks+"; all divisors 1..16, fractional ratios, signed overflow/fallback, backwards guard");
            return 0;
        } catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
}
