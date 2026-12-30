// Standalone x86 integration probe. Run next to ZXMAK2.exe in a new disposable
// Clean copy, with ZXMAK2.exe.config copied to UiProbe.exe.config.
// UiProbe.exe "path\ffmpeg.exe" ["new output folder for dialog snapshots"]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ZXMAK2.Dependency;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;
using ZXMAK2.Host.WinForms.Views;

internal static class UiProbe
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Records = Path.Combine(Root, @"Data\Recordings");
    static readonly HashSet<string> Outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static string ffmpeg;
    static string snapshots;
    static Exception uiException;

    static void Check(bool ok, string detail)
    {
        if (uiException != null) throw new Exception("Unhandled WinForms event", uiException);
        if (!ok) throw new InvalidOperationException(detail);
    }

    static FieldInfo Field(object o, string name)
    {
        var field = o.GetType().GetField(name, Fields);
        if (field == null) throw new MissingFieldException(o.GetType().FullName, name);
        return field;
    }

    static T Get<T>(object instance, string name)
    {
        return (T)Field(instance, name).GetValue(instance);
    }

    static void Invoke(MainView view, string name)
    {
        var method = typeof(MainView).GetMethod(name, Fields, null, Type.EmptyTypes, null);
        if (method == null) throw new MissingMethodException(name);
        method.Invoke(view, null);
    }

    static void Snapshot(Form form, string name)
    {
        // The parent stays hidden. Create the child handles as well, or
        // WinForms only prints the window frame on an invisible desktop.
        var build = typeof(Control).GetMethod("CreateControl", BindingFlags.NonPublic |
            BindingFlags.Instance, null, new Type[] { typeof(bool) }, null);
        if (build != null) build.Invoke(form, new object[] { true });
        form.PerformLayout();
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            if (snapshots == null) return;
            using (var output = new FileStream(Path.Combine(snapshots, name + ".png"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None))
                bitmap.Save(output, ImageFormat.Png);
        }
    }

    static void Settings()
    {
        Type t = typeof(MainView).Assembly.GetType(typeof(MainView).Namespace + ".RecordingSettingsForm", true);
        using (var form = (Form)Activator.CreateInstance(t, Fields, null, new object[] { 0, 0, 0 }, null))
        {
            var format = Get<ComboBox>(form, "_format");
            var size = Get<ComboBox>(form, "_size");
            var side = Get<ComboBox>(form, "_sidecar");
            Check(format.Items.Count == 4 && size.Items.Count == 3 && side.Items.Count == 3, "Format/size/sidecar item counts");
            Check(format.SelectedIndex == 0 && size.SelectedIndex == 0 && side.SelectedIndex == 0, "Default recording selections");
            Check(format.Text.ToUpperInvariant().Contains("MKV") && size.Text.Contains("1080"), "Default MKV at 1080p");
            IntPtr handle = form.Handle;
            Check(handle != IntPtr.Zero && !form.Visible, "Settings must stay hidden");
            string[] labels = { "MKV", "MP4", "WAV", "FLAC" };
            for (int i = 0; i < labels.Length; ++i)
            {
                format.SelectedIndex = i;
                form.PerformLayout();
                Check(format.Text.ToUpperInvariant().Contains(labels[i]), "Unexpected format " + format.Text);
                Check(format.Enabled && size.Enabled == (i < 2) && side.Enabled == (i < 2), "Wrong enabled controls for " + labels[i]);
                if (i == 0 || i == 2) Snapshot(form, labels[i]);
                if (i == 1) { size.SelectedIndex = 1; side.SelectedIndex = 2; }
            }
            format.SelectedIndex = 0;
            Check(size.Enabled && side.Enabled, "Return to video did not restore controls");
            Check(!form.Visible, "Settings window shown");
            Console.WriteLine("PASS hidden settings, four formats, size and sidecar availability, DrawToBitmap");
        }
        using (var form = (Form)Activator.CreateInstance(t, Fields, null, new object[] { 1, 2, 1 }, null))
        {
            Check(Get<ComboBox>(form,"_format").SelectedIndex == 1 && Get<ComboBox>(form,"_size").SelectedIndex == 2 &&
                Get<ComboBox>(form,"_sidecar").SelectedIndex == 1, "Restoring settings");
        }
    }

    // The test replaces both device sinks. No actual display, microphone, input
    // device, sound card or user disk is used. Change the mutable host buffers
    // after delivery to ensure the recorder has already taken private copies.
    sealed class Stereo : IFrameSound
    {
        public readonly uint[] Pairs = new uint[882];
        public int SampleRate { get { return 44100; } }
        public void Refresh() { }
        public uint[] GetBuffer() { return Pairs; }
    }

    sealed class Sinks : IHostSound, IHostVideo
    {
        public FrameRecorder Recorder;
        public long Expected;
        public int Sounds, Images, Refreshes;
        public bool IsSyncSupported { get { return false; } }
        public bool IsSynchronized { get; set; }
        public int SampleRate { get { return 44100; } }
        public void Dispose() { }
        public void CancelWait() { }
        public void PushFrame(IFrameInfo info, IFrameVideo frame)
        {
            if (info.IsRefresh) { ++Refreshes; return; }
            Check(Recorder.Frames == Expected, "Host sent video before recorder");
            ++Images;
            Array.Clear(frame.Buffer, 0, frame.Buffer.Length);
        }
        public void PushFrame(IFrameInfo info, IFrameSound frame)
        {
            Check(!info.IsRefresh && Recorder.Frames == Expected, "Unexpected host audio call");
            ++Sounds;
            Array.Clear(frame.GetBuffer(), 0, frame.GetBuffer().Length);
        }
    }

    static void Feed(HostService host, Sinks sinks, FrameRecorder rec, int count)
    {
        var info = new FrameInfo(new IIconDescriptor[0], 0, 0.02, 44100, false);
        var refresh = new FrameInfo(new IIconDescriptor[0], 0, 0.02, 44100, true);
        var video = new FrameVideo(320, 240, 1f, new Rectangle(32, 24, 256, 192));
        var sound = new Stereo();
        sinks.Recorder = rec;
        sinks.Sounds = sinks.Images = sinks.Refreshes = 0;
        var clock = Stopwatch.StartNew();
        for (int f = 0; f < count; ++f)
        {
            host.PushFrame(refresh, video, null);
            host.PushFrame(refresh, video, sound);
            Check(rec.Frames == f, "Unexpected frame on refresh");
            for (int i = 0; i < video.Buffer.Length; ++i)
                video.Buffer[i] = unchecked((int)0xff408000) | (f + 32);
            for (int i = 0; i < sound.Pairs.Length; ++i)
            {
                var value = (ushort)((f * 882 + i) * 137 + 11);
                sound.Pairs[i] = value | ((uint)(ushort)(~value) << 16);
            }
            sinks.Expected = f + 1;
            host.PushFrame(info, video, sound);
            Check(rec.Error == null && rec.Frames == f + 1, "Recorder: " + rec.Error);
            Application.DoEvents();
            while (clock.ElapsedMilliseconds < (f + 1) * 20L) Thread.Sleep(1);
        }
        Check(sinks.Sounds == count && sinks.Images == count && sinks.Refreshes == 2*count, "Host delivery counts");
    }

    static void Shortcut(MainView view)
    {
        var method = typeof(MainView).GetMethod("ProcessCmdKey", Fields);
        var message = Message.Create(view.Handle, 0x100, (IntPtr)(int)Keys.F9, IntPtr.Zero);
        bool handled = (bool)method.Invoke(view, new object[] { message, Keys.Control | Keys.F9 });
        Check(handled, "Ctrl+F9 was not processed by MainView");
        var repeat = Message.Create(view.Handle, 0x100, (IntPtr)(int)Keys.F9, (IntPtr)0x40000000);
        var before = Get<Task>(view, "_recordFinish");
        handled = (bool)method.Invoke(view, new object[] { repeat, Keys.Control | Keys.F9 });
        Check(handled && before == Get<Task>(view, "_recordFinish"), "Ctrl+F9 auto-repeat toggled a second time");
    }

    static void Drain(MainView view)
    {
        var watch = Stopwatch.StartNew();
        for (;;)
        {
            Check(watch.ElapsedMilliseconds < 35000, "Timed out finishing recording");
            Application.DoEvents();
            var finish = Get<Task>(view, "_recordFinish");
            if (finish != null && !finish.IsCompleted) { Thread.Sleep(10); continue; }
            if (finish != null && finish.IsFaulted) throw finish.Exception;
            Invoke(view, "UpdateRecordingState");
            if (Get<FrameRecorder>(view, "_recorder") == null &&
                Get<ToolStripMenuItem>(view, "_recordSettings").Enabled) break;
            Thread.Sleep(10);
        }
    }

    static byte[] Decode(string application, string args)
    {
        var psi = new ProcessStartInfo(application, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        using (var proc = Process.Start(psi))
        using (var output = new MemoryStream())
        {
            proc.StandardOutput.BaseStream.CopyTo(output);
            Check(proc.WaitForExit(20000) && proc.ExitCode == 0, "Decoder failure");
            return output.ToArray();
        }
    }

    static void CheckFile(string path, int count)
    {
        Check(File.Exists(path) && new FileInfo(path).Length > 0, "Missing saved file");
        using (var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(f.ReadByte() == 0x1a && f.ReadByte() == 0x45 && f.ReadByte() == 0xdf && f.ReadByte() == 0xa3, "EBML header");
        if (ffmpeg == null) return;
        string input = "-nostdin -v error -i \"" + path + "\" ";
        var pcm = Decode(ffmpeg, input + "-map 0:a:0 -f s16le pipe:1");
        Check(pcm.Length == 882 * count * 4, "Wrong PCM length");
        for (int j = 0; j < count * 882; ++j)
        {
            var value = (ushort)(j * 137 + 11);
            if (BitConverter.ToUInt16(pcm, j*4) != value || BitConverter.ToUInt16(pcm, j*4 + 2) != (ushort)(~value))
                throw new InvalidDataException("Stereo differs at sample " + j);
        }
        var rgb = Decode(ffmpeg, input + "-map 0:v:0 -vf crop=2:2 -pix_fmt bgr24 -fps_mode passthrough -f rawvideo pipe:1");
        Check(rgb.Length == count * 12, "Wrong frame count");
        for (int f = 0; f < count; ++f)
            Check(rgb[f*12] == f + 32 && rgb[f*12+1] == 128 && rgb[f*12+2] == 64, "Frame RGB mismatch " + f);
        string probe = Path.Combine(Path.GetDirectoryName(ffmpeg), "ffprobe.exe");
        if (File.Exists(probe))
        {
            var streams = System.Text.Encoding.UTF8.GetString(Decode(probe,
                "-v error -show_entries stream=codec_name,width,height,avg_frame_rate,sample_rate,channels -of default=nw=1 \"" + path + "\""));
            foreach (string token in new[] {"codec_name=ffv1", "codec_name=flac", "width=1920", "height=1080",
                    "avg_frame_rate=50/1", "sample_rate=44100", "channels=2"})
                Check(streams.Contains(token), "Missing stream detail " + token);
        }
        Console.WriteLine("PASS decoder RGB for {0} frames and exact PCM for {1} stereo pairs",count,count*882);
    }

    static void CheckOptions(MainView view)
    {
        Type t = typeof(MainView).Assembly.GetType(typeof(MainView).Namespace + ".RecordingSettingsForm", true);
        using (var form = (Form)Activator.CreateInstance(t, Fields, null, new object[] { 1, 1, 2 }, null))
        {
            Check(((Button)form.AcceptButton).DialogResult == DialogResult.OK &&
                ((Button)form.CancelButton).DialogResult == DialogResult.Cancel, "Apply/Cancel binding");
            typeof(MainView).GetMethod("ApplyRecordingOptions", Fields).Invoke(view, new object[] { form });
        }
        Check(File.Exists(Path.Combine(Root, @"Config\recording.xml")), "Missing portable options file");
        using (var second = new MainView(Locator.Resolve<IResolver>()))
        {
            Check(Get<int>(second, "_recordSize") == 1 && Get<int>(second, "_recordFormat") == 1 &&
                Get<int>(second, "_recordSidecar") == 2, "Options not restored");
        }
        Console.WriteLine("PASS Ctrl+F9 auto-repeat, Apply/Cancel binding, save and reopen MP4/720p/FLAC");
    }

    static void ClickButton(ToolStripButton button, MouseButtons which, int xy)
    {
        // On .NET Framework OnMouseUp itself is empty. Dispatch the pair through
        // ToolStripItem so the actual Click and MouseUp events both take part.
        var args = new object[] { new MouseEventArgs(which, 1, xy, xy, 0) };
        foreach (string phase in new[] { "HandleMouseDown", "HandleMouseUp" })
            typeof(ToolStripItem).GetMethod(phase, Fields).Invoke(button, args);
    }

    static void Toolbar(MainView view, string stage, int step)
    {
        var bar = Get<ToolStrip>(view, "tbrStrip");
        var button = Get<ToolStripButton>(view, "_recordButton");
        int idx = bar.Items.IndexOf(Get<ToolStripButton>(view, "tbrButtonSave")) + 1;
        Check(idx > 0 && bar.Items[idx] == button && bar.Items[idx + 1] is ToolStripSeparator, "Toolbar order");
        Check(button.Image.Size == bar.ImageScalingSize && button.Enabled == (stage != "saving"), "Button size/state");
        string hint = stage == "saving" ? "Saving recording..." :
            (stage == "ready" ? "Start" : "Stop") + " recording (Ctrl+F9)";
        Check(button.ToolTipText.StartsWith(hint) && button.AccessibleName == hint, "Toolbar text: " + stage);
        Check(button.ToolTipText.Contains("Right-click") == (stage == "ready"), "Settings access hint");
        var picture = (Bitmap)button.Image;
        Color sample = picture.GetPixel(7, 16);
        if (stage == "ready") Check(sample.R > 175 && sample.G < 100, "Missing red button");
        if (stage == "active") Check(sample.R < 60 && sample.G < 60, "Missing black square");
        if (stage == "saving") Check(sample.R > 95 && sample.R == sample.G, "Missing grey square");
        if (snapshots != null && step == 0 && !File.Exists(Path.Combine(snapshots, stage + ".png")))
            picture.Save(Path.Combine(snapshots, stage + ".png"), ImageFormat.Png);
        // Substitute a counter for the modal settings dialog. Exercise its mouse binding
        // without interacting with a user's desktop or changing the running configuration.
        var menu = Get<ToolStripMenuItem>(view, "_recordSettings");
        int opened = 0;
        using (var testMenu = new ToolStripMenuItem("Settings", null, delegate { opened++; }))
        {
            testMenu.Enabled = menu.Enabled;
            var target = Field(view, "_recordSettings");
            target.SetValue(view, testMenu);
            try
            {
                ClickButton(button, MouseButtons.Right, 10);
                ClickButton(button, MouseButtons.Right, -5);
            }
            finally { target.SetValue(view, menu); }
        }
        Check(opened == (stage == "ready" ? 1 : 0), "Right-click in " + stage);
    }

    static void Run(MainView view, HostService host, Sinks sinks, int step)
    {
        int n = 50 + step;
        var toggle = Get<ToolStripMenuItem>(view, "_recordToggle");
        var settings = Get<ToolStripMenuItem>(view, "_recordSettings");
        var indicator = Get<ToolStripItem>(view, "_recordIndicator");
        Check(toggle.OwnerItem != null && settings.OwnerItem != null, "Missing recording menu entries");
        Check(toggle.ShortcutKeys == (Keys.Control | Keys.F9), "Missing Ctrl+F9 binding");
        Invoke(view, "UpdateRecordingState");
        Check(!indicator.Available && settings.Enabled && toggle.Enabled, "Idle UI state");
        var button = Get<ToolStripButton>(view, "_recordButton");
        Toolbar(view, "ready", step);
        if (step == 1) Shortcut(view);
        else if (step >= 3) ClickButton(button, MouseButtons.Left, 10);
        else toggle.PerformClick();
        Toolbar(view, "active", step);
        var rec = Get<FrameRecorder>(view, "_recorder");
        Check(rec != null && rec.IsRecording && Object.ReferenceEquals(host.MediaRecorder,rec), "Recorder not attached to HostService");
        string path = Path.GetFullPath(rec.OutputPath);
        Check(String.Equals(Path.GetDirectoryName(path),Records,StringComparison.OrdinalIgnoreCase) &&
            String.Equals(Path.GetExtension(path),".mkv",StringComparison.OrdinalIgnoreCase), "Wrong destination " + path);
        Check(Outputs.Add(path), "Output filename reused");
        Invoke(view, "UpdateRecordingState");
        Check(indicator.Available && indicator.Text.Contains("REC"), "Recording indicator");
        Check(toggle.Enabled && !settings.Enabled, "Settings must stay locked while recording");
        Feed(host, sinks, rec, n);
        if (step == 2) Invoke(view, "CloseRecording");
        else
        {
            if (step == 1) Shortcut(view);
            else if (step == 3) ClickButton(button, MouseButtons.Left, 10);
            else if (step == 4) indicator.PerformClick();
            else toggle.PerformClick();
            Toolbar(view, "saving", step);
            button.PerformClick();
            Check(Get<Task>(view, "_recordFinish") != null && !toggle.Enabled && !indicator.Enabled,
                "Saving must ignore duplicate stop");
            Check(host.MediaRecorder == null, "Recorder still attached after stop");
            Drain(view);
            Check(!indicator.Available && settings.Enabled && toggle.Enabled, "UI not reset after save");
        }
        Toolbar(view, "ready", step);
        Check(!rec.IsRecording && host.MediaRecorder == null, "Shutdown did not detach recorder");
        Check(rec.Error == null && rec.Frames == n, "Stop error " + rec.Error);
        Check(!view.Visible, "Main window unexpectedly visible");
        CheckFile(path, n);
        Console.WriteLine("PASS {0}: {1} frames, {2} refreshes excluded, output {3}",
            new[] { "menu start/stop", "Ctrl+F9 ProcessCmdKey twice", "active CloseRecording", "toolbar start/stop", "toolbar start/REC stop" }[step], n, 2*n, Path.GetFileName(path));
    }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            Check(File.Exists(Path.Combine(Root, "ZXMAK2.exe")) && !Directory.Exists(Records) &&
                !File.Exists(Path.Combine(Root, @"Config\recording.xml")) &&
                !Directory.Exists(Path.Combine(Root, "TestMedia")), "Use a fresh disposable Clean copy.");
            if (args.Length != 0)
            {
                ffmpeg = Path.GetFullPath(args[0]);
                Check(File.Exists(ffmpeg), "FFmpeg path is not a file.");
            }
            if (args.Length > 1)
            {
                snapshots = Path.GetFullPath(args[1]);
                Check(!Directory.Exists(snapshots), "Choose a new snapshot folder.");
                Directory.CreateDirectory(snapshots);
            }
            RuntimeHelpers.RunClassConstructor(typeof(MainView).TypeHandle);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { uiException = e.Exception; };
            var resolver = Locator.Resolve<IResolver>();
            Settings();
            using (var view = new MainView(resolver))
            {
                var sinks = new Sinks();
                var host = new HostService(sinks, sinks, null, null, null);
                host.SyncSource = SyncSource.None;
                Field(view, "_host").SetValue(view, host);
                try
                {
                    for (int step = 0; step < 5; ++step) Run(view,host,sinks,step);
                    CheckOptions(view);
                }
                finally
                {
                    if (host.MediaRecorder != null) Invoke(view, "CloseRecording");
                }
            }
            Check(Directory.GetFiles(Records).Length == 5 && Outputs.Count == 5, "Unexpected sidecar or missing output");
            Console.WriteLine("PASS toolbar order/32px, ready/active/saving, right click, tooltips, HostService and WinForms");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
