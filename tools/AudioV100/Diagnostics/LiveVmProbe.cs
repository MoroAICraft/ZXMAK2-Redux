using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using ZXMAK2.Engine;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;
using ZXMAK2.Host.WinForms.Services;
using HostSound = ZXMAK2.Host.WinForms.Mdx.DirectSound;

// Runs only clean built-in Spectrum48 ROM, with no user profiles or media.
internal static class LiveVmProbe
{
    [STAThread] static int Main()
    {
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
                    vm.DoReset(); host.SyncSource = SyncSource.Sound;
                    var ready = Stopwatch.StartNew();
                    while (!sound.IsSyncSupported && ready.ElapsedMilliseconds < 5000) Thread.Sleep(10);
                    if (!sound.IsSyncSupported) throw new Exception("Native DirectSound unavailable on test PC");
                    var report = new AudioDiagnosticReport(); report.Start(null);
                    var capture = AudioDiagnostics.Current;
                    vm.DoRun(); Thread.Sleep(5000); vm.DoStop();
                    var end = capture.Snapshot();
                    long frames = end.Metrics[(int)DiagnosticMetric.Frames];
                    if (frames < 150 || frames > 350) throw new Exception("Unexpected live frame count " + frames);
                    if (end.Metrics[(int)DiagnosticMetric.GuestWorkTicks] <= 0 ||
                        end.Metrics[(int)DiagnosticMetric.SoundFramesConsumed] <= 0 ||
                        end.Metrics[(int)DiagnosticMetric.MixerTicks] <= 0)
                        throw new Exception("Live VM/native instrumentation missing");
                    Thread.Sleep(1100);
                    if (capture.Snapshot().Metrics[(int)DiagnosticMetric.Frames] != frames)
                        throw new Exception("Paused VM still counted guest frames");
                    report.Stop();
                    var saved = Stopwatch.StartNew();
                    while (report.IsSaving && saved.ElapsedMilliseconds < 10000) Thread.Sleep(10);
                    if (report.Error != null || report.ReportPath == null) throw new Exception("Report failed: " + report.Error);
                    Console.WriteLine("PASS real VM + native DirectSound: frames={0}, consumed={1}, work_ms={2:F3}, wait_ms={3:F3}",
                        frames, end.Metrics[(int)DiagnosticMetric.SoundFramesConsumed],
                        end.Metrics[(int)DiagnosticMetric.GuestWorkTicks] * 1000.0 / Stopwatch.Frequency,
                        end.Metrics[(int)DiagnosticMetric.SoundWaitTicks] * 1000.0 / Stopwatch.Frequency);
                    Console.WriteLine("Report: " + report.ReportPath);
                }
            }
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}

