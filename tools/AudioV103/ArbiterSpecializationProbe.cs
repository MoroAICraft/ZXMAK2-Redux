using System;
using System.IO;
using System.Reflection;
class ArbiterSpecializationProbe
{
    const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    delegate void Idle(bool go,int bandwidth);
    delegate int Step(bool go,int bandwidth,bool request);
    delegate bool Can(bool go,int bandwidth);
    static int Main(string[] args)
    {
        string dir=Path.GetFullPath(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            string p=Path.Combine(dir,new AssemblyName(e.Name).Name+".dll");
            return File.Exists(p)?Assembly.LoadFrom(p):null;
        };
        try {
            var a=Assembly.LoadFrom(Path.Combine(dir,"ZXMAK2.Hardware.dll"));
            var t=a.GetType("ZXMAK2.Hardware.Evo.MemoryPentEvo").GetNestedType("EvoDramArbiter",BindingFlags.NonPublic);
            var x=Activator.CreateInstance(t,true);var y=Activator.CreateInstance(t,true);
            var b=t.GetField("blockRemaining",F);var v=t.GetField("videoRemaining",F);var s=t.GetField("stallBlock",F);
            var step=(Step)Delegate.CreateDelegate(typeof(Step),x,t.GetMethod("Step",F));
            var can=(Can)Delegate.CreateDelegate(typeof(Can),x,t.GetMethod("CanUseCpu",F));
            var idle=(Idle)Delegate.CreateDelegate(typeof(Idle),y,t.GetMethod("StepIdle",F));
            var cpu=(Can)Delegate.CreateDelegate(typeof(Can),y,t.GetMethod("StepCpu",F));
            long count=0;
            for(int block=0;block<8;block++)for(int video=0;video<8;video++)for(int stall=0;stall<2;stall++)
            for(int gate=0;gate<2;gate++)for(int bw=0;bw<4;bw++){
                b.SetValue(x,block);v.SetValue(x,video);s.SetValue(x,stall!=0);
                b.SetValue(y,block);v.SetValue(y,video);s.SetValue(y,stall!=0);
                // Successive gates/bandwidth changes include boundaries and
                // arbitrary (not just reachable) states. Original Step is unchanged.
                for(int i=0;i<64;i++){
                    bool go=((gate+i)%3)!=0;int width=(bw+i)%4;
                    step(go,width,false);idle(go,width);
                    if(!b.GetValue(x).Equals(b.GetValue(y))||!v.GetValue(x).Equals(v.GetValue(y))||!s.GetValue(x).Equals(s.GetValue(y)))throw new Exception("Idle state differs");
                    count++;
                }
                b.SetValue(x,block);v.SetValue(x,video);s.SetValue(x,stall!=0);
                bool available=can(gate!=0,bw);
                if((step(gate!=0,bw,true)==1)!=available)throw new Exception("CPU grant differs");
                count++;
                b.SetValue(x,block);v.SetValue(x,video);s.SetValue(x,stall!=0);
                b.SetValue(y,block);v.SetValue(y,video);s.SetValue(y,stall!=0);
                for(int i=0;i<64;i++){
                    bool go=((gate+i)%3)!=0;int width=(bw+i)%4;
                    if((step(go,width,true)==1)!=cpu(go,width))throw new Exception("CPU grant differs in sequence");
                    if(!b.GetValue(x).Equals(b.GetValue(y))||!v.GetValue(x).Equals(v.GetValue(y))||!s.GetValue(x).Equals(s.GetValue(y)))throw new Exception("CPU state differs");
                    count++;
                }
            }
            Console.WriteLine("PASS {0} exact idle/CPU-grant checks; unchanged baseline Step oracle",count);
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
