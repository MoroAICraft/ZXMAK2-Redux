using System;
using System.Linq;
using System.Collections.Generic;
using System.Xml;
using System.IO;
using System.Reflection;


namespace ZXMAK2.Engine
{
    public class MachinesConfig
    {
        private XmlDocument m_config = new XmlDocument();

        public void Load()
        {
            var fileName = PortablePaths.ConfigFile("machines.config");
            if (File.Exists(fileName))
            {
                Load(fileName);
            }
            else throw new FileNotFoundException("Machine templates are missing. Restore Config/machines.config.", fileName);
        }

        public void Load(string fileName)
        {
            m_config.Load(fileName);
            // A portable upgrade can retain the user's v116 template file. Keep it
            // byte-for-byte, including custom machines, order and default selection.
            if (m_config.DocumentElement == null) return;
            var buses = m_config.DocumentElement.ChildNodes.OfType<XmlElement>().Where(n => n.Name == "Bus");
            if (!buses.Any() || buses.Any(n => string.Equals(n.GetAttribute("profileId"), "TSConf",
                StringComparison.OrdinalIgnoreCase))) return;
            var defaults = new XmlDocument();
            using (var stream = typeof(MachinesConfig).Assembly.GetManifestResourceStream(
                "ZXMAK2.Engine.DefaultMachines.xml")) defaults.Load(stream);
            var ts = (XmlElement)defaults.SelectSingleNode("/*/Bus[@profileId='TSConf']");
            if (buses.Any(n => string.Equals(n.GetAttribute("name").Trim(),
                ts.GetAttribute("name"), StringComparison.OrdinalIgnoreCase))) return;
            m_config.DocumentElement.AppendChild(m_config.ImportNode(ts, true));
        }

        // Only add devices first introduced after the saved profile. Preserve
        // earlier removals, configured media, custom devices and the original XML.
        internal static XmlNode UpgradeTsDevices(XmlNode bus)
        {
            var mem = bus.SelectSingleNode("Device[starts-with(@type,'ZXMAK2.Hardware.TsConf.MemoryTsConf')]");
            if (mem == null) return bus;
            int version = 117;
            var marker = mem.Attributes["tsDevices"];
            if (marker != null && (!int.TryParse(marker.Value, out version) || version >= 120)) return bus;
            var result = bus.CloneNode(true);
            var defaults = new XmlDocument();
            using (var stream = typeof(MachinesConfig).Assembly.GetManifestResourceStream(
                "ZXMAK2.Engine.DefaultMachines.xml")) defaults.Load(stream);
            foreach (XmlElement dev in defaults.SelectNodes("/*/Bus[@profileId='TSConf']/Device"))
            {
                string type = dev.GetAttribute("type");
                bool devices118 = type.EndsWith(".ZsdPentEvo") || type.EndsWith(".KempstonMouseDevice") ||
                    type.EndsWith(".KempstonJoystick");
                bool devices120 = type.EndsWith(".IdePentEvo") || type.EndsWith(".BeeperPentEvo") ||
                    type.EndsWith(".CovoxMono") || type.EndsWith(".AYCHRV");
                if (!(version < 118 && devices118) && !devices120) continue;
                if (type.EndsWith(".AYCHRV") && result.ChildNodes.OfType<XmlElement>().Any(n =>
                {
                    var existing = n.GetAttribute("type").Split(',')[0].Trim();
                    return existing.EndsWith(".TurboSoundFmPro") || existing.EndsWith(".AY8910") ||
                        existing.EndsWith(".ZxOmniSoundDevice") || existing.EndsWith(".ZxmSoundCardExtreme") ||
                        existing.EndsWith(".ZxMultiSoundDevice") || existing.EndsWith(".ZxMultiSoundMaxDevice");
                })) continue;
                if (!result.ChildNodes.OfType<XmlElement>().Any(n => n.GetAttribute("type").Split(',')[0].Trim() == type))
                    result.AppendChild(bus.OwnerDocument.ImportNode(dev, true));
            }
            return result;
        }

        public IEnumerable<string> GetNames()
        {
            var names = m_config.DocumentElement.ChildNodes
                .OfType<XmlNode>()
                .Where(node => node.Name == "Bus")
                .Select(node => GetAttrString(node, "name"))
                .Where(v => !string.IsNullOrEmpty(v))
                .OrderBy(v => v, StringComparer.CurrentCultureIgnoreCase);
            return names;
        }

        public XmlNode GetConfig(string name)
        {
            var configNode = m_config.DocumentElement.ChildNodes
                .OfType<XmlNode>()
                .FirstOrDefault(node => node.Name=="Bus" && GetAttrString(node, "name")==name);
            return configNode;
        }

        public XmlNode GetDefaultConfig()
        {
            var configNode = m_config.DocumentElement.ChildNodes
                .OfType<XmlNode>()
                .FirstOrDefault(node => GetAttrBool(node, "isDefault", false));
            if (configNode != null)
            {
                return configNode;
            }
            var firstName = GetNames().FirstOrDefault();
            if (firstName == null)
            {
                return null;
            }
            return GetConfig(firstName);
        }

        private static string GetAttrString(XmlNode node, string name)
        {
            var attr = node.Attributes[name];
            if (attr == null)
            {
                return null;
            }
            return attr.InnerText;
        }

        private static bool GetAttrBool(XmlNode node, string name, bool defValue)
        {
            var attr = node.Attributes[name];
            if (attr == null)
            {
                return defValue;
            }
            return string.Compare(attr.InnerText, "true", true)==0;
        }
    }
}
