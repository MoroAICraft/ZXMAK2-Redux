using System;
using System.Threading;
using ZXMAK2.Host.Services;

internal static class CollectorProbe
{
    private static int _assertions;

    private static void Check(bool condition, string message)
    {
        _assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main()
    {
        try
        {
            Lifecycle();
            ConcurrentTotals();
            EndRaces();
            Console.WriteLine("PASS CollectorProbe assertions=" + _assertions);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL CollectorProbe " + ex);
            return 1;
        }
        finally
        {
            AudioDiagnostics.End(AudioDiagnostics.Current);
        }
    }

    private static void Lifecycle()
    {
        Check(AudioDiagnostics.Current == null, "initially off");
        AudioDiagnostics.End(null);
        var capture = AudioDiagnostics.Begin();
        Check(ReferenceEquals(capture, AudioDiagnostics.Current), "begin publishes capture");
        bool rejected = false;
        try { AudioDiagnostics.Begin(); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "duplicate begin rejected");
        Check(ReferenceEquals(capture, AudioDiagnostics.Current), "failed begin preserves capture");
        var initial = capture.Snapshot();
        Check(initial.Metrics.Length == AudioDiagnostics.MetricCount, "all metric slots");
        Check(initial.GaugeLast.Length == AudioDiagnostics.GaugeCount, "all gauge slots");
        foreach (var value in initial.Metrics) Check(value == 0, "initial counters zero");
        foreach (var value in initial.GaugeObserved) Check(!value, "absent gauge explicit");
        capture.Add(DiagnosticMetric.Frames);
        capture.Add(DiagnosticMetric.MixerTicks, 0x100000005L);
        capture.Add(DiagnosticMetric.Frames, -1);
        capture.Add((DiagnosticMetric)(-1));
        capture.Add((DiagnosticMetric)int.MaxValue);
        capture.Observe((DiagnosticGauge)(-1), 10);
        capture.Observe((DiagnosticGauge)int.MaxValue, 10);
        capture.Observe(DiagnosticGauge.QueueDepth, 0);
        capture.Observe(DiagnosticGauge.NativeLeadBytes, long.MinValue);
        capture.Observe(DiagnosticGauge.NativeLeadBytes, long.MaxValue);
        capture.Observe(DiagnosticGauge.NativeLeadBytes, 5);
        var sample = capture.Snapshot();
        Check(sample.Metrics[(int)DiagnosticMetric.Frames] == 1, "default add and negative ignored");
        Check(sample.Metrics[(int)DiagnosticMetric.MixerTicks] == 0x100000005L, "64 bit metric");
        Check(sample.GaugeObserved[(int)DiagnosticGauge.QueueDepth], "real zero gauge observed");
        Check(sample.GaugeMin[(int)DiagnosticGauge.QueueDepth] == 0, "zero minimum");
        Check(sample.GaugeMin[(int)DiagnosticGauge.NativeLeadBytes] == long.MinValue, "64 bit min");
        Check(sample.GaugeMax[(int)DiagnosticGauge.NativeLeadBytes] == long.MaxValue, "64 bit max");
        Check(sample.GaugeLast[(int)DiagnosticGauge.NativeLeadBytes] == 5, "last observed");
        Check(sample.Seconds >= initial.Seconds, "monotonic duration");
        Check(sample.StopwatchFrequency > 0, "explicit timing units");
        sample.Metrics[0] = 999;
        Check(capture.Snapshot().Metrics[0] == 1, "snapshot detached from live state");
        AudioDiagnostics.End(capture);
        var stopped = capture.Snapshot();
        Check(AudioDiagnostics.Current == null, "end disables");
        capture.Add(DiagnosticMetric.Frames);
        capture.Observe(DiagnosticGauge.QueueDepth, 99);
        Thread.Sleep(2);
        var after = capture.Snapshot();
        Check(after.ElapsedTicks == stopped.ElapsedTicks, "end freezes elapsed time");
        Check(after.Metrics[0] == stopped.Metrics[0], "closed capture rejects new updates");
        Check(after.GaugeLast[0] == stopped.GaugeLast[0], "closed capture rejects observations");
        var next = AudioDiagnostics.Begin();
        AudioDiagnostics.End(capture);
        Check(ReferenceEquals(next, AudioDiagnostics.Current), "stale end cannot stop new capture");
        Check(next.Snapshot().Metrics[0] == 0, "new capture isolated");
        AudioDiagnostics.End(next);
    }

    private static void ConcurrentTotals()
    {
        const int workers = 8;
        const int iterations = 50000;
        var capture = AudioDiagnostics.Begin();
        var start = new ManualResetEvent(false);
        var threads = new Thread[workers];
        for (int worker = 0; worker < workers; worker++)
        {
            var workerIndex = worker;
            threads[worker] = new Thread(delegate()
            {
                start.WaitOne();
                for (int i = 0; i < iterations; i++)
                {
                    capture.Add(DiagnosticMetric.Frames);
                    capture.Add(DiagnosticMetric.GuestWorkTicks, 0x100000001L);
                    capture.Observe(DiagnosticGauge.QueueDepth, workerIndex * iterations + i);
                }
            });
            threads[worker].Start();
        }
        start.Set();
        long previous = 0;
        for (int sampleIndex = 0; sampleIndex < 100; sampleIndex++)
        {
            var snapshot = capture.Snapshot();
            var current = snapshot.Metrics[(int)DiagnosticMetric.Frames];
            Check(current >= previous, "concurrent samples monotonic");
            previous = current;
            Thread.Sleep(1);
        }
        foreach (var thread in threads) Check(thread.Join(10000), "worker completion");
        start.Dispose();
        AudioDiagnostics.End(capture);
        var final = capture.Snapshot();
        Check(final.Metrics[(int)DiagnosticMetric.Frames] == workers * iterations, "concurrent total exact");
        Check(final.Metrics[(int)DiagnosticMetric.GuestWorkTicks] == workers * (long)iterations * 0x100000001L,
            "concurrent 64-bit total exact on x86");
        Check(final.GaugeMin[0] == 0, "concurrent minimum exact");
        Check(final.GaugeMax[0] == workers * iterations - 1, "concurrent maximum exact");
        Check(final.GaugeLast[0] >= 0 && final.GaugeLast[0] < workers * iterations, "last observation in range");
    }

    private static void EndRaces()
    {
        for (int pass = 0; pass < 100; pass++)
        {
            var old = AudioDiagnostics.Begin();
            var start = new ManualResetEvent(false);
            var ending = new Thread(delegate() { start.WaitOne(); AudioDiagnostics.End(old); });
            var writer = new Thread(delegate()
            {
                start.WaitOne();
                for (int i = 0; i < 1000; i++) old.Add(DiagnosticMetric.Frames);
            });
            ending.Start();
            writer.Start();
            start.Set();
            Check(ending.Join(1000), "end is independent of producer progress");
            var current = AudioDiagnostics.Begin();
            AudioDiagnostics.End(old);
            current.Add(DiagnosticMetric.Frames, 17);
            Check(writer.Join(1000), "old producer finishes");
            Check(ReferenceEquals(current, AudioDiagnostics.Current), "old ending cannot detach replacement");
            Check(current.Snapshot().Metrics[0] == 17, "old updates never leak to replacement");
            AudioDiagnostics.End(current);
            start.Dispose();
        }
    }
}

