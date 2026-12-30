using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace ZXMAK2.Engine
{
    /// <summary>Portable machine settings. Media paths remain relative to the EXE.</summary>
    public static class MachineProfiles
    {
        public static readonly string[] StateExtensions = { ".vmz", ".cmos", ".vmide", ".nvram" };

        private static string SelectionFile
        {
            get { return Path.Combine(PortablePaths.Root, "Config", "active-machine.xml"); }
        }

        public static string GetId(XmlNode bus)
        {
            var id = bus.Attributes["profileId"];
            if (id != null && !string.IsNullOrEmpty(id.Value)) return ValidateId(id.Value);
            var name = bus.Attributes["name"];
            var machines = new MachinesConfig();
            machines.Load();
            var template = name == null ? null : machines.GetConfig(name.Value);
            if (template != null && template.Attributes["profileId"] != null)
                return ValidateId(template.Attributes["profileId"].Value);
            using (var hash = SHA256.Create())
                return "Custom-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                    name == null ? bus.OuterXml : name.Value))).Replace("-", "").Substring(0, 16);
        }

        private static string ValidateId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 80 ||
                id.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_'))
                throw new InvalidDataException("Invalid machine profile identifier.");
            return id;
        }

        public static string FileForId(string id)
        {
            var path = Path.Combine(PortablePaths.Root, "Config", ValidateId(id), "ZXMAK2.vmz");
            PortablePaths.RequireInternal(path);
            return path;
        }

        public static XmlDocument Read(string path)
        {
            var xml = new XmlDocument();
            xml.Load(path);
            if (xml.DocumentElement == null || xml.DocumentElement.Name != "VirtualMachine" ||
                xml.DocumentElement["Bus"] == null)
                throw new InvalidDataException("Invalid machine profile: " + path);
            return xml;
        }

        public static XmlDocument FromBus(XmlNode bus)
        {
            var xml = new XmlDocument();
            var root = xml.CreateElement("VirtualMachine");
            root.SetAttribute("pathsRelativeTo", "Emulator");
            xml.AppendChild(root);
            var node = (XmlElement)xml.ImportNode(bus, true);
            node.SetAttribute("profileId", GetId(bus));
            root.AppendChild(node);
            return xml;
        }

        public static string EnsureMachine(string name)
        {
            var machines = new MachinesConfig();
            machines.Load();
            var bus = machines.GetConfig(name);
            if (bus == null) throw new InvalidDataException("Machine template not found: " + name);
            var path = FileForId(GetId(bus));
            if (!File.Exists(path))
            {
                var xml = FromBus(bus);
                PortablePaths.WriteAtomic(path, stream => xml.Save(stream));
            }
            return path;
        }

        public static XmlNode LoadMachineBus(string name)
        {
            var machines = new MachinesConfig();
            machines.Load();
            var template = machines.GetConfig(name);
            if (template == null) throw new InvalidDataException("Machine template not found: " + name);
            var path = FileForId(GetId(template));
            if (!File.Exists(path)) return template.CloneNode(true);
            var bus = Read(path).DocumentElement["Bus"];
            ValidateFile(path, bus);
            return bus;
        }

        public static void ValidateFile(string path, XmlNode bus)
        {
            if (!string.Equals(Path.GetFullPath(path), FileForId(GetId(bus)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Profile file does not match its identifier.");
        }

        public static void Select(string path)
        {
            var id = GetId(Read(path).DocumentElement["Bus"]);
            ValidateFile(path, Read(path).DocumentElement["Bus"]);
            var xml = new XmlDocument();
            var root = xml.CreateElement("MachineSelection");
            root.SetAttribute("profileId", id);
            root.SetAttribute("legacyMigrationComplete", "true");
            xml.AppendChild(root);
            PortablePaths.WriteAtomic(SelectionFile, stream => xml.Save(stream));
        }

        public static string StartupFile()
        {
            if (File.Exists(SelectionFile))
            {
                var selection = new XmlDocument();
                selection.Load(SelectionFile);
                var root = selection.DocumentElement;
                if (root == null || root.Name != "MachineSelection")
                    throw new InvalidDataException("Invalid active-machine.xml. Restore its backup.");
                var path = FileForId(root.GetAttribute("profileId"));
                if (!File.Exists(path)) WriteFactoryProfile(path, root.GetAttribute("profileId"));
                return path;
            }

            var legacy = Path.Combine(PortablePaths.Root, "ZXMAK2.vmz");
            if (File.Exists(legacy))
            {
                var xml = Read(legacy);
                var id = GetId(xml.DocumentElement["Bus"]);
                var target = FileForId(id);
                var backup = Path.Combine(PortablePaths.DataDirectory(Path.Combine("Backups", "Legacy-Profiles",
                    DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8))), "ZXMAK2.vmz");
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                foreach (var extension in StateExtensions)
                {
                    var source = Path.ChangeExtension(legacy, extension);
                    if (File.Exists(source)) File.Copy(source, Path.ChangeExtension(backup, extension));
                }
                // Existing profiles win. The old complete set remains available for explicit recovery.
                if (!File.Exists(target))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    foreach (var extension in StateExtensions.Skip(1))
                    {
                        var source = Path.ChangeExtension(legacy, extension);
                        var destination = Path.ChangeExtension(target, extension);
                        if (File.Exists(source) && !File.Exists(destination)) File.Copy(source, destination);
                    }
                    xml.DocumentElement.SetAttribute("pathsRelativeTo", "Emulator");
                    xml.DocumentElement["Bus"].SetAttribute("profileId", id);
                    ImportLegacyFlash(target);
                    PortablePaths.WriteAtomic(target, stream => xml.Save(stream));
                }
                Select(target);
                Logger.Info("Legacy machine profile backed up at {0}; active profile {1}", backup, target);
                return target;
            }
            var machines = new MachinesConfig();
            machines.Load();
            var initial = machines.GetDefaultConfig();
            if (initial == null) throw new InvalidDataException("No default machine template.");
            var file = EnsureMachine(initial.Attributes["name"].Value);
            Select(file);
            return file;
        }

        public static void WriteFactoryProfile(string path, string id)
        {
            var machines = new MachinesConfig();
            machines.Load();
            var template = machines.GetNames().Select(machines.GetConfig)
                .FirstOrDefault(bus => GetId(bus) == id);
            if (template == null) throw new InvalidDataException("Factory template not found for " + id);
            var xml = FromBus(template);
            ValidateFile(path, xml.DocumentElement["Bus"]);
            PortablePaths.WriteAtomic(path, stream => xml.Save(stream));
        }

        private static void ImportLegacyFlash(string profile)
        {
            var legacy = Path.Combine(PortablePaths.Root, "Data", "State", "MoonSound");
            if (!Directory.Exists(legacy)) return;
            foreach (var file in Directory.GetFiles(legacy, "*.bin"))
            {
                PortablePaths.RequireInternal(file);
                var target = Path.Combine(Path.ChangeExtension(profile, ".flash"), "MoonSound", Path.GetFileName(file));
                PortablePaths.RequireInternal(target);
                if (!File.Exists(target))
                    PortablePaths.WriteAtomic(target, stream => { using (var input = File.OpenRead(file)) input.CopyTo(stream); });
            }
        }

        public static Dictionary<string, byte[]> Capture(string profile)
        {
            return StateExtensions.ToDictionary(extension => Path.ChangeExtension(profile, extension),
                extension => File.Exists(Path.ChangeExtension(profile, extension))
                    ? File.ReadAllBytes(Path.ChangeExtension(profile, extension)) : null);
        }

        public static void CheckWritableState(string profile)
        {
            foreach (var extension in StateExtensions)
                CheckWritableFile(Path.ChangeExtension(profile, extension));
        }

        internal static void CheckWritableSelection()
        {
            CheckWritableFile(SelectionFile);
        }

        private static void CheckWritableFile(string path)
        {
            PortablePaths.RequireInternal(path);
            if (Directory.Exists(path))
                throw new IOException("A directory occupies the profile file path: " + path);
            if (File.Exists(path))
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }

        public static void RequireStatePath(string profile, string state)
        {
            PortablePaths.RequireInternal(state);
            if (!StateExtensions.Skip(1).Any(extension => string.Equals(
                Path.ChangeExtension(profile, extension), Path.GetFullPath(state), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The device state path does not belong to the active machine profile.");
        }

        public static void Restore(Dictionary<string, byte[]> snapshot)
        {
            foreach (var pair in snapshot)
            {
                PortablePaths.RequireInternal(pair.Key);
                if (pair.Value == null) { if (File.Exists(pair.Key)) File.Delete(pair.Key); }
                else PortablePaths.WriteAtomic(pair.Key, stream => stream.Write(pair.Value, 0, pair.Value.Length));
            }
        }
    }
}
