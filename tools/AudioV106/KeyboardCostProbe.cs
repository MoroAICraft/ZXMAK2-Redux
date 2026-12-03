using System;
using System.Diagnostics;
using ZXMAK2.Host.Tools;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Entities;
class KeyboardCostProbe
{
    sealed class State:IKeyboardState {public uint Seed;public bool this[Key k]{get{return ((Seed>>((int)k%31))&1)!=0;}}}
    static int Main(string[] args) {
        AppDomain.MonitoringIsEnabled=true;
        var m=KeyboardMatrix.Deserialize(KeyboardMatrix.DefaultRows,args[0]);var s=new State();
        ulong hash=14695981039346656037UL;for(int i=0;i<1000;i++)m.Scan(s);
        long start=AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        var w=Stopwatch.StartNew();int scans=100000;
        for(int i=0;i<scans;i++) {s.Seed=unchecked((uint)i*1664525+1013904223);foreach(int row in m.Scan(s))unchecked{hash=(hash^(uint)row)*1099511628211UL;}}
        w.Stop();long allocated=AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize-start;
        Console.WriteLine("scans={0} elapsed_ms={1:F3} allocated={2} per_scan={3:F1} hash={4:X16}",scans,w.Elapsed.TotalMilliseconds,allocated,allocated/(double)scans,hash);
        return 0;
    }
}
