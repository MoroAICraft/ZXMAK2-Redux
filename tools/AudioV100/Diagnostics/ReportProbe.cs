using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ZipLib.Zip;
using ZXMAK2;
using ZXMAK2.Host.Services;
using ZXMAK2.Host.Presentation;
using ZXMAK2.Host.WinForms.Services;
using ZXMAK2.Host.WinForms.Views;
using ZXMAK2.Mvvm;

// Run only from a NEW disposable report-probe runtime directory, with this EXE
// and diagnostic DLLs. It intentionally creates one temporary blocking FILE in
// its own Data/Logs path to test write failures; it never deletes directories.
internal static class ReportProbe
{
    private static int _checks;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Require(args.Length > 0 && args[0] == "--allow-own-fixtures", "Explicit test-fixture argument required");
            Require(PortablePaths.Root.IndexOf("report-probe", StringComparison.OrdinalIgnoreCase) >= 0,
                "Run from a fresh disposable directory named report-probe, not an installed emulator");
            var output = Path.Combine(PortablePaths.Root, "Data", "Logs", "AudioDiagnostics");
            Require(!File.Exists(output) && !Directory.Exists(output), "Fresh test directory required");
            WriteErrorAndRetry(output);
            EarlyStopAndRepeat();
            AutoStop(1);
            PresentationIntegration();
            AyMetadataIntegration();
            BoardMetadataIntegration();
            NativeModuleHashes();
            ModelessWindow();
            if (Array.IndexOf(args, "--full60") >= 0) AutoStop(60);
            Console.WriteLine("REPORT PASS: " + _checks + " checks; output=" + output);
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("REPORT FAIL: " + ex);
            return 1;
        }
        finally
        {
            var capture = AudioDiagnostics.Current;
            if (capture != null) AudioDiagnostics.End(capture);
        }
    }

    private static void PresentationIntegration()
    {
        // Exercise the actual newly rebuilt Presentation DLL without creating
        // a VM, opening user configuration, or initializing an audio endpoint.
        var model = (MainViewModel)FormatterServices.GetUninitializedObject(typeof(MainViewModel));
        foreach (var property in new[] { "CommandViewSmooth", "CommandViewMimicTv" })
            typeof(MainViewModel).GetProperty(property).SetValue(model, new CommandDelegate(() => { }), null);
        var metadata = model.GetAudioDiagnosticMetadata();
        Require(metadata["VM.RunningAtStart"] == "False", "Presentation metadata handles no VM");
        Require(metadata["Video.Width"] == "0" && !metadata.ContainsKey("Machine.ModelId"), "Null VM produces only safe UI metadata");
        Require(typeof(MainView).GetMethod("GetAudioDiagnosticMetadata", BindingFlags.Instance | BindingFlags.NonPublic) != null,
            "WinForms integration callback present");
    }

    private static IDictionary<string, string> Metadata()
    {
        return new Dictionary<string, string>
        {
            { "Machine.ModelId", "Pentagon" },
            { "Device01.Type", "ZXMAK2.Hardware.PentEvo.PSG" },
            { "Device01.AYChipFrequency", "1773400" },
            { "Device01.AYAmpType", "Ym2149F" },
            { "Device01.AYPanType", "Acb" },
            { "Rejected.Path", @"X:\PrivateUser\Music\SecretTrack.fxm" },
            { "Rejected.RelativePath", "PrivateUser/SecretTrack.fxm" },
            { "Rejected.Newline", "safe\nsecret" },
        };
    }

    private static void AyMetadataIntegration()
    {
        // Real accepted hardware/core types, but no bus or media is connected.
        // Construction of the regular AY requires a configured DI container;
        // this narrow fixture assigns only its existing chip field directly.
        var hardware = Assembly.Load("ZXMAK2.Hardware");
        var circuits = Assembly.Load("ZXMAK2.Hardware.Circuits");
        var ayType = hardware.GetType("ZXMAK2.Hardware.General.AY8910", true);
        var chrvType = hardware.GetType("ZXMAK2.Hardware.Evo.AYCHRV", true);
        var chipType = circuits.GetType("ZXMAK2.Hardware.Circuits.Sound.PsgChip", true);
        var chip = Activator.CreateInstance(chipType);
        chipType.GetProperty("ChipFrequency").SetValue(chip, 2468000, null);
        var amplitude = chipType.GetProperty("AmpType");
        var panning = chipType.GetProperty("PanType");
        amplitude.SetValue(chip, Enum.Parse(amplitude.PropertyType, "Ym2149F"), null);
        panning.SetValue(chip, Enum.Parse(panning.PropertyType, "Acb"), null);
        var read = typeof(MainViewModel).GetMethod("AddAyDiagnosticMetadata",
            BindingFlags.Static | BindingFlags.NonPublic);
        Require(read != null, "V100 narrow AY metadata helper exists");
        foreach (var type in new[] { ayType, chrvType })
        {
            var ay = FormatterServices.GetUninitializedObject(type);
            var field = ayType.GetField("m_chip", BindingFlags.Instance | BindingFlags.NonPublic);
            field.SetValue(ay, chip);
            var result = new Dictionary<string, string>();
            read.Invoke(null, new object[] { result, "Device07", ay });
            Require(result.Count == 3, "AY metadata exports exactly three settings");
            Require(result["Device07.AYChipFrequency"] == "2468000", "Live AY frequency, not assumed default");
            Require(result["Device07.AYAmpType"] == "Ym2149F", "AY amplitude enum captured");
            Require(result["Device07.AYPanType"] == "Acb", "AY pan enum captured");
            field.SetValue(ay, null);
            result.Clear();
            read.Invoke(null, new object[] { result, "Device07", ay });
            Require(result.Count == 0, "Missing AY core is safely omitted");
        }
        var ignored = new Dictionary<string, string>();
        read.Invoke(null, new object[] { ignored, "Device99", new object() });
        read.Invoke(null, new object[] { ignored, "Device99", null });
        Require(ignored.Count == 0, "Unrelated devices and null are not reflected");
    }

    private static void BoardMetadataIntegration()
    {
        var read = typeof(MainViewModel).GetMethod("AddSoundBoardDiagnosticMetadata",
            BindingFlags.Static | BindingFlags.NonPublic);
        Require(read != null, "Board metadata helper present");
        var hardware = Assembly.Load("ZXMAK2.Hardware");
        foreach (var name in new[] { "ZxMultiSoundDevice", "ZxMultiSoundMaxDevice", "ZxOmniSoundDevice",
            "ZxmMoonSoundDevice", "TurboSoundFmPro" })
        {
            var type = hardware.GetType("ZXMAK2.Hardware.Evo." + name, true);
            var device = FormatterServices.GetUninitializedObject(type);
            var result = new Dictionary<string, string>();
            read.Invoke(null, new object[] { result, "Device04", device });
            Require(result.Count > 0, name + " metadata is not silently omitted");
            if (name.StartsWith("ZxMultiSound") || name == "ZxOmniSoundDevice")
            {
                Require(result.ContainsKey("Device04.EffectiveGeneralSoundEnabled"), name + " effective GS exported");
                Require(result.ContainsKey("Device04.AutomaticConfiguration"), name + " automatic config exported");
            }
            foreach (var item in result)
                Require(item.Value == "True" || item.Value == "False" || item.Value == "unavailable" ||
                    System.Text.RegularExpressions.Regex.IsMatch(item.Value, "^-?[0-9]+$"), "Only bounded scalar metadata");
            Require(!result.ContainsKey("Device04.LoadedRomPath"), "ROM path never reflected");
        }
        var ignored = new Dictionary<string, string>();
        read.Invoke(null, new object[] { ignored, "Device99", new object() });
        Require(ignored.Count == 0, "Unrelated type not reflected");
    }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);

    private static void NativeModuleHashes()
    {
        var handles = new List<IntPtr>();
        try
        {
            foreach (var name in new[] { "ymfm_opl3.dll", "ymfm_opl4.dll" })
            {
                var handle = LoadLibrary(Path.Combine(PortablePaths.Root, "Lib", "Native", name));
                Require(handle != IntPtr.Zero, "Own native hash fixture loads: " + name);
                handles.Add(handle);
            }
            var report = new AudioDiagnosticReport(1);
            report.Start(Metadata()); report.Stop(); WaitSaved(report);
            var summary = ReadZip(report.ReportPath)["Summary.txt"];
            foreach (var name in new[] { "ymfm_opl3.dll", "ymfm_opl4.dll" })
            {
                string expected;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var input = File.OpenRead(Path.Combine(PortablePaths.Root, "Lib", "Native", name)))
                    expected = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
                Require(summary.IndexOf(name + "=" + expected, StringComparison.OrdinalIgnoreCase) >= 0,
                    "Actual native SHA exported: " + name);
            }
            Require(!summary.Contains(PortablePaths.Root), "Native paths absent from report");
        }
        finally { foreach (var handle in handles) FreeLibrary(handle); }
    }

    private static void WriteErrorAndRetry(string output)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        const string ownMarker = "AudioDiagnosticReportProbe only";
        File.WriteAllText(output, ownMarker);
        var report = new AudioDiagnosticReport(1);
        report.Start(Metadata());
        AudioDiagnostics.Current.Add(DiagnosticMetric.Frames, 10);
        report.Stop();
        WaitSaved(report);
        Require(report.Error != null && report.ReportPath == null, "Write failure is explicit, not a success");
        Require(!report.Error.Contains("Private") && !report.Error.Contains(PortablePaths.Root), "Error is sanitized");
        Require(File.ReadAllText(output) == ownMarker, "Only our exact blocking fixture may be removed");
        File.Delete(output);
        report.RetrySave();
        WaitSaved(report);
        Require(report.Error == null && File.Exists(report.ReportPath), "Retry succeeds without rerecording");
        var zip = ReadZip(report.ReportPath);
        Require(zip["Summary.txt"].Contains("Frames=10"), "Failed save retains recorded counters");
        ValidateArchive(zip);
    }

    private static void EarlyStopAndRepeat()
    {
        var report = new AudioDiagnosticReport(60);
        report.Start(Metadata());
        var oldCapture = AudioDiagnostics.Current;
        var other = new AudioDiagnosticReport(1);
        var rejected = false;
        try { other.Start(Metadata()); } catch (InvalidOperationException) { rejected = true; }
        Require(rejected && ReferenceEquals(AudioDiagnostics.Current, oldCapture), "Parallel recording rejected without losing active capture");
        oldCapture.Add(DiagnosticMetric.Frames, 23);
        oldCapture.Observe(DiagnosticGauge.SampleRate, 44100);
        Thread.Sleep(50);
        var threads = new Thread[4];
        for (var i = 0; i < threads.Length; i++) { threads[i] = new Thread(report.Stop); threads[i].Start(); }
        foreach (var thread in threads) Require(thread.Join(2000), "Concurrent Stop returns");
        WaitSaved(report);
        Require(AudioDiagnostics.Current == null && !report.IsRecording, "Stop detaches counters");
        var first = report.ReportPath;
        ValidateArchive(ReadZip(first));
        Require(ReadZip(first)["Summary.txt"].Contains("Frames=23"), "Early final sample preserved");
        report.Start(Metadata());
        var current = AudioDiagnostics.Current;
        var tick = typeof(AudioDiagnosticReport).GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic);
        var samples = typeof(AudioDiagnosticReport).GetField("_samples", BindingFlags.Instance | BindingFlags.NonPublic);
        var before = ((System.Collections.ICollection)samples.GetValue(report)).Count;
        tick.Invoke(report, new object[] { oldCapture });
        Require(((System.Collections.ICollection)samples.GetValue(report)).Count == before,
            "Stale timer callback does not sample next generation");
        Require(ReferenceEquals(AudioDiagnostics.Current, current) && report.IsRecording, "Stale callback does not stop next generation");
        current.Add(DiagnosticMetric.Frames, 7);
        report.Stop();
        WaitSaved(report);
        Require(report.ReportPath != first && File.Exists(first), "Repeated recording uses a new path without overwrite");
        Require(ReadZip(report.ReportPath)["Summary.txt"].Contains("Frames=7"), "New generation has fresh counters");
    }

    private static void AutoStop(int seconds)
    {
        var report = new AudioDiagnosticReport(seconds);
        var watch = Stopwatch.StartNew();
        report.Start(Metadata());
        var capture = AudioDiagnostics.Current;
        while (report.IsRecording && watch.Elapsed.TotalSeconds < seconds + 8)
        {
            capture.Add(DiagnosticMetric.Frames);
            capture.Add(DiagnosticMetric.GuestWorkTicks, Stopwatch.Frequency / 1000);
            capture.Observe(DiagnosticGauge.QueueDepth, 1);
            Thread.Sleep(20); // No UI message pump: automatic stop must still work.
        }
        Require(!report.IsRecording && AudioDiagnostics.Current == null, "Automatic stop independent of UI: " + seconds);
        WaitSaved(report);
        Require(watch.Elapsed.TotalSeconds >= seconds && watch.Elapsed.TotalSeconds < seconds + 8, "Bounded duration");
        var archive = ReadZip(report.ReportPath);
        ValidateArchive(archive);
        Require(archive["Summary.txt"].Contains("Stop: Automatic time limit"), "Automatic stop label");
        var lines = archive["Samples.csv"].Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Require(lines.Length <= 62 && lines.Length >= 3, "At most 61 samples plus header");
        Console.WriteLine("AUTO " + seconds + " seconds PASS");
    }

    private static void ModelessWindow()
    {
        var report = new AudioDiagnosticReport(60);
        using (var form = new AudioDiagnosticsForm(report, Metadata))
        {
            Require(form.Text == "ZXMAK2-Redux v106 Exact Audio TEST", "V106 diagnostic window label");
            Require(!form.Modal && !form.Visible, "Diagnostic form is not modal and does not show itself");
            Require(!form.ShowInTaskbar && !form.MaximizeBox, "Small owned utility window");
            // Create hidden native child handles; never call Show/ShowDialog.
            var ignoredHandle = form.Handle;
            foreach (Control control in form.Controls) ignoredHandle = control.Handle;
            using (var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
            {
                form.DrawToBitmap(bitmap, form.ClientRectangle);
                bitmap.Save(Path.Combine(PortablePaths.Root, "report-ui.png"));
            }
            report.Start(Metadata());
            typeof(AudioDiagnosticsForm).GetMethod("OnFormClosed", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(form, new object[] { new FormClosedEventArgs(CloseReason.UserClosing) });
            Require(!report.IsRecording, "Closing diagnostic window stops recording");
            WaitSaved(report);
            Require(File.Exists(report.ReportPath), "Closing diagnostic window saves report");
        }
    }

    private static void WaitSaved(AudioDiagnosticReport report)
    {
        var watch = Stopwatch.StartNew();
        while (report.IsSaving && watch.ElapsedMilliseconds < 15000) report.WaitForSave(1000);
        Require(!report.IsSaving, "Save completed in bounded test time");
    }

    private static Dictionary<string, string> ReadZip(string path)
    {
        Require(path != null && File.Exists(path), "Report ZIP exists");
        var result = new Dictionary<string, string>();
        using (var stream = File.OpenRead(path))
        using (var zip = new ZipInputStream(stream))
        {
            ZipEntry entry;
            while ((entry = zip.GetNextEntry()) != null)
            {
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[4096];
                    int length;
                    while ((length = zip.Read(buffer, 0, buffer.Length)) > 0) memory.Write(buffer, 0, length);
                    result.Add(entry.Name, Encoding.UTF8.GetString(memory.ToArray()));
                }
            }
        }
        return result;
    }

    private static void ValidateArchive(Dictionary<string, string> archive)
    {
        Require(archive.Count == 3 && archive.ContainsKey("Summary.txt") && archive.ContainsKey("Samples.csv") &&
            archive.ContainsKey("Errors.txt"), "ZIP contains only three allowlisted text files");
        foreach (var item in archive)
        {
            Require(!item.Value.Contains("SecretTrack") && !item.Value.Contains("PrivateUser"), "Rejected metadata absent");
            Require(!item.Value.Contains(PortablePaths.Root), "Runtime path absent");
            Require(item.Value.Length < 100000, "Bounded small report entry");
        }
        Require(archive["Summary.txt"].Contains("Machine.ModelId=Pentagon"), "Allowlisted metadata present");
        Require(archive["Summary.txt"].StartsWith("ZXMAK2-Redux v106 Exact Audio TEST"), "V106 report label");
        Require(archive["Summary.txt"].Contains("Parent: v105 TEST; source SHA256 E506851E42F7EABE5AB075E157E0F770B2A61BA3D588DDFDE4AE0BDBADC6EA13"), "V106 exact parent identity");
        Require(archive["Summary.txt"].Contains("GuestWorkHistogram=") && archive["Summary.txt"].Contains("PcmPublishGapHistogram="), "V103 bounded distributions exported");
        Require(archive["Summary.txt"].Contains("ZXMAK2.Host.dll="), "Module identity exported without path");
        Require(archive["Summary.txt"].Contains("Accepted foundation: 0.99 / c453f270b30a777f49c48638a254c8f9fd522d38"), "Accepted foundation retained; exact parent is separate");
        Require(archive["Summary.txt"].Contains("Device01.AYChipFrequency=1773400") &&
            archive["Summary.txt"].Contains("Device01.AYAmpType=Ym2149F") &&
            archive["Summary.txt"].Contains("Device01.AYPanType=Acb"), "AY settings survive safe report serialization");
        Require(archive["Samples.csv"].StartsWith("ElapsedSeconds,IntervalSeconds,"), "CSV interval timing header");
    }

    private static void Require(bool value, string message)
    {
        _checks++;
        if (!value) throw new InvalidOperationException(message);
    }
}

