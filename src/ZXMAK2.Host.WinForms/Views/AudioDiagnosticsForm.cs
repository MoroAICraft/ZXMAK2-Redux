using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using ZXMAK2.Host.WinForms.Services;

namespace ZXMAK2.Host.WinForms.Views
{
    /// <summary>Modeless: observing playback must not stop the emulated machine.</summary>
    public sealed class AudioDiagnosticsForm : Form
    {
        private readonly AudioDiagnosticReport _report;
        private readonly Func<IDictionary<string, string>> _metadata;
        private readonly Button _record = new Button();
        private readonly Button _stop = new Button();
        private readonly Button _open = new Button();
        private readonly Label _status = new Label();
        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();

        public AudioDiagnosticsForm(AudioDiagnosticReport report, Func<IDictionary<string, string>> metadata)
        {
            _report = report;
            _metadata = metadata;
            Text = AudioDiagnosticReport.DiagnosticTitle;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(550, 225);
            MinimumSize = new Size(560, 260);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            var instructions = new Label
            {
                AutoSize = false, Location = new Point(14, 14), Size = new Size(520, 55),
                Text = "Start the problem music first, then click Record.\r\nPlayback continues. Recording stops automatically after 60 seconds.\r\nNo music, disks, personal file paths or existing logs are included."
            };
            _record.Text = "Record diagnostics (60 sec)";
            _record.SetBounds(14, 80, 205, 34);
            _stop.Text = "Stop && save";
            _stop.SetBounds(229, 80, 135, 34);
            _open.Text = "Open folder";
            _open.SetBounds(374, 80, 160, 34);
            _status.SetBounds(14, 128, 520, 84);
            _status.AutoEllipsis = true;
            Controls.AddRange(new Control[] { instructions, _record, _stop, _open, _status });
            _record.Click += Record;
            _stop.Click += (sender, args) => { if (_report.IsRecording) _report.Stop(); else _report.RetrySave(); UpdateState(); };
            _open.Click += OpenFolder;
            // Only presentation uses the UI timer. Capture and automatic stop use
            // a Threading.Timer and therefore do not depend on UI responsiveness.
            _uiTimer.Interval = 250;
            _uiTimer.Tick += (sender, args) => UpdateState();
            _uiTimer.Start();
            UpdateState();
        }

        private void Record(object sender, EventArgs args)
        {
            try
            {
                _report.Start(_metadata == null ? null : _metadata());
                UpdateState();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Cannot start diagnostics: " + AudioDiagnosticReport.SafeError(ex),
                    "Audio diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void UpdateState()
        {
            var recording = _report.IsRecording;
            var saving = _report.IsSaving;
            var error = _report.Error;
            var path = _report.ReportPath;
            _record.Enabled = !recording && !saving;
            _stop.Enabled = recording || (!saving && error != null);
            _stop.Text = error == null ? "Stop && save" : "Retry save";
            _open.Enabled = !saving && path != null;
            if (recording)
                _status.Text = "Recording: " + _report.RemainingSeconds + " seconds left.\r\nKeep the slow music playing. Do not record a screen video during this test.";
            else if (saving)
                _status.Text = "Saving a small diagnostic ZIP inside the emulator folder...";
            else if (error != null)
                _status.Text = "Could not save: " + error + ".\r\nCheck free space and write access to the emulator folder, then Retry save.";
            else if (path != null)
                _status.Text = "Ready. Click Open folder and send this ZIP:\r\n" + Path.GetFileName(path);
            else
                _status.Text = "Ready to record.\r\nYou can return to the main window to control the emulated machine.";
        }

        private void OpenFolder(object sender, EventArgs args)
        {
            var path = _report.ReportPath;
            if (path == null) return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Open Data\\Logs\\AudioDiagnostics inside the emulator folder.\r\n" +
                    AudioDiagnosticReport.SafeError(ex), "Audio diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _uiTimer.Stop();
            _uiTimer.Dispose();
            _report.Stop();
            base.OnFormClosed(e);
        }
    }
}

