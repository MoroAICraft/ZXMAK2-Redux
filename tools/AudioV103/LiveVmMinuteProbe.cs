using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ZXMAK2.Engine;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;
using ZXMAK2.Host.WinForms.Services;
using HostSound = ZXMAK2.Host.WinForms.Mdx.DirectSound;

// Local native pipeline/automatic-report check, not musical or remote-PC acceptance.
// Built-in Spectrum48 ROM only; no user profile/media, endpoint/volume/registry edits.
// Unlike the historical five-second probe, no intentional pause during recording.
internal static class LiveVmMinuteProbe
{
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    [STAThread] static int Main(string[] args)
    {
        // Match MainView's ordinary runtime timer policy; balance on every exit.
        uint timer = timeBeginPeriod(1);
        Console.WriteLine("MAINVIEW_TIMER_1MS_RESULT=" + timer);
        try
        {
            PortableBootstrap.Initialize();
            using (var owner = new Form())
            {
                var sound = new HostSound(owner, 44100, 4);
                using (var host = new HostService(null, sound, null, null, null))
                using (var vm = new VirtualMachine(host, null))
                {
                    vm.Init();
                    var templates = new MachinesConfig(); templates.Load();
                    vm.Spectrum.BusManager.LoadConfigXml(templates.GetConfig("ZX Spectrum 48"));
                    var sync = args.Length > 0 && args[0] == "Time" ? SyncSource.Time : SyncSource.Sound;
                    vm.DoReset(); host.SyncSource = sync;
                    Console.WriteLine("SYNC=" + sync);
                    var ready = Stopwatch.StartNew();
                    while (!sound.IsSyncSupported && ready.ElapsedMilliseconds < 5000) Thread.Sleep(10);
                    if (!sound.IsSyncSupported) throw new Exception("Native DirectSound unavailable");
                    var report = new AudioDiagnosticReport();
                    report.Start(null);
                    var capture = AudioDiagnostics.Current;
                    var recording = Stopwatch.StartNew();
                    try
                    {
                        vm.DoRun();
                        while (report.IsRecording && recording.ElapsedMilliseconds < 75000) Thread.Sleep(100);
                        if (report.IsRecording) throw new Exception("Automatic 60-second stop did not complete");
                    }
                    finally { vm.DoStop(); if (report.IsRecording) report.Stop(); }
                    var end = capture.Snapshot();
                    if (end.Metrics[(int)DiagnosticMetric.Frames] <= 0 ||
                        end.Metrics[(int)DiagnosticMetric.GuestWorkTicks] <= 0 ||
                        end.Metrics[(int)DiagnosticMetric.SoundFramesConsumed] <= 0 ||
                        end.Metrics[(int)DiagnosticMetric.MixerTicks] <= 0)
                        throw new Exception("Live VM/native instrumentation missing");
                    var saved = Stopwatch.StartNew();
                    while (report.IsSaving && saved.ElapsedMilliseconds < 10000) Thread.Sleep(10);
                    if (report.IsSaving || report.Error != null || report.ReportPath == null || !File.Exists(report.ReportPath))
                        throw new Exception("Diagnostic report failed: " + report.Error);
                    foreach (DiagnosticMetric metric in Enum.GetValues(typeof(DiagnosticMetric)))
                        Console.WriteLine("METRIC {0}={1}", metric, end.Metrics[(int)metric]);
                    Console.WriteLine("Report: " + report.ReportPath);
                    if (end.Metrics[(int)DiagnosticMetric.SoundFailures] != 0)
                        throw new Exception("Native sound failure was recorded; inspect preserved report");
                    Console.WriteLine("PASS native VM pipeline + automatic 60-second diagnostic report; no musical/latency/remote-PC verdict.");
                }
            }
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { if (timer == 0) timeEndPeriod(1); }
    }
}
