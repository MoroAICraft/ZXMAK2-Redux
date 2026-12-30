using ZXMAK2.Host.Interfaces;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Engine.Entities;
using System.Xml;
using ZXMAK2.Engine;
using System.Text;
using System;


namespace ZXMAK2.Hardware.General
{
    public enum KempstonButtonMapping { Standard, Reverse, Auto }

    public class KempstonMouseDevice : BusDeviceBase, IOptionalMouseDevice
    {
        #region Fields

        private IMemoryDevice m_memory;
        private bool m_noDos;
        private int m_maskX;
        private int m_portX;
        private int m_maskY;
        private int m_portY;
        private int m_maskB;
        private int m_portB;
        private IMouseState m_state;
        private int m_capture;
        private bool m_waitRelease, m_autoSelected, m_autoReverse;
        
        #endregion Fields


        public KempstonMouseDevice()
        {
            Category = BusDeviceCategory.Mouse;
            Name = "MOUSE KEMPSTON";
            Enabled = true;
            ButtonMapping = KempstonButtonMapping.Standard;

            var mask = 0xFFFF;// 0x05FF;
            m_noDos = true;
            m_maskX = mask;
            m_maskY = mask;
            m_maskB = mask;
            m_portX = 0xFBDF;
            m_portY = 0xFFDF;
            m_portB = 0xFADF;
            OnProcessConfigChange();
        }


        #region Properties

        public bool Enabled { get; private set; }
        public KempstonButtonMapping ButtonMapping { get; private set; }

        public void SetOptions(bool enabled, KempstonButtonMapping mapping)
        {
            if (!Enum.IsDefined(typeof(KempstonButtonMapping), mapping))
                throw new ArgumentOutOfRangeException("mapping");
            if (Enabled == enabled && ButtonMapping == mapping) return;
            Enabled = enabled;
            ButtonMapping = mapping;
            MouseState = null;
            OnConfigChanged();
        }

        public bool NoDos
        {
            get { return m_noDos; }
            set
            {
                m_noDos = value;
                OnConfigChanged();
            }
        }

        public int MaskX
        {
            get { return m_maskX; }
            set
            {
                m_maskX = value;
                OnConfigChanged();
            }
        }

        public int PortX
        {
            get { return m_portX; }
            set
            {
                m_portX = value;
                OnConfigChanged();
            }
        }

        public int MaskY
        {
            get { return m_maskY; }
            set
            {
                m_maskY = value;
                OnConfigChanged();
            }
        }

        public int PortY
        {
            get { return m_portY; }
            set
            {
                m_portY = value;
                OnConfigChanged();
            }
        }

        public int MaskB
        {
            get { return m_maskB; }
            set
            {
                m_maskB = value;
                OnConfigChanged();
            }
        }

        public int PortB
        {
            get { return m_portB; }
            set
            {
                m_portB = value;
                OnConfigChanged();
            }
        }

        protected override void OnConfigLoad(XmlNode node)
        {
            base.OnConfigLoad(node);
            // BusManager can reuse this object across machines. Missing fields
            // must not inherit the previous machine's TS-Conf masks or DOS gate.
            NoDos = Utils.GetXmlAttributeAsBool(node, "noDos", true);
            MaskX = Utils.GetXmlAttributeAsInt32(node, "maskX", 0xFFFF);
            PortX = Utils.GetXmlAttributeAsInt32(node, "portX", 0xFBDF);
            MaskY = Utils.GetXmlAttributeAsInt32(node, "maskY", 0xFFFF);
            PortY = Utils.GetXmlAttributeAsInt32(node, "portY", 0xFFDF);
            MaskB = Utils.GetXmlAttributeAsInt32(node, "maskB", 0xFFFF);
            PortB = Utils.GetXmlAttributeAsInt32(node, "portB", 0xFADF);
            // Through v185, the right button always drove D0. New templates
            // explicitly specify Standard. A legacy saved device keeps D0 right.
            var mapping = Utils.GetXmlAttributeAsEnum(node, "buttonMapping", KempstonButtonMapping.Reverse);
            if (!Enum.IsDefined(typeof(KempstonButtonMapping), mapping)) mapping = KempstonButtonMapping.Reverse;
            SetOptions(Utils.GetXmlAttributeAsBool(node, "enabled", true), mapping);
            MouseState = null;
        }

        protected override void OnConfigSave(XmlNode node)
        {
            base.OnConfigSave(node);
            Utils.SetXmlAttribute(node, "noDos", NoDos);
            Utils.SetXmlAttribute(node, "maskX", MaskX);
            Utils.SetXmlAttribute(node, "portX", PortX);
            Utils.SetXmlAttribute(node, "maskY", MaskY);
            Utils.SetXmlAttribute(node, "portY", PortY);
            Utils.SetXmlAttribute(node, "maskB", MaskB);
            Utils.SetXmlAttribute(node, "portB", PortB);
            Utils.SetXmlAttribute(node, "enabled", Enabled);
            Utils.SetXmlAttribute(node, "buttonMapping", ButtonMapping.ToString());
        }


        protected override void OnProcessConfigChange()
        {
            base.OnProcessConfigChange();

            // update description...
            var builder = new StringBuilder();
            builder.Append("KEMPSTON MOUSE");
            builder.Append(Enabled ? " — " + ButtonMapping : " — Off");
            builder.Append(Environment.NewLine);
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("NoDos: {0}", NoDos));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("MaskX:  #{0:X4}", MaskX));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("MaskY:  #{0:X4}", MaskY));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("MaskB:  #{0:X4}", MaskB));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("PortX:  #{0:X4}", PortX));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("PortY:  #{0:X4}", PortY));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("PortB:  #{0:X4}", PortB));
            builder.Append(Environment.NewLine);
            builder.Append(Environment.NewLine);
            Description = builder.ToString();
        }

        #endregion Properties


        #region IBusDevice Members

        public override void BusInit(IBusManager bmgr)
        {
            m_memory = m_noDos ? bmgr.FindDevice<IMemoryDevice>() : null;
            bmgr.Events.SubscribeRdIo(MaskB, PortB & MaskB, ReadPortBtn);
            bmgr.Events.SubscribeRdIo(MaskX, PortX & MaskX, ReadPortX);
            bmgr.Events.SubscribeRdIo(MaskY, PortY & MaskY, ReadPortY);
        }

        public override void BusConnect()
        {
        }

        public override void BusDisconnect()
        {
            MouseState = null;
            m_memory = null;
        }

        #endregion


        #region IMouseDevice Members

        public IMouseState MouseState
        {
            get { return m_state; }
            set
            {
                m_state = Enabled ? value : null;
                var captured = m_state as ICapturedMouseState;
                int id = m_state == null ? 0 : captured == null ? -1 : captured.CaptureId;
                if (m_capture != id)
                {
                    m_capture = id;
                    m_waitRelease = true;
                    m_autoSelected = m_autoReverse = false;
                }
                if (id == 0 || ButtonMapping != KempstonButtonMapping.Auto || m_autoSelected) return;

                // Choose once per capture on a sampled edge, not on port reads.
                // Ignore the double-click that acquired the mouse. A chord must
                // be fully released before either button can become primary.
                int pair = m_state.Buttons & 3;
                if (pair == 0) m_waitRelease = false;
                else if (pair == 3) m_waitRelease = true;
                else if (!m_waitRelease)
                {
                    m_autoSelected = true;
                    m_autoReverse = pair == 2;
                }
            }
        }
		
        #endregion


        #region Private

        private void ReadPortBtn(ushort addr, ref byte value, ref bool handled)
        {
            if (!Enabled || handled || (m_memory != null && m_memory.DOSEN))
                return;
            handled = true;

            var b = m_state == null ? 0 : m_state.Buttons;
            var captured = m_state as ICapturedMouseState;
            if (m_capture == 0 || (captured != null && captured.CaptureId != m_capture)) b = 0;
            if (ButtonMapping == KempstonButtonMapping.Auto && !m_autoSelected) b &= ~3;
            if (ButtonMapping == KempstonButtonMapping.Reverse || m_autoReverse)
                b = ((b & 1) << 1) | ((b & 2) >> 1) | (b & 0xFC);
            value = (byte)(b ^ 0xFF);
        }

        private void ReadPortX(ushort addr, ref byte value, ref bool handled)
        {
            if (!Enabled || handled || (m_memory != null && m_memory.DOSEN))
                return;
            handled = true;
			
            var x = MouseState != null ? MouseState.X : 0;
            value = (byte)(x / 3);			//  Kempston mouse X        
        }

        private void ReadPortY(ushort addr, ref byte value, ref bool handled)
        {
            if (!Enabled || handled || (m_memory != null && m_memory.DOSEN))
                return;
            handled = true;
			
            var y = MouseState != null ? MouseState.Y : 0;
			value = (byte)(-y / 3);			//	Kempston mouse Y
        }

        #endregion
    }
}
