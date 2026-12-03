using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

// Read-only IL/metadata-shape comparison in separate processes (never LoadFrom
// both copies into one AppDomain). Not a binary reproducibility claim.
static class ManagedCodeFingerprint
{
    static string Hash(byte[] value) { using(var h=SHA256.Create()) return BitConverter.ToString(h.ComputeHash(value)).Replace("-", ""); }
    static int Main(string[] args)
    {
        try {
            string dir=Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender,ResolveEventArgs e) {
                string path=Path.Combine(dir,new AssemblyName(e.Name).Name+".dll");
                return File.Exists(path)?Assembly.LoadFrom(path):null;
            };
            var asm=Assembly.LoadFrom(Path.Combine(dir,args[1]));
            var b=new StringBuilder();int methods=0;
            foreach(var t in asm.GetTypes().OrderBy(t=>t.MetadataToken)) {
                b.AppendLine(t.MetadataToken+" "+t.FullName+" "+t.Attributes+" "+t.BaseType);
                const BindingFlags f=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
                foreach(var field in t.GetFields(f).OrderBy(x=>x.MetadataToken))
                    b.AppendLine(field.MetadataToken+" "+field+" "+field.Attributes+" "+(field.IsLiteral?Convert.ToString(field.GetRawConstantValue(),System.Globalization.CultureInfo.InvariantCulture):""));
                var all=t.GetMethods(f).Cast<MethodBase>().Concat(t.GetConstructors(f)).OrderBy(m=>m.MetadataToken);
                foreach(var m in all){
                    methods++;b.AppendLine(m.MetadataToken+" "+m+" "+m.Attributes+" "+m.GetMethodImplementationFlags());
                    var body=m.GetMethodBody(); if(body==null)continue;
                    b.AppendLine(Hash(body.GetILAsByteArray())+" "+body.MaxStackSize+" "+body.InitLocals);
                    foreach(var v in body.LocalVariables)b.AppendLine("L "+v);
                    foreach(var c in body.ExceptionHandlingClauses)b.AppendLine("E "+c);
                }
            }
            Console.WriteLine(args[1]+" methods="+methods+" IL_AND_SHAPE_SHA256="+Hash(Encoding.UTF8.GetBytes(b.ToString())));
            return 0;
        } catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
