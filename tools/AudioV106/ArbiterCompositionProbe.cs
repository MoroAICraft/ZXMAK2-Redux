using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
internal static class ArbiterCompositionProbe
{
    const BindingFlags F=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    delegate void Set(object o,int state);
    delegate int Get(object o);
    delegate void Idle(bool go,int width);
    delegate bool Cpu(bool go,int width);
    delegate void Many(int cycles,byte[] table,int position,int mask,int width);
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
            var fields=new[]{t.GetField("blockRemaining",F),t.GetField("videoRemaining",F),t.GetField("stallBlock",F)};
            var sd=new DynamicMethod("Set",null,new[]{typeof(object),typeof(int)},t,true);var il=sd.GetILGenerator();
            for(int i=0;i<3;i++){
                il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Castclass,t);il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4,i*3);il.Emit(OpCodes.Shr);il.Emit(OpCodes.Ldc_I4,i==2?1:7);il.Emit(OpCodes.And);il.Emit(OpCodes.Stfld,fields[i]);
            }
            il.Emit(OpCodes.Ret);var set=(Set)sd.CreateDelegate(typeof(Set));
            var gd=new DynamicMethod("Get",typeof(int),new[]{typeof(object)},t,true);il=gd.GetILGenerator();il.Emit(OpCodes.Ldc_I4_0);
            for(int i=0;i<3;i++){
                il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Castclass,t);il.Emit(OpCodes.Ldfld,fields[i]);il.Emit(OpCodes.Ldc_I4,i*3);il.Emit(OpCodes.Shl);il.Emit(OpCodes.Or);
            }
            il.Emit(OpCodes.Ret);var get=(Get)gd.CreateDelegate(typeof(Get));
            var x=Activator.CreateInstance(t,true);var y=Activator.CreateInstance(t,true);
            var old=(Idle)Delegate.CreateDelegate(typeof(Idle),x,t.GetMethod("StepIdle",F));
            var many=(Many)Delegate.CreateDelegate(typeof(Many),y,t.GetMethod("AdvanceIdle",F));
            var cpuX=(Cpu)Delegate.CreateDelegate(typeof(Cpu),x,t.GetMethod("StepCpu",F));
            var cpuY=(Cpu)Delegate.CreateDelegate(typeof(Cpu),y,t.GetMethod("StepCpu",F));
            long checks=0;
            var table=new byte[257];var random=new Random(105);
            for(int pattern=0;pattern<10;pattern++){
                for(int j=0;j<table.Length;j++)table[j]=(byte)(pattern==0?0:pattern==1?7:pattern<5?((j%(pattern+1)==0)?7:0):random.Next(8));
                for(int width=0;width<4;width++)for(int mask=1;mask<=4;mask*=2)
                for(int state=0;state<128;state++)for(int count=0;count<=64;count++){
                    int position=(state+pattern*13)%(table.Length-64);
                    set(x,state);set(y,state);
                    for(int j=0;j<count;j++)old((table[position+j]&mask)!=0,width);
                    many(count,table,position,mask,width);
                    if(get(x)!=get(y))throw new Exception("Composed idle mismatch");
                    // Check the next CPU grant as well as hidden counter state.
                    bool gate=(table[position+count]&mask)!=0;
                    if(cpuX(gate,width)!=cpuY(gate,width)||get(x)!=get(y))throw new Exception("Next CPU grant mismatch");
                    checks++;
                }
            }
            set(x,0);set(y,0);
            for(int n=0;n<100000;n++){
                int pos=random.Next(129),count=random.Next(129),mask=1<<random.Next(3),width=random.Next(4);
                for(int j=0;j<count;j++)old((table[pos+j]&mask)!=0,width);
                many(count,table,pos,mask,width);
                bool gate=random.Next(2)!=0;
                if(get(x)!=get(y)||cpuX(gate,width)!=cpuY(gate,width)||get(x)!=get(y))throw new Exception("Mixed long sequence mismatch");
                checks++;
            }
            Console.WriteLine("PASS exact composed idle and next CPU grant: {0} cases, all 128 states, widths0..3, masks1/2/4, gaps0..128",checks);
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
