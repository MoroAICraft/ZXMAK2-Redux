using System;
using System.Drawing;
using System.Windows.Forms;
using ZXMAK2.Engine;
using ZXMAK2.Hardware.General;
using ZXMAK2.Host.Interfaces;

namespace ZXMAK2.Host.WinForms.Views.Configuration.Devices
{
    public sealed class CtlSettingsKempstonMouse : ConfigScreenControl
    {
        private readonly CheckBox enable = new CheckBox();
        private readonly Label caption = new Label();
        private readonly ComboBox mapping = new ComboBox();
        private readonly Label hint = new Label();
        private readonly Label help = new Label();
        private readonly Label ports = new Label();
        private KempstonMouseDevice device;

        public CtlSettingsKempstonMouse()
        {
            Size = new Size(284, 332);
            AutoScroll = true;
            var group = new GroupBox { Text = "Kempston Mouse", Dock = DockStyle.Fill, Padding = new Padding(9) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 6 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < layout.RowCount; i++)
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            group.Controls.Add(layout);
            Controls.Add(group);

            enable.Text = "&Enable Kempston Mouse";
            enable.AutoSize = true;
            enable.Margin = new Padding(3, 5, 3, 10);
            caption.Text = "&Button mapping";
            caption.AutoSize = true;
            mapping.AccessibleName = "Button mapping";
            mapping.DropDownStyle = ComboBoxStyle.DropDownList;
            mapping.AutoSize = true;
            mapping.Dock = DockStyle.Top;
            mapping.Items.AddRange(new object[] {
                "Standard — Left button", "Reverse — Right button", "Auto — First button pressed" });
            foreach (var label in new[] { hint, help, ports })
            {
                label.AutoSize = true;
                label.Dock = DockStyle.Top;
                label.Margin = new Padding(3, 8, 3, 5);
            }
            ports.ForeColor = SystemColors.GrayText;
            layout.Controls.Add(enable, 0, 0);
            layout.Controls.Add(caption, 0, 1);
            layout.Controls.Add(mapping, 0, 2);
            layout.Controls.Add(hint, 0, 3);
            layout.Controls.Add(help, 0, 4);
            layout.Controls.Add(ports, 0, 5);
            enable.CheckedChanged += delegate { UpdateHint(); };
            mapping.SelectedIndexChanged += delegate { UpdateHint(); };
        }

        public void Init(BusManager bus, IHostService host, KempstonMouseDevice target)
        {
            device = target;
            enable.Checked = target.Enabled;
            mapping.SelectedIndex = (int)target.ButtonMapping;
            UpdateHint();
        }

        private void UpdateHint()
        {
            if (device == null) return;
            caption.Enabled = mapping.Enabled = enable.Checked;
            help.Text = enable.Checked
                ? "Double-click the screen to capture the mouse. Press Ctrl+Alt to release it."
                : "This device will not capture the cursor. Ctrl+Alt releases a captured mouse.";
            ports.Text = string.Format("Port / mask     {0}\r\nButtons   #{1:X4} / #{2:X4}\r\nX axis      #{3:X4} / #{4:X4}\r\nY axis      #{5:X4} / #{6:X4}",
                !enable.Checked ? "Inactive" : device.NoDos ? "Off in TR-DOS" : "Enabled in TR-DOS",
                device.PortB, device.MaskB, device.PortX, device.MaskX, device.PortY, device.MaskY);
            if (!enable.Checked)
                hint.Text = "Off for this machine. The selected button mapping is retained.";
            else if (mapping.SelectedIndex == (int)KempstonButtonMapping.Auto)
                hint.Text = "After capture, release both buttons. Your first left or right click selects D0 until you release the mouse.";
            else
                hint.Text = mapping.SelectedIndex == (int)KempstonButtonMapping.Reverse
                    ? "Right sends D0, left sends D1. This is the original button order."
                    : "Left sends D0, right sends D1. Each program decides what these buttons do.";
        }

        public override void Apply()
        {
            device.SetOptions(enable.Checked, (KempstonButtonMapping)mapping.SelectedIndex);
        }
    }
}
