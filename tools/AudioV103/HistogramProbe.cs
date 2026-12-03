using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using ZXMAK2.Host.Services;
class HistogramProbe
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static int Main()
    {
        try
        {
            var c = AudioDiagnostics.Begin();
            c.RecordGuestWork(-1);
            c.RecordGuestWork(0);
            c.RecordGuestWork(Stopwatch.Frequency / 100); // 10ms
            c.RecordGuestWork(Stopwatch.Frequency);      // overflow
            var s = c.Snapshot();
            Check(s.GuestWorkHistogram.Sum() == 3, "valid duration count");
            Check(s.GuestWorkHistogram[0] == 1 && s.GuestWorkHistogram[20] == 1 && s.GuestWorkHistogram[128] == 1, "buckets");
            Check(s.Metrics[(int)DiagnosticMetric.GuestOver20Ms] == 1, "slow count");
            c.RecordPcmPublication();
            Check(c.Snapshot().PcmPublishGapHistogram.Sum() == 0, "first publication not a gap");
            Thread.Sleep(2); c.RecordPcmPublication();
            Check(c.Snapshot().PcmPublishGapHistogram.Sum() == 1, "second publication");
            var threads = new Thread[4];
            for(int t=0;t<threads.Length;t++)
            {
                threads[t]=new Thread(()=>{ for(int i=0;i<10000;i++) c.RecordGuestWork(Stopwatch.Frequency / 50); });
                threads[t].Start();
            }
            foreach(var t in threads) Check(t.Join(10000), "worker completes");
            var final=c.Snapshot();
            Check(final.GuestWorkHistogram.Sum()==40003, "x86 atomic histogram");
            Check(s.GuestWorkHistogram.Sum()==3, "snapshot detached");
            AudioDiagnostics.End(c);
            c.RecordGuestWork(100); c.RecordPcmPublication();
            Check(c.Snapshot().GuestWorkHistogram.Sum()==40003, "closed histogram");
            var next=AudioDiagnostics.Begin();
            Check(next.Snapshot().GuestWorkHistogram.Sum()==0, "new capture isolated");
            // Measure instrumentation only; not a full-VM performance claim.
            var sw=Stopwatch.StartNew();
            for(int i=0;i<100000;i++) { next.RecordGuestWork(100); next.RecordPcmPublication(); }
            sw.Stop();
            Console.WriteLine("100000 work+publish pairs: {0:F3} ms",sw.Elapsed.TotalMilliseconds);
            AudioDiagnostics.End(next);
            Console.WriteLine("PASS bounded histograms, concurrent x86 writes, snapshots, lifecycle");
            return 0;
        }
        catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { AudioDiagnostics.End(AudioDiagnostics.Current); }
    }
}
