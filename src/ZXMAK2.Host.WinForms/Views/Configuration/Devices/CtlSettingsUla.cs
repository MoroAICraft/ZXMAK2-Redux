using System;
using System.Drawing;
using System.Windows.Forms;

using ZXMAK2.Engine;
using ZXMAK2.Hardware;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Engine.Entities;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Hardware.TsConf;


namespace ZXMAK2.Host.WinForms.Views.Configuration.Devices
{
    public partial class CtlSettingsUla : ConfigScreenControl
    {
        private BusManager m_bmgr;
        private IHostService m_host;
        private UlaDeviceBase m_device;

        private readonly GroupBox groupConnector = new GroupBox();
        private readonly RadioButton optStandardIde = new RadioButton();
        private readonly RadioButton optVdac2 = new RadioButton();
        private readonly RadioButton optVdac4 = new RadioButton();
        private readonly Label lblVdac4Gain = new Label();
        private readonly ComboBox cbVdac4Gain = new ComboBox();
        private readonly Label lblConnector = new Label();
        private readonly Label lblZiFi = new Label();
        private readonly ComboBox cbZiFi = new ComboBox();

        internal event EventHandler ConnectorChanged;

        internal TsHardware SelectedHardware
        {
            get
            {
                int count = (optStandardIde.Checked ? 1 : 0) + (optVdac2.Checked ? 1 : 0) + (optVdac4.Checked ? 1 : 0);
                if (count != 1) throw new InvalidOperationException("Select one IDE connector option in ULA settings.");
                if (optVdac4.Checked) return TsHardware.Vdac4;
                return optVdac2.Checked ? TsHardware.Vdac2 : TsHardware.StandardIde;
            }
        }

        private void InitializeConnectorControls()
        {
            // TS-Conf has a fixed ULA. Use the same space as the other
            // machines' ULA type and palette controls, above master volume.
            groupConnector.Name = "groupConnector";
            groupConnector.Text = "IDE Connector";
            groupConnector.Size = new Size(300, 196);
            groupConnector.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            groupConnector.TabIndex = 0;
            groupConnector.Visible = false;
            AddConnector(optStandardIde, "optStandardIde", "Standard IDE (HDD / CD-ROM)", 0);
            AddConnector(optVdac2, "optVdac2", "VDAC2 (FT812)", 1);
            AddConnector(optVdac4, "optVdac4", "VDAC4 (TS-Conf / FT812)", 2);
            lblVdac4Gain.Name = "lblVdac4Gain";
            lblVdac4Gain.Text = "VDAC4 audio (JP5/JP6)";
            lblVdac4Gain.Location = new Point(10, 106);
            lblVdac4Gain.AutoSize = true;
            lblVdac4Gain.TabIndex = 3;
            cbVdac4Gain.Name = "cbVdac4Gain";
            cbVdac4Gain.AccessibleName = "VDAC4 audio gain (JP5/JP6)";
            cbVdac4Gain.Location = new Point(144, 102);
            cbVdac4Gain.Size = new Size(146, 21);
            cbVdac4Gain.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            cbVdac4Gain.DropDownStyle = ComboBoxStyle.DropDownList;
            cbVdac4Gain.Items.AddRange(new object[] { "0 dB (27k)", "+3.5 dB (15k)", "+6 dB (9k1)" });
            cbVdac4Gain.TabIndex = 4;
            groupConnector.Controls.Add(lblVdac4Gain);
            groupConnector.Controls.Add(cbVdac4Gain);
            lblConnector.Name = "lblConnector";
            lblConnector.Location = new Point(10, 132);
            lblConnector.Size = new Size(280, 59);
            lblConnector.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lblConnector.TabIndex = 5;
            groupConnector.Controls.Add(lblConnector);
            Controls.Add(groupConnector);
            lblZiFi.Text = "ZiFi (UART)";
            lblZiFi.AutoSize = true;
            lblZiFi.Location = new Point(10, 205);
            lblZiFi.Visible = false;
            cbZiFi.Name = "cbZiFi";
            cbZiFi.AccessibleName = "ZiFi network access";
            cbZiFi.DropDownStyle = ComboBoxStyle.DropDownList;
            cbZiFi.Items.AddRange(new object[] { "Off", "Local test (PC)", "Internet (TCP)" });
            cbZiFi.Location = new Point(144, 201);
            cbZiFi.Size = new Size(146, 21);
            cbZiFi.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            cbZiFi.TabIndex = 1;
            cbZiFi.Visible = false;
            Controls.Add(lblZiFi);
            Controls.Add(cbZiFi);
        }

        private void AddConnector(RadioButton radio, string name, string text, int index)
        {
            radio.Name = name;
            radio.Text = text;
            radio.Location = new Point(10, 25 + index * 27);
            radio.AutoSize = true;
            radio.TabIndex = index;
            radio.UseVisualStyleBackColor = true;
            radio.CheckedChanged += Connector_CheckedChanged;
            groupConnector.Controls.Add(radio);
        }

        private void Connector_CheckedChanged(object sender, EventArgs e)
        {
            if (!((RadioButton)sender).Checked) return;
            lblZiFi.Text = optVdac4.Checked ? "ZiFi (UART + SPI)" : "ZiFi (UART)";
            lblVdac4Gain.Enabled = cbVdac4Gain.Enabled = optVdac4.Checked;
            lblConnector.Text = (!optStandardIde.Checked
                ? "HDD and CD-ROM are disabled.\r\nSD works. Drive settings are kept."
                : "HDD and CD-ROM are available.\r\nSD works in all three modes.") +
                "\r\nConnector or ZiFi change restarts TS-Conf.";
            var changed = ConnectorChanged;
            if (changed != null) changed(this, EventArgs.Empty);
        }

        public CtlSettingsUla()
        {
            InitializeComponent();
        }

        private void BindTypeList()
        {
            cbxType.Items.Clear();
            bool ts = m_device is UlaTsConf;
            cbxType.Enabled = !ts;
            foreach (var bdd in DeviceEnumerator.SelectByType<IUlaDevice>())
            {
                if ((bdd.Type == typeof(UlaTsConf)) != ts) continue;
                cbxType.Items.Add(bdd);
            }
            cbxType.Sorted = true;
        }

        public void Init(BusManager bmgr, IHostService host, UlaDeviceBase device)
        {
            m_bmgr = bmgr;
            m_host = host;
            m_device = device;
            BindTypeList();
            trkMasterVolume.Value = Math.Max(
                trkMasterVolume.Minimum,
                Math.Min(trkMasterVolume.Maximum, m_bmgr.MasterVolume));
            UpdateMasterVolumeLabel();

            cbxType.SelectedIndex = -1;
            if (m_device != null)
            {
                for (int i = 0; i < cbxType.Items.Count; i++)
                {
                    var bdd = (BusDeviceDescriptor)cbxType.Items[i];
                    if (m_device.GetType() == bdd.Type)
                    {
                        cbxType.SelectedIndex = i;
                        break;
                    }
                }
            }
            var pentEvo = m_device as UlaPentEvo;
            var ts = m_device is UlaTsConf ? bmgr.FindDevice<MemoryTsConf>() : null;
            groupBox.Visible = ts == null;
            groupConnector.Visible = ts != null;
            lblZiFi.Visible = cbZiFi.Visible = ts != null;
            if (ts != null)
            {
                cbZiFi.SelectedIndex = (int)ts.Network;
                cbVdac4Gain.SelectedIndex = (ts.Vdac4GainPercent - 100) / 50;
                optStandardIde.Checked = ts.UsesStandardIde;
                optVdac2.Checked = ts.Hardware == TsHardware.Vdac2;
                optVdac4.Checked = ts.Hardware == TsHardware.Vdac4;
            }
            chkUlaPlus.Checked = pentEvo != null && pentEvo.UlaPlusEnabled;
            UpdateUlaPlusAvailability();
        }

        public void Init(BusManager bmgr, IHostService host, UlaPentEvo device)
        {
            Init(bmgr, host, (UlaDeviceBase)device);
        }

        public override void Apply()
        {
            m_bmgr.MasterVolume = trkMasterVolume.Value;
            // v84 uses the accepted v82 output. Old XML remains readable,
            // but applying current settings must not retain a hidden v81 mode.
            m_bmgr.UseLegacyAudioMix = false;
            var bdd = (BusDeviceDescriptor)cbxType.SelectedItem;

            var ula = (IUlaDevice)Activator.CreateInstance(bdd.Type);
            var oldUla = m_bmgr.FindDevice<IUlaDevice>();
            if (oldUla != null && oldUla.GetType() == ula.GetType())
            {
                if (oldUla is UlaTsConf)
                {
                    var ts = m_bmgr.FindDevice<MemoryTsConf>();
                    ts.SetHardware(SelectedHardware);
                    ts.SetZiFi((ZiFiMode)cbZiFi.SelectedIndex);
                    ts.SetVdac4Gain(100 + 50 * cbVdac4Gain.SelectedIndex);
                }
                var pentEvo = oldUla as UlaPentEvo;
                if (pentEvo != null) pentEvo.UlaPlusEnabled = chkUlaPlus.Checked;
                Init(m_bmgr, m_host, (UlaDeviceBase)oldUla);
                return;
            }
            if (oldUla != null)
            {
                var busOldUla = (BusDeviceBase)oldUla;
                var busNewUla = (BusDeviceBase)ula;
                if (busOldUla != null)
                {
                    m_bmgr.Remove(busOldUla);
                    ula.PortFE = oldUla.PortFE;
                }
                m_bmgr.Add(busNewUla);
            }
            var newPentEvo = ula as UlaPentEvo;
            if (newPentEvo != null) newPentEvo.UlaPlusEnabled = chkUlaPlus.Checked;
            Init(m_bmgr, m_host, (UlaDeviceBase)ula);
        }

        private void cbxType_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateUlaPlusAvailability();
        }

        private void UpdateUlaPlusAvailability()
        {
            var descriptor = cbxType.SelectedItem as BusDeviceDescriptor;
            chkUlaPlus.Enabled = descriptor != null && descriptor.Type == typeof(UlaPentEvo);
            lblUlaPlus.Enabled = chkUlaPlus.Enabled;
        }

        private void trkMasterVolume_ValueChanged(object sender, EventArgs e)
        {
            UpdateMasterVolumeLabel();
        }

        private void UpdateMasterVolumeLabel()
        {
            lblMasterPercent.Text = trkMasterVolume.Value + "%";
        }
    }
}
