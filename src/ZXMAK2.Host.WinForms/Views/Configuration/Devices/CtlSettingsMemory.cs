using System;
using ZXMAK2.Hardware;
using ZXMAK2.Hardware.TsConf;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Engine.Entities;


namespace ZXMAK2.Host.WinForms.Views.Configuration.Devices
{
    public partial class CtlSettingsMemory : ConfigScreenControl
    {
        private BusManager m_bmgr;
        private IHostService m_host;
        private IMemoryDevice m_device;

        public CtlSettingsMemory()
        {
            InitializeComponent();
        }

        private void BindTypeList()
        {
            cbxType.Items.Clear();
            bool ts = m_device is MemoryTsConf;
            cbxType.Enabled = !ts;
            foreach (var bdd in DeviceEnumerator.SelectByType<IMemoryDevice>())
            {
                if ((bdd.Type == typeof(MemoryTsConf)) != ts) continue;
                cbxType.Items.Add(bdd);
            }
            cbxType.Sorted = true;

            cbxRomSet.Items.Clear();
            cbxRomSet.Enabled = !ts;
            lblRomSet.Text = ts ? "Hardware configuration" : "ROM-set:";
            if (ts)
            {
                cbxRomSet.Items.Add("Standard IDE (BIOS test)");
                cbxRomSet.SelectedIndex = 0;
                return;
            }
            foreach (var name in RomPack.GetRomSetNames())
            {
                cbxRomSet.Items.Add(name);
            }
            cbxRomSet.Sorted = true;
        }

        public void Init(BusManager bmgr, IHostService host, IMemoryDevice device)
        {
            m_bmgr = bmgr;
            m_host = host;
            m_device = device;
            BindTypeList();

            var busDevice = (BusDeviceBase)device;
            cbxType.SelectedIndex = -1;
            if (busDevice != null)
            {
                for (var i = 0; i < cbxType.Items.Count; i++)
                {
                    var bdd = (BusDeviceDescriptor)cbxType.Items[i];
                    if (busDevice.GetType() == bdd.Type)
                    {
                        cbxType.SelectedIndex = i;
                        break;
                    }
                }
            }
            cbxType_SelectedIndexChanged(this, EventArgs.Empty);
        }

        public override void Apply()
        {
            if (m_device is MemoryTsConf) return;
            var bdd = (BusDeviceDescriptor)cbxType.SelectedItem;

            var memory = m_bmgr.FindDevice<IMemoryDevice>();
            if (memory != null && 
                memory.GetType() != bdd.Type)
            {
                m_bmgr.Remove((BusDeviceBase)memory);
                memory = (IMemoryDevice)Activator.CreateInstance(bdd.Type);
                m_bmgr.Add((BusDeviceBase)memory);
            }
            var memoryBase = memory as MemoryBase;
            if (memoryBase != null && cbxRomSet.SelectedItem!=null)
            {
                memoryBase.RomSetName = (String)cbxRomSet.SelectedItem;
            }
            Init(m_bmgr, m_host, memory);
        }

        private void cbxType_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (m_device is MemoryTsConf)
            {
                lblRomSet.Visible = cbxRomSet.Visible = true;
                return;
            }
            var bdd = (BusDeviceDescriptor)cbxType.SelectedItem;

            if (bdd==null || 
                !typeof(MemoryBase).IsAssignableFrom(bdd.Type))
            {
                lblRomSet.Visible = false;
                cbxRomSet.Visible = false;
                return;
            }
            lblRomSet.Visible = cbxRomSet.Visible = true;
            MemoryBase memory = null;
            if (bdd.Type == m_device.GetType())
            {
                memory = (MemoryBase)m_device;
            }
            if (memory == null)
            {
                memory = (MemoryBase)Activator.CreateInstance(bdd.Type);
            }
            cbxRomSet.SelectedIndex = -1;
            for (var i = 0; i < cbxRomSet.Items.Count; i++)
            {
                if (string.Compare(memory.RomSetName, (String)cbxRomSet.Items[i], true) == 0)
                {
                    cbxRomSet.SelectedIndex = i;
                    break;
                }
            }
        }
    }
}
