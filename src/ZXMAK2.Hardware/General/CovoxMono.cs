using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Engine.Entities;
using System.Xml;
using ZXMAK2.Engine;
using System;
using System.Text;


namespace ZXMAK2.Hardware.General
{
    public class CovoxMono : SoundDeviceBase
    {
        private const int BaseConfOutputCalibrationPercent = 55;
        private IMemoryDevice m_memory;
        private Evo.ZxmSoundCardExtreme m_extreme;
        private bool m_noDos;
        private int m_mask;
        private int m_port;
        private int m_gain;

        
        public CovoxMono()
        {
            Category = BusDeviceCategory.Sound;
            Name = "COVOX MONO";

            m_noDos = true;
            m_mask = 0xFF;      // pentagon config by default
            m_port = 0xFB;
            m_gain = 100;
            OnProcessConfigChange();
        }

        
        #region Properties

        public bool NoDos
        {
            get { return m_noDos; }
            set
            {
                m_noDos = value;
                OnConfigChanged();
            }
        }

        public int Mask
        {
            get { return m_mask; }
            set
            {
                m_mask = value;
                OnConfigChanged();
            }
        }

        public int Port
        {
            get { return m_port; }
            set
            {
                m_port = value;
                OnConfigChanged();
            }
        }

        public int Gain
        {
            get { return m_gain; }
            set
            {
                m_gain = Math.Max(0, Math.Min(200, value));
                OnConfigChanged();
            }
        }

        // Covox is intentionally calibrated with a 0..200% user scale so
        // the normal 100% level is at the centre of the slider.  This keeps
        // the safe default separate from the optional extra headroom.
        protected override int MaximumVolume
        {
            get { return 200; }
        }

        protected override void OnConfigLoad(XmlNode node)
        {
            base.OnConfigLoad(node);
            NoDos = Utils.GetXmlAttributeAsBool(node, "noDos", NoDos);
            Mask = Utils.GetXmlAttributeAsInt32(node, "mask", Mask);
            Port = Utils.GetXmlAttributeAsInt32(node, "port", Port);
            var savedGain = Utils.GetXmlAttributeAsInt32(node, "gain", Gain);
            // Build 63 accidentally shipped 145% as its default calibration.
            // Repair that exact legacy value while keeping intentional custom
            // gain settings intact.
            Gain = savedGain == 145 ? 100 : savedGain;
        }

        protected override void OnConfigSave(XmlNode node)
        {
            base.OnConfigSave(node);
            Utils.SetXmlAttribute(node, "noDos", NoDos);
            Utils.SetXmlAttribute(node, "mask", Mask);
            Utils.SetXmlAttribute(node, "port", Port);
            Utils.SetXmlAttribute(node, "gain", Gain);
        }


        protected override void OnProcessConfigChange()
        {
            base.OnProcessConfigChange();

            // process Volume change...
            var calibration = !NoDos && Mask == 0xFF && Port == 0xFB
                ? BaseConfOutputCalibrationPercent : 100;
            m_mult = (int)((long)ushort.MaxValue * Volume * Gain *
                calibration / (100L * 100 * 100 * 0xFF));

            // update description...
            var builder = new StringBuilder();
            builder.Append("COVOX MONO");
            builder.Append(Environment.NewLine);
            builder.Append("PENTAGON-type 8 bit mono covox");
            builder.Append(Environment.NewLine);
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("NoDos: {0}", NoDos));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("Mask:  #{0:X4}", Mask));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("Port:  #{0:X4}", Port));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("Volume:  {0}% (100% = centre)", Volume));
            builder.Append(Environment.NewLine);
            builder.Append(string.Format("Gain:  {0}%", Gain));
            if (calibration != 100)
            {
                builder.Append(Environment.NewLine);
                builder.Append(string.Format("BaseConf output:  {0}%", calibration));
            }
            builder.Append(Environment.NewLine);
            builder.Append(Environment.NewLine);
            Description = builder.ToString();
        }

        #endregion Properties


        #region IBusDevice

        public override void BusInit(IBusManager bmgr)
        {
            base.BusInit(bmgr);
            m_memory = m_noDos ? bmgr.FindDevice<IMemoryDevice>() : null;
            m_extreme = bmgr.FindDevice<Evo.ZxmSoundCardExtreme>();
            //bmgr.SubscribeWrIo(0x0004, 0x00FB & 0x0004, WritePort);
            bmgr.Events.SubscribeWrIo(Mask, Port & Mask, WritePort);
        }

        #endregion

        private int m_mult = 0;


        private void WritePort(ushort addr, byte value, ref bool handled)
        {
            // The standalone emulator Covox is redundant on ports owned by
            // an installed Extreme DAC. Do not mix the same sample twice.
            if (m_extreme != null && m_extreme.RespondsToDacWrite(addr)) return;
            if (handled || (m_memory != null && m_memory.DOSEN))
                return;
            handled = true;

            var dac = (ushort)Math.Min(ushort.MaxValue, value * (long)m_mult);
            UpdateDac(dac, dac);
        }
    }
}
