using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using ZXMAK2.Host.Services;

namespace ZXMAK2.Host.WinForms.Views
{
    public partial class MainView
    {
        private ToolStripMenuItem _recordToggle, _recordSettings, _recordIndicator;
        private RecordingButton _recordButton;
        private FrameRecorder _recorder;
        private Task _recordFinish;
        private int _recordFormat, _recordSize, _recordSidecar;

        private void InitializeRecording()
        {
            ReadRecordingOptions();
            _recordToggle = new ToolStripMenuItem("Start recording", null, delegate { ToggleRecording(); })
            {
                ShortcutKeys = Keys.Control | Keys.F9
            };
            _recordSettings = new ToolStripMenuItem("Recording settings...", null, delegate { EditRecordingOptions(); });
            var folder = new ToolStripMenuItem("Open recordings folder", null, delegate
            {
                try
                {
                    Process.Start(new ProcessStartInfo(PortablePaths.DataDirectory("Recordings")) { UseShellExecute = true });
                }
                catch (Exception ex) { RecordingProblem(ex.Message); }
            });
            int index = menuFile.DropDownItems.IndexOf(menuFileSeparator);
            menuFile.DropDownItems.Insert(index++, new ToolStripSeparator());
            menuFile.DropDownItems.Insert(index++, _recordToggle);
            menuFile.DropDownItems.Insert(index++, _recordSettings);
            menuFile.DropDownItems.Insert(index, folder);
            _recordIndicator = new ToolStripMenuItem("● REC", null, delegate { ToggleRecording(); })
            {
                Alignment = ToolStripItemAlignment.Right, ForeColor = Color.Firebrick,
                ToolTipText = "Stop recording (Ctrl+F9)", Available = false
            };
            mnuStrip.Items.Add(_recordIndicator);
            _recordButton = new RecordingButton();
            _recordButton.Click += delegate { _recordToggle.PerformClick(); };
            _recordButton.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right && _recordSettings.Enabled &&
                    new Rectangle(Point.Empty, _recordButton.Size).Contains(e.Location))
                    _recordSettings.PerformClick();
            };
            tbrStrip.Items.Insert(tbrStrip.Items.IndexOf(tbrButtonSave) + 1, _recordButton);
            UpdateRecordingControls();
        }

        // File, Ctrl+F9, the toolbar and the REC indicator all drive this one session.
        private void UpdateRecordingControls()
        {
            bool active = _recorder != null;
            bool saving = _recordFinish != null;
            string action = active ? "Stop recording" : "Start recording";
            string hint = saving ? "Saving recording..." : action + " (Ctrl+F9)";
            _recordToggle.Text = action;
            _recordToggle.Enabled = !saving;
            _recordSettings.Enabled = !active;
            _recordIndicator.Text = saving ? "Saving..." : "● REC";
            _recordIndicator.ToolTipText = hint;
            _recordIndicator.Enabled = !saving;
            _recordIndicator.Available = active;
            _recordButton.SetState(active, saving, hint);
        }

        private sealed class RecordingButton : ToolStripButton
        {
            private readonly Bitmap _ready = DrawIcon(false, false);
            private readonly Bitmap _stop = DrawIcon(true, false);
            private readonly Bitmap _saving = DrawIcon(true, true);

            internal RecordingButton()
            {
                Name = "tbrButtonRecord";
                DisplayStyle = ToolStripItemDisplayStyle.Image;
                AutoToolTip = false;
            }

            internal void SetState(bool active, bool saving, string hint)
            {
                Image = saving ? _saving : active ? _stop : _ready;
                Enabled = !saving;
                Text = AccessibleName = hint;
                ToolTipText = active ? hint : hint + Environment.NewLine + "Right-click for recording settings";
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    Image = null;
                    _ready.Dispose();
                    _stop.Dispose();
                    _saving.Dispose();
                }
                base.Dispose(disposing);
            }

            // Match the small bevel and highlight on the 32-pixel file and VM icons.
            private static Bitmap DrawIcon(bool square, bool saving)
            {
                var image = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(image))
                using (var shape = new GraphicsPath())
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    var bounds = square ? new Rectangle(4, 4, 23, 23) : new Rectangle(1, 1, 29, 29);
                    if (square)
                    {
                        shape.AddArc(4, 4, 5, 5, 180, 90);
                        shape.AddArc(22, 4, 5, 5, 270, 90);
                        shape.AddArc(22, 22, 5, 5, 0, 90);
                        shape.AddArc(4, 22, 5, 5, 90, 90);
                        shape.CloseFigure();
                    }
                    else shape.AddEllipse(bounds);
                    var top = !square ? Color.FromArgb(255, 74, 59) : saving ? Color.Silver : Color.FromArgb(76, 80, 84);
                    var bottom = !square ? Color.FromArgb(192, 4, 7) : saving ? Color.Gray : Color.Black;
                    using (var shade = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical))
                    using (var edge = new Pen(!square ? Color.FromArgb(163, 13, 8) : bottom))
                    using (var shine = new Pen(Color.FromArgb(155, Color.White)))
                    {
                        g.FillPath(shade, shape);
                        g.DrawPath(edge, shape);
                        if (square) g.DrawLine(shine, 6, 5, 25, 5);
                        else g.DrawArc(shine, 2, 2, 27, 27, 198, 144);
                    }
                    if (!square)
                    {
                        // A vector letter avoids font and DPI dependencies in the toolbar.
                        using (var letter = new GraphicsPath(FillMode.Alternate))
                        {
                            letter.AddLine(10, 24, 10, 8);
                            letter.AddLine(10, 8, 17, 8);
                            letter.AddBezier(17, 8, 24, 8, 24, 16, 19, 17.5f);
                            letter.AddLine(19, 17.5f, 23, 24);
                            letter.AddLine(23, 24, 18.5f, 24);
                            letter.AddLine(18.5f, 24, 15, 18);
                            letter.AddLine(15, 18, 14, 18);
                            letter.AddLine(14, 18, 14, 24);
                            letter.CloseFigure();
                            letter.AddLine(14, 11, 17, 11);
                            letter.AddBezier(17, 11, 19.5f, 11, 19.5f, 15, 17, 15);
                            letter.AddLine(17, 15, 14, 15);
                            letter.CloseFigure();
                            g.FillPath(Brushes.White, letter);
                        }
                    }
                }
                return image;
            }
        }

        internal static string FindRecordingEncoder()
        {
            // Never run an executable from a mounted card or a document's working directory.
            string local = Path.Combine(PortablePaths.Root, "Lib", "FFmpeg", "ffmpeg.exe");
            if (File.Exists(local)) return local;
            foreach (string root in new[] { Environment.GetEnvironmentVariable("ProgramW6432"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                if (String.IsNullOrEmpty(root) || !Path.IsPathRooted(root)) continue;
                foreach (string sub in new[] { @"FFmpeg\bin", "Virtual Desktop Streamer" })
                {
                    string candidate = Path.Combine(root, sub, "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        private static int Option(XmlElement root, string key, int limit)
        {
            int value;
            return Int32.TryParse(root.GetAttribute(key), out value) && value >= 0 && value <= limit ? value : 0;
        }

        private void ReadRecordingOptions()
        {
            try
            {
                string path = PortablePaths.ConfigFile("recording.xml");
                if (!File.Exists(path)) return;
                var xml = new XmlDocument { XmlResolver = null };
                using (var input = XmlReader.Create(path, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4096
                })) xml.Load(input);
                var root = xml.DocumentElement;
                if (root == null || root.Name != "Recording") return;
                _recordFormat = Option(root, "Format", 3);
                _recordSize = Option(root, "Size", 2);
                _recordSidecar = Option(root, "Sidecar", 2);
            }
            catch (XmlException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void EditRecordingOptions()
        {
            if (_recorder != null) return;
            using (var box = new RecordingSettingsForm(_recordFormat, _recordSize, _recordSidecar))
            {
                if (box.ShowDialog(this) != DialogResult.OK) return;
                try { ApplyRecordingOptions(box); }
                catch (Exception ex) { RecordingProblem(ex.Message); }
            }
        }

        private void ApplyRecordingOptions(RecordingSettingsForm box)
        {
            var doc = new XmlDocument();
            var root = doc.CreateElement("Recording");
            doc.AppendChild(root);
            root.SetAttribute("Format", box.FormatIndex.ToString(CultureInfo.InvariantCulture));
            root.SetAttribute("Size", box.SizeIndex.ToString(CultureInfo.InvariantCulture));
            root.SetAttribute("Sidecar", box.SidecarIndex.ToString(CultureInfo.InvariantCulture));
            PortablePaths.WriteAtomic(PortablePaths.ConfigFile("recording.xml"), stream => doc.Save(stream));
            _recordFormat = box.FormatIndex;
            _recordSize = box.SizeIndex;
            _recordSidecar = box.SidecarIndex;
        }

        private void ToggleRecording()
        {
            if (_recordFinish != null) return;
            if (_recorder != null)
            {
                FinishRecording();
                return;
            }
            if (_host == null || _host.MediaRecorder != null) return;
            try
            {
                string ffmpeg = FindRecordingEncoder();
                if (ffmpeg == null)
                    throw new FileNotFoundException(@"Place FFmpeg and its required DLLs in Lib\FFmpeg. See Docs\Recording.txt.");
                string ext = new[] { ".mkv", ".mp4", ".wav", ".flac" }[_recordFormat];
                string file = "ZXMAK2-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ext;
                string path = Path.Combine(PortablePaths.DataDirectory("Recordings"), file);
                string extra = _recordFormat < 2 ? new[] { "", "wav", "flac" }[_recordSidecar] : "";
                _recorder = new FrameRecorder(ffmpeg, path, new[] { 1080, 720, 0 }[_recordSize], extra, true);
                _host.MediaRecorder = _recorder;
                UpdateRecordingControls();
            }
            catch (Exception ex) { RecordingProblem(ex.Message); }
        }

        private void FinishRecording()
        {
            if (_recordFinish != null || _recorder == null) return;
            var session = _recorder;
            if (_host != null && ReferenceEquals(_host.MediaRecorder, session)) _host.MediaRecorder = null;
            _recordFinish = Task.Factory.StartNew(session.Dispose, System.Threading.CancellationToken.None,
                TaskCreationOptions.None, TaskScheduler.Default);
            UpdateRecordingControls();
        }

        private void UpdateRecordingState()
        {
            if (_recorder == null) return;
            if (!_recorder.IsRecording && _recordFinish == null) FinishRecording();
            if (_recordFinish == null || !_recordFinish.IsCompleted) return;
            string error = _recordFinish.IsFaulted ? _recordFinish.Exception.GetBaseException().Message : _recorder.Error;
            string output = _recorder.OutputPath;
            _recorder = null;
            _recordFinish = null;
            UpdateRecordingControls();
            if (!String.IsNullOrEmpty(error)) RecordingProblem(error + "\n\n" + output);
        }

        private void CloseRecording()
        {
            if (_recorder == null) return;
            FinishRecording();
            try { _recordFinish.Wait(); }
            catch (AggregateException) { } // Report the root error once, as on a normal stop.
            UpdateRecordingState();
        }

        private void RecordingProblem(string message)
        {
            MessageBox.Show(IsHandleCreated ? this : null, message, "Recording",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal sealed class RecordingSettingsForm : Form
    {
        private readonly ComboBox _format, _size, _sidecar;
        internal int FormatIndex { get { return _format.SelectedIndex; } }
        internal int SizeIndex { get { return _size.SelectedIndex; } }
        internal int SidecarIndex { get { return _sidecar.SelectedIndex; } }

        internal RecordingSettingsForm(int format, int size, int sidecar)
        {
            Text = "Recording settings";
            ShowInTaskbar = ShowIcon = MaximizeBox = MinimizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Font;
            Font = SystemFonts.MessageBoxFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var layout = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                Padding = new Padding(12), ColumnCount = 2
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _format = AddChoice(layout, 0, "Format", format, "MKV  ·  Lossless video + FLAC",
                "MP4  ·  H.264 + AAC", "WAV  ·  Audio only", "FLAC  ·  Audio only");
            _size = AddChoice(layout, 1, "Video size", size, "1080p  ·  Full HD", "720p  ·  HD", "Original  ·  First frame");
            _sidecar = AddChoice(layout, 2, "Extra audio file", sidecar, "Off", "WAV", "FLAC");
            _format.SelectedIndexChanged += delegate { SetOptions(); };
            SetOptions();
            var hint = new Label
            {
                AutoSize = true, Margin = new Padding(4, 10, 4, 8),
                Text = MainView.FindRecordingEncoder() == null ?
                    @"Install FFmpeg in Lib\FFmpeg before recording." :
                    @"Ctrl+F9 starts and stops. Files go to Data\Recordings."
            };
            layout.Controls.Add(hint, 0, 3);
            layout.SetColumnSpan(hint, 2);
            var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false, Margin = new Padding(0, 7, 0, 0), Anchor = AnchorStyles.Right };
            var apply = ActionButton("Apply", DialogResult.OK);
            var cancel = ActionButton("Cancel", DialogResult.Cancel);
            actions.Controls.AddRange(new Control[] { apply, cancel });
            layout.Controls.Add(actions, 0, 4);
            layout.SetColumnSpan(actions, 2);
            Controls.Add(layout);
            AcceptButton = apply;
            CancelButton = cancel;
        }

        private void SetOptions()
        {
            _size.Enabled = _sidecar.Enabled = FormatIndex < 2;
        }

        private static Button ActionButton(string text, DialogResult result)
        {
            return new Button { AutoSize = true, Text = text, DialogResult = result,
                Padding = new Padding(10, 2, 10, 2), UseVisualStyleBackColor = true };
        }

        private ComboBox AddChoice(TableLayoutPanel layout, int row, string label, int index, params string[] options)
        {
            var caption = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(4, 5, 15, 5) };
            int width = 0;
            foreach (var item in options) width = Math.Max(width, TextRenderer.MeasureText(item, Font).Width);
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Width = width + SystemInformation.VerticalScrollBarWidth + Font.Height * 2,
                Margin = new Padding(4, 5, 4, 5), AccessibleName = label };
            combo.Items.AddRange(options);
            combo.SelectedIndex = index;
            layout.Controls.Add(caption, 0, row);
            layout.Controls.Add(combo, 1, row);
            return combo;
        }
    }
}
