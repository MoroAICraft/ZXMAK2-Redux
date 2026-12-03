using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Tools;
using ZXMAK2.Host.Entities;
class CommonEquivalence
{
    static ulong trace=14695981039346656037UL;static void Add(long v){unchecked{trace=(trace^(ulong)v)*1099511628211UL;}}
    sealed class State:IKeyboardState {public bool this[Key k]{get{return false;}}}
    sealed class Condition:IKeyCondition {
        public int Id;public bool Result;public bool Fail;
        public bool Match(IKeyboardState state){Add(Id);if(Fail)throw new InvalidOperationException("fixture");return Result;}
    }
    static IEnumerable<IKeyCondition> Deferred(IKeyCondition[] values) {
        try {foreach(var v in values){Add(123);yield return v;}}
        finally {Add(456);}
    }
    static string Observe(Func<bool> f) {try{return f().ToString();}catch(Exception e){return e.GetType().FullName+":"+(e is ArgumentNullException?((ArgumentNullException)e).ParamName:"");}}
    static int Main() {
        try {
            var random=new Random(106);var state=new State();int count=0;
            for(int test=0;test<10000;test++) {
                var a=new IKeyCondition[random.Next(9)];
                for(int i=0;i<a.Length;i++)a[i]=test%11==0?null:new Condition{Id=i,Result=random.Next(2)==0,Fail=test%7==0};
                IEnumerable<IKeyCondition> c=test%13==0?null:test%3==0?Deferred(a):a;
                foreach(bool and in new[]{false,true}) {
                    trace=14695981039346656037UL;
                    var expected=Observe(()=>and?c.All(x=>x.Match(state)):c.Any(x=>x.Match(state)));ulong expectedTrace=trace;
                    trace=14695981039346656037UL;
                    var actual=Observe(()=>and?new KeyMultiCondition(c).Match(state):new KeyBinding(SpeccyKey.A,c).Match(state));
                    if(expected!=actual||trace!=expectedTrace)throw new Exception("Keyboard behavior differs "+test);
                    count++;
                }
            }
            Console.WriteLine("PASS keyboard cases={0} (arrays/deferred/null/exceptions/short-circuit/disposal)",count);
            var board=new ZxMultiSoundDevice();var type=typeof(ZxMultiSoundCore);
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            type.GetMethod("CreateGsCpu",flags).Invoke(board,null);
            var cpu=(CpuUnit)type.GetField("m_gsCpu",flags).GetValue(board);
            var master=type.GetField("m_gsMaster",flags);var run=type.GetMethod("ExecuteGsTo",flags);
            long calls=0;int extra=0;trace=14695981039346656037UL;
            cpu.RDMEM_M1=delegate(ushort address){Add(cpu.INT?1:0);Add(cpu.Tact);calls++;cpu.Tact+=extra;return 0;};
            long[] starts={-4096,-1,0,1,1283,1284,1285,4294967295L,4294967296L,Int64.MaxValue/2};
            foreach(long start in starts)foreach(int e in new[]{0,1,33,424,428,4096})for(int offset=0;offset<1284;offset+=3) {
                extra=e;long begin=start+offset;master.SetValue(board,begin);cpu.Tact=0;
                run.Invoke(board,new object[]{begin+4096});Add((long)master.GetValue(board));Add(cpu.Tact);
            }
            Console.WriteLine("GS_TRACE calls={0} hash={1:X16}",calls,trace);
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
