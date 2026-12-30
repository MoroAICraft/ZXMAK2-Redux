using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using ZipLib.Zip;
using ZXMAK2.Host.Services;

namespace ZXMAK2.Host.WinForms.Services
{
    /// <summary>
    /// An opt-in, bounded diagnostic recording. No disk access in audio callbacks,
    /// no files from mounted media, existing logs or machine configuration exports.
    /// </summary>
    public sealed class AudioDiagnosticReport
    {
        // The launcher carries the release file version. Assembly binding
        // versions are fixed and are not release identifiers.
        internal static string DiagnosticTitle
        {
            get
            {
                const string label = "ZXMAK2-Redux";
                const string suffix = " - Audio diagnostics";
                try
                {
                    var entry = System.Reflection.Assembly.GetEntryAssembly();
                    string path = entry != null && entry.GetName().Name == "ZXMAK2"
                        ? entry.Location : Path.Combine(PortablePaths.Root, "ZXMAK2.exe");
                    Version version;
                    if (File.Exists(path) && Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out version))
                        return label + " " + version + suffix;
                }
                catch (Exception)
                {
                    // The report remains usable if the version resource is unavailable.
                }
                return label + suffix;
            }
        }

        private sealed class Sample
        {
            public DiagnosticSnapshot Snapshot;
            public long CpuTicks = -1;
            public long ManagedBytes;
            public int[] Collections;
        }

        private readonly object _gate = new object();
        private readonly int _durationSeconds;
        private readonly ManualResetEvent _saveComplete = new ManualResetEvent(true);
        private readonly List<Sample> _samples = new List<Sample>(61);
        private DiagnosticCapture _capture;
        private System.Threading.Timer _timer;
        private Dictionary<string, string> _metadata;
        private DateTime _startedUtc;
        private bool _saving;
        private string _stopReason;
        private string _reportPath;
        private string _error;
        private string _samplerError;
        private double _elapsed;

        public AudioDiagnosticReport() : this(60) { }

        // A shorter duration is exposed for automated tests only; the UI uses 60.
        public AudioDiagnosticReport(int durationSeconds)
        {
            if (durationSeconds < 1 || durationSeconds > 60)
                throw new ArgumentOutOfRangeException("durationSeconds");
            _durationSeconds = durationSeconds;
        }

        public bool IsRecording { get { lock (_gate) return _capture != null; } }
        public bool IsSaving { get { lock (_gate) return _saving; } }
        public string ReportPath { get { lock (_gate) return _reportPath; } }
        public string Error { get { lock (_gate) return _error; } }
        public int RemainingSeconds
        {
            get { lock (_gate) return Math.Max(0, _durationSeconds - (int)Math.Floor(_elapsed)); }
        }

        public void Start(IDictionary<string, string> safeMetadata)
        {
            lock (_gate)
            {
                if (_capture != null || _saving)
                    throw new InvalidOperationException("A diagnostic recording is already active.");
                _metadata = new Dictionary<string, string>();
                if (safeMetadata != null)
                    foreach (var entry in safeMetadata)
                        if (IsSafeMetadata(entry.Key) && IsSafeMetadata(entry.Value))
                            _metadata[entry.Key] = entry.Value;
                _samples.Clear();
                _startedUtc = DateTime.UtcNow;
                _elapsed = 0;
                _reportPath = null;
                _error = null;
                _samplerError = null;
                _stopReason = null;
                _capture = AudioDiagnostics.Begin();
                try
                {
                    AddSample();
                    _timer = new System.Threading.Timer(Tick, _capture, 1000, 1000);
                }
                catch
                {
                    AudioDiagnostics.End(_capture);
                    _capture = null;
                    throw;
                }
            }
        }

        private static bool IsSafeMetadata(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 2048) return false;
            // Caller supplies only known type names, numeric values and enums.
            // Defense in depth: never export paths or multi-line/user labels.
            return value.IndexOfAny(new[] { '\\', '/', ':', '\r', '\n', '\0', '@' }) < 0;
        }

        private void Tick(object captureIdentity)
        {
            lock (_gate)
            {
                // Dispose cannot drain callbacks that were already queued. A
                // previous session must never sample/stop a newly begun one.
                if (_capture == null || !ReferenceEquals(_capture, captureIdentity)) return;
                try
                {
                    AddSample();
                    if (_elapsed >= _durationSeconds)
                        StopLocked("Automatic time limit", false);
                }
                catch (Exception ex)
                {
                    _samplerError = SafeError(ex);
                    StopLocked("Sampling stopped after an error", false);
                }
            }
        }

        private void AddSample()
        {
            var sample = new Sample { Snapshot = _capture.Snapshot() };
            _elapsed = sample.Snapshot.Seconds;
            try
            {
                using (var process = Process.GetCurrentProcess())
                    sample.CpuTicks = process.TotalProcessorTime.Ticks;
            }
            catch (Exception ex) { _samplerError = SafeError(ex); }
            sample.ManagedBytes = GC.GetTotalMemory(false);
            sample.Collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            // Initial sample + at most 60 intervals, even if the UI is blocked.
            if (_samples.Count < 61) _samples.Add(sample);
            else _samples[_samples.Count - 1] = sample;
        }

        public void Stop()
        {
            lock (_gate) StopLocked("Stopped by user or window close", true);
        }

        private void StopLocked(string reason, bool finalSample)
        {
            if (_capture == null) return;
            if (_timer != null) { _timer.Dispose(); _timer = null; }
            if (finalSample)
            {
                try { AddSample(); }
                catch (Exception ex) { _samplerError = SafeError(ex); }
            }
            AudioDiagnostics.End(_capture);
            _capture = null;
            _stopReason = reason;
            StartSaveLocked();
        }

        public void RetrySave()
        {
            lock (_gate)
            {
                if (_capture != null || _saving || _samples.Count == 0) return;
                StartSaveLocked();
            }
        }

        private void StartSaveLocked()
        {
            _saving = true;
            _error = null;
            _saveComplete.Reset();
            var worker = new Thread(SaveReport) { IsBackground = true, Name = "Audio diagnostic report" };
            try { worker.Start(); }
            catch (Exception ex)
            {
                _error = SafeError(ex);
                _saveComplete.Set();
                _saving = false;
            }
        }

        public bool WaitForSave(int milliseconds)
        {
            return _saveComplete.WaitOne(Math.Max(0, Math.Min(milliseconds, 1000)));
        }

        private void SaveReport()
        {
            try
            {
                // All potentially slow registry reads, compression and IO happen
                // after detaching the counters, on this background thread.
                var summary = BuildSummary();
                var csv = BuildSamples();
                var errors = BuildErrors();
                var id = _startedUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 8);
                var folder = PortablePaths.DataDirectory(Path.Combine("Logs", "AudioDiagnostics", id));
                var path = Path.Combine(folder, "AudioDiagnostics-" + id + ".zip");
                PortablePaths.WriteAtomic(path, stream =>
                {
                    using (var zip = new ZipOutputStream(stream))
                    {
                        zip.IsStreamOwner = false;
                        zip.SetLevel(1);
                        AddEntry(zip, "Summary.txt", summary);
                        AddEntry(zip, "Samples.csv", csv);
                        AddEntry(zip, "Errors.txt", errors);
                        zip.Finish();
                    }
                });
                lock (_gate) _reportPath = path;
            }
            catch (Exception ex)
            {
                lock (_gate) _error = SafeError(ex);
            }
            finally
            {
                lock (_gate)
                {
                    // Signal before allowing another Start/RetrySave to reset
                    // the event, avoiding completion of the wrong generation.
                    _saveComplete.Set();
                    _saving = false;
                }
            }
        }

        private static void AddEntry(ZipOutputStream zip, string name, string content)
        {
            var bytes = new UTF8Encoding(false).GetBytes(content);
            zip.PutNextEntry(new ZipEntry(name) { Size = bytes.Length });
            zip.Write(bytes, 0, bytes.Length);
            zip.CloseEntry();
        }

        private string BuildSummary()
        {
            var text = new StringBuilder();
            text.AppendLine(DiagnosticTitle);
            text.AppendLine("UTC start: " + _startedUtc.ToString("u", CultureInfo.InvariantCulture));
            text.AppendLine("Stop: " + _stopReason);
            text.AppendLine("Measured seconds: " + Number(_elapsed));
            text.AppendLine("Sample count (including initial zero): " + _samples.Count);
            text.AppendLine("Stopwatch frequency: " + Stopwatch.Frequency);
            text.AppendLine("Logical processors: " + Environment.ProcessorCount);
            text.AppendLine("Process bitness: " + (IntPtr.Size * 8));
            text.AppendLine("Windows bitness: " + (Environment.Is64BitOperatingSystem ? "64" : "32"));
            text.AppendLine("CPU model: " + ReadRegistry(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString"));
            text.AppendLine("Windows product label: " + ReadRegistry(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName"));
            text.AppendLine("Windows kernel (RtlGetVersion): " + WindowsVersion());
            text.AppendLine("Windows registry build: " + ReadRegistry(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber"));
            text.AppendLine("Windows update revision: " + ReadRegistry(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR"));
            text.AppendLine("CLR: " + Environment.Version);
            text.AppendLine("NET Framework v4 release key: " + ReadRegistry(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release"));
            text.AppendLine("Host DLL version: " + typeof(AudioDiagnostics).Assembly.GetName().Version);
            text.AppendLine("WinForms DLL version: " + typeof(AudioDiagnosticReport).Assembly.GetName().Version);
            // Read only known loaded module files after capture, on the report
            // worker. No file paths, banks, guest media or private config exported.
            text.AppendLine("Loaded emulator module files SHA256 (disk contents at report time):");
            var modulePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (!(name.StartsWith("ZXMAK2", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("ZX-OmniSound", StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    string path = assembly.Location;
                    if (modulePaths.Add(path)) AppendModuleHash(text, Path.GetFileName(path), path);
                }
                catch { text.AppendLine(name + "=unavailable"); }
            }
            try
            {
                using (var process = Process.GetCurrentProcess())
                foreach (ProcessModule module in process.Modules)
                {
                    string name = module.ModuleName;
                    if (!(name.StartsWith("ZXMAK2", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("omni_", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("ymfm_opl3.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("ymfm_opl4.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("SAASound.dll", StringComparison.OrdinalIgnoreCase))) continue;
                    if (modulePaths.Add(module.FileName)) AppendModuleHash(text, name, module.FileName);
                }
            }
            catch { text.AppendLine("Module enumeration unavailable"); }
            try
            {
                using (var process = Process.GetCurrentProcess())
                    text.AppendLine("Process affinity mask: 0x" + process.ProcessorAffinity.ToInt64().ToString("X", CultureInfo.InvariantCulture));
            }
            catch { text.AppendLine("Process affinity mask: unavailable"); }
            text.AppendLine();
            text.AppendLine("Allowlisted configuration at start (not a VMZ export):");
            foreach (var item in _metadata) text.AppendLine(item.Key + "=" + item.Value);
            if (_samples.Count != 0)
            {
                var end = _samples[_samples.Count - 1].Snapshot;
                text.AppendLine();
                text.AppendLine("Cumulative counters; all *Ticks use Stopwatch frequency:");
                foreach (DiagnosticMetric metric in Enum.GetValues(typeof(DiagnosticMetric)))
                    if ((int)metric < end.Metrics.Length)
                        text.AppendLine(metric + "=" + end.Metrics[(int)metric]);
                text.AppendLine();
                text.AppendLine("Gauge lifetime minimum / maximum / last (unobserved is not zero):");
                foreach (DiagnosticGauge gauge in Enum.GetValues(typeof(DiagnosticGauge)))
                {
                    var n = (int)gauge;
                    if (n >= end.GaugeLast.Length) continue;
                    text.AppendLine(gauge + "=" + (!end.GaugeObserved[n] ? "unobserved" :
                        end.GaugeMin[n] + " / " + end.GaugeMax[n] + " / " + end.GaugeLast[n]));
                }
                text.AppendLine("Duration histograms: capture-wide counts, bucket i is [i*0.5,(i+1)*0.5) ms; bucket 128 is >=64 ms.");
                text.AppendLine("GuestWorkHistogram=" + string.Join(",", Array.ConvertAll(end.GuestWorkHistogram, v => v.ToString(CultureInfo.InvariantCulture))));
                text.AppendLine("PcmPublishGapHistogram=" + string.Join(",", Array.ConvertAll(end.PcmPublishGapHistogram, v => v.ToString(CultureInfo.InvariantCulture))));
            }
            text.AppendLine();
            text.AppendLine("Samples.csv: counters are interval deltas, gauges are last values; empty means unobserved.");
            text.AppendLine("ProcessCpuOneCorePercent: 100% means one logical CPU; it may exceed 100%.");
            text.AppendLine("ProcessCpuMachinePercent divides this by logical CPU count. This is not whole-PC CPU usage.");
            text.AppendLine("Measured timings can overlap (SoundPush includes Mixer and SoundWait); do not add them blindly.");
            text.AppendLine("GuestWorkTicks is elapsed wall time excluding the host callback, not thread CPU time; it includes sound-chip emulation and may include OS preemption.");
            text.AppendLine("MixerTicks measures final GetBuffer mixing, not all sound synthesis. VideoPushTicks includes any video synchronization wait.");
            text.AppendLine("GuestFrameTicks is the emulated machine frame length in master tacts, not Stopwatch ticks. SyncSource: Sound=0, Video=1, Time=2, None=3.");
            text.AppendLine("Underruns during pause/menus or start/stop may be expected; notification events may coalesce. Neither count alone proves the reported music defect.");
            text.AppendLine("PcmPublishGap is the producer interval after enqueue, before Sound wait. It includes pause/menus; the first publication has no interval. It is NOT physical output latency or a GC-pause measurement.");
            text.AppendLine("VideoPresents counts completed D3D presents including repeats. VideoNewImages counts completions with a new source image. Neither measures physical scanout.");
            text.AppendLine("VideoRefreshHz is the nominal monitor rate. Compare VideoPresents per elapsed second and VideoPresentGapMicroseconds with it. Pauses and hidden windows affect the counters.");
            text.AppendLine("VideoQueueDrops counts omitted input or replaced pending frames under pressure. Explicit refreshes and Video fallback clear the queue separately.");
            text.AppendLine("VideoSyncTimeouts starts temporary timer pacing in Video sync mode only. VideoFallbackFrames counts frames paced this way.");
            text.AppendLine("Timers may run late under system load. Rates use measured intervals, not an assumed second.");
            text.AppendLine("No waveform, track name, media, ROM, file paths, username, computer name or existing logs included.");
            text.AppendLine("No automatic upload. Forced termination or power loss can interrupt report saving.");
            return text.ToString();
        }

        private static void AppendModuleHash(StringBuilder text, string name, string path)
        {
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var stream = File.OpenRead(path))
                    text.AppendLine(name + "=" + BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""));
            }
            catch { text.AppendLine(name + "=unavailable"); }
        }

        private string BuildSamples()
        {
            var text = new StringBuilder("ElapsedSeconds,IntervalSeconds,ProcessCpuOneCorePercent,ProcessCpuMachinePercent,ManagedBytes,Gen0Collections,Gen1Collections,Gen2Collections");
            var metrics = (DiagnosticMetric[])Enum.GetValues(typeof(DiagnosticMetric));
            var gauges = (DiagnosticGauge[])Enum.GetValues(typeof(DiagnosticGauge));
            foreach (var metric in metrics)
                if ((int)metric < AudioDiagnostics.MetricCount) text.Append("," + metric);
            foreach (var gauge in gauges)
                if ((int)gauge < AudioDiagnostics.GaugeCount) text.Append("," + gauge + "Last");
            text.AppendLine();
            Sample previous = null;
            foreach (var sample in _samples)
            {
                var seconds = sample.Snapshot.Seconds;
                var interval = previous == null ? 0 : seconds - previous.Snapshot.Seconds;
                var cpu = previous != null && previous.CpuTicks >= 0 && sample.CpuTicks >= previous.CpuTicks && interval > 0 ?
                    (sample.CpuTicks - previous.CpuTicks) / (double)TimeSpan.TicksPerSecond / interval * 100 : double.NaN;
                text.Append(Number(seconds) + "," + Number(interval) + "," + Number(cpu) + "," + Number(cpu / Environment.ProcessorCount));
                text.Append("," + sample.ManagedBytes);
                for (var gen = 0; gen < 3; gen++)
                    text.Append("," + (previous == null ? 0 : sample.Collections[gen] - previous.Collections[gen]));
                foreach (var metric in metrics)
                {
                    var n = (int)metric;
                    if (n < sample.Snapshot.Metrics.Length)
                        text.Append("," + (previous == null ? 0 : sample.Snapshot.Metrics[n] - previous.Snapshot.Metrics[n]));
                }
                foreach (var gauge in gauges)
                {
                    var n = (int)gauge;
                    if (n < sample.Snapshot.GaugeLast.Length)
                        text.Append("," + (sample.Snapshot.GaugeObserved[n] ? sample.Snapshot.GaugeLast[n].ToString(CultureInfo.InvariantCulture) : ""));
                }
                text.AppendLine();
                previous = sample;
            }
            return text.ToString();
        }

        private string BuildErrors()
        {
            var text = new StringBuilder();
            text.AppendLine("Sanitized diagnostic errors/counters. Existing application logs are deliberately not copied.");
            text.AppendLine("Sampler: " + (_samplerError ?? "none"));
            if (_samples.Count > 0)
            {
                var end = _samples[_samples.Count - 1].Snapshot;
                foreach (var metric in new[] { DiagnosticMetric.SoundFailures, DiagnosticMetric.SoundRecoveries,
                    DiagnosticMetric.SoundUnderruns, DiagnosticMetric.SoundWaitTimeouts, DiagnosticMetric.SoundNotificationTimeouts,
                    DiagnosticMetric.SoundPoolDrops, DiagnosticMetric.SoundUnavailable, DiagnosticMetric.SoundUnsafeSkips })
                    text.AppendLine(metric + "=" + end.Metrics[(int)metric]);
            }
            text.AppendLine("Counters alone do not prove a defective driver or insufficient CPU. Compare Samples.csv timings.");
            return text.ToString();
        }

        private static string Number(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? "" : value.ToString("0.000000", CultureInfo.InvariantCulture);
        }

        public static string SafeError(Exception ex)
        {
            return ex.GetType().Name + " (0x" + Marshal.GetHRForException(ex).ToString("X8", CultureInfo.InvariantCulture) + ")";
        }

        private static string ReadRegistry(string path, string value)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                    Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32))
                using (var key = root.OpenSubKey(path))
                {
                    var found = key == null ? null : key.GetValue(value);
                    if (found == null) return "unavailable";
                    var result = Convert.ToString(found, CultureInfo.InvariantCulture);
                    return result.Replace('\r', ' ').Replace('\n', ' ').Substring(0, Math.Min(256, result.Length));
                }
            }
            catch { return "unavailable"; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OsVersion
        {
            public int Size;
            public int Major;
            public int Minor;
            public int Build;
            public int Platform;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
        }

        [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
        private static extern int RtlGetVersion(ref OsVersion version);

        private static string WindowsVersion()
        {
            try
            {
                var version = new OsVersion { Size = Marshal.SizeOf(typeof(OsVersion)) };
                if (RtlGetVersion(ref version) == 0)
                    return version.Major + "." + version.Minor + "." + version.Build + " " + version.ServicePack;
            }
            catch { }
            return "unavailable; manifest-dependent fallback=" + Environment.OSVersion.Version;
        }
    }
}

