using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
internal static class RomIdentityProbe
{
    delegate bool Query(byte[] page);
    static int Main(string[] args)
    {
        string dir=Path.GetFullPath(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            string file=Path.Combine(dir,new AssemblyName(e.Name).Name+".dll");
            return File.Exists(file)?Assembly.LoadFrom(file):null;
        };
        try {
            var asm=Assembly.LoadFrom(Path.Combine(dir,"ZXMAK2.Hardware.dll"));
            var t=asm.GetType("ZXMAK2.Hardware.Evo.MemoryPentEvo",true);
            var mem=FormatterServices.GetUninitializedObject(t);
            const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
            var field=t.BaseType.GetField("m_romPages",f|BindingFlags.DeclaredOnly);
            var query=(Query)Delegate.CreateDelegate(typeof(Query),mem,t.GetMethod("IsRomPage",f));
            var a=new byte[]{1,2};var b=new byte[]{1,2};var c=new byte[]{3,4};
            var cases=new byte[][]{null,a,b,c,new byte[]{1,2}};
            int checks=0;
            for(int length=0;length<=65;length++) {
                var pages=new byte[length][];field.SetValue(mem,pages);
                for(int slot=0;slot<Math.Max(1,length);slot++)foreach(var replacement in cases) {
                    if(length>0)pages[slot]=replacement;
                    foreach(var item in cases) {
                        if(query(item)!=(Array.IndexOf(pages,item)>=0))throw new Exception("Identity mismatch");
                        checks++;
                    }
                }
            }
            Console.WriteLine("PASS ROM reference identity: {0} cases; lengths0..65, every slot, null, duplicate contents and live mutations",checks);
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
