using System;
using System.IO;
using System.Linq;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Model.Disk;
using ZXMAK2.Serializers.DiskSerializers;

namespace ZXMAK2.Serializers
{
    // Host opening policy, not an extension of the guest ROM file browser.
    public static class BaseConfMedia
    {
        public const string TsFilter = "ZX Evolution TS-Conf (*.trd;*.scl;*.sna;*.z80)|*.trd;*.scl;*.sna;*.z80";
        public static bool IsTsConf(Spectrum machine)
        { return string.Equals(machine.BusManager.ProfileId, "TSConf", StringComparison.OrdinalIgnoreCase); }
        public static bool IsManaged(Spectrum machine) { return IsActive(machine) || IsTsConf(machine); }
        public static bool Supports(Spectrum machine, string path)
        {
            if (!IsTsConf(machine)) return Supports(path);
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".trd", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".scl", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".sna", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".z80", StringComparison.OrdinalIgnoreCase);
        }
        public const string Filter = "ZX Evolution BaseConf (*.trd;*.scl;*.tap;*.sna)|*.trd;*.scl;*.tap;*.sna";
        public static bool IsActive(Spectrum machine)
        { return string.Equals(machine.BusManager.Name, "ZX-Evo BSconf", StringComparison.OrdinalIgnoreCase); }
        public static bool Supports(string path)
        { return new[] { ".trd", ".scl", ".tap", ".sna" }.Contains(Path.GetExtension(path).ToLowerInvariant()); }

        // Validate and buffer before touching live media; the PC file may be
        // replaced while a drive/save dialog is open.
        public static byte[] ReadValidated(string path)
        {
            return ReadValidated(null, path);
        }

        public static byte[] ReadValidated(Spectrum machine, string path)
        {
            bool ts = machine != null && IsTsConf(machine);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            bool snapshot = ts && (ext == ".sna" || ext == ".z80");
            using (var input = new FileStream(PortablePaths.IoPath(path), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!(ts ? Supports(machine, path) : Supports(path)) || input.Length == 0 ||
                    input.Length > (snapshot ? 1024 * 1024 : 32 * 1024 * 1024))
                    throw new InvalidDataException("Unsupported or empty BaseConf file.");
                var bytes = new byte[(int)input.Length];
                var offset = 0;
                while (offset < bytes.Length)
                {
                    var count = input.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException();
                    offset += count;
                }
                if (snapshot && ext == ".z80") return ClassicZ80(bytes);
                if (snapshot && bytes.Length == 147487)
                {
                    int page = bytes[49181] & 7;
                    if ((page != 2 && page != 5) || bytes[25] > 2)
                        throw new InvalidDataException("Invalid extended SNA bank or interrupt mode.");
                    int first = page == 5 ? 27 : 16411;
                    for (int i = 0; i < 16384; ++i)
                        if (bytes[first + i] != bytes[32795 + i])
                            throw new InvalidDataException("Conflicting copies of the repeated SNA bank.");
                    return bytes;
                }
                Validate(path, bytes);
                return bytes;
            }
        }

        // Validate the full stream before a serializer can reset the running VM.
        // Emit literal pages, so the legacy reader never sees partial RLE data.
        private static void Z80Page(byte[] data, int start, int end, int length, MemoryStream target)
        {
            int p = start;
            while (p < end && length > 0)
            {
                byte value = data[p++];
                int count = 1;
                if (value == 0xed && p < end && data[p] == 0xed)
                {
                    if (end - p < 3) throw new InvalidDataException("Incomplete Z80 run.");
                    count = data[p + 1];
                    value = data[p + 2];
                    p += 3;
                    if (count == 0 || count > length) throw new InvalidDataException("Invalid Z80 run.");
                }
                length -= count;
                while (count-- > 0) target.WriteByte(value);
            }
            if (p != end || length != 0) throw new InvalidDataException("Incorrect Z80 page length.");
        }

        private static byte[] ClassicZ80(byte[] data)
        {
            if (data.Length < 30 || (data[29] & 3) == 3) throw new InvalidDataException("Invalid Z80 header.");
            if (data[12] == 255) data[12] = 1;
            using (var output = new MemoryStream(132000))
            {
                int end = data.Length;
                if ((data[6] | data[7]) != 0)
                {
                    if ((data[12] & 32) == 0)
                    {
                        if (end != 30 + 49152) throw new InvalidDataException("Invalid 48K Z80 size.");
                        return data;
                    }
                    data[12] &= 0xdf;
                    output.Write(data, 0, 30);
                    if (end >= 34 && data[end-4] == 0 && data[end-3] == 237 && data[end-2] == 237 && data[end-1] == 0)
                        end -= 4;
                    Z80Page(data, 30, end, 49152, output);
                    return output.ToArray();
                }
                if (end < 55) throw new InvalidDataException("Missing Z80 extended header.");
                int extra = data[30] | data[31] << 8;
                int p = 32 + extra;
                bool wide = data[34] == (extra == 23 ? 3 : 4);
                if ((extra != 23 && extra != 54 && extra != 55) || p > end ||
                    (!wide && data[34] != 0) || data[36] == 255 || (data[37] & 128) != 0)
                    throw new InvalidDataException("Only standard 48K and 128K Z80 snapshots are supported.");
                output.Write(data, 0, p);
                int remaining = wide ? 0x7f8 : (1 << 4) | (1 << 5) | (1 << 8);
                while (p < end)
                {
                    if (end - p < 3) throw new InvalidDataException("Truncated Z80 block header.");
                    int count = data[p] | data[p + 1] << 8;
                    int page = data[p + 2];
                    p += 3;
                    if (page > 10 || (remaining & (1 << page)) == 0)
                        throw new InvalidDataException("Duplicate or unexpected Z80 page.");
                    remaining &= ~(1 << page);
                    output.WriteByte(255);
                    output.WriteByte(255);
                    output.WriteByte((byte)page);
                    bool literal = count == 65535;
                    if (literal) count = 16384;
                    if (count > end - p) throw new InvalidDataException("Truncated Z80 data.");
                    if (literal) output.Write(data, p, count);
                    else Z80Page(data, p, p + count, 16384, output);
                    p += count;
                }
                if (remaining != 0) throw new InvalidDataException("Missing Z80 RAM pages.");
                return output.ToArray();
            }
        }

        public static void Validate(string path, byte[] data)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".trd")
            {
                if (data.Length < 4096 || data.Length > 86 * 8192 || data.Length % 256 != 0)
                    throw new InvalidDataException("Invalid TRD size (expected sector-aligned floppy image).");
            }
            else if (ext == ".scl")
            {
                if (data.Length < 9 || System.Text.Encoding.ASCII.GetString(data, 0, 8) != "SINCLAIR" ||
                    data[8] > 128 || data.Length < 9 + 14 * data[8])
                    throw new InvalidDataException("Invalid SCL directory.");
                int sectors = 0;
                for (int i = 0; i < data[8]; i++) sectors += data[9 + 14 * i + 13];
                int size = 9 + 14 * data[8] + sectors * 256;
                if (sectors > 2544 || (data.Length != size && data.Length != size + 4))
                    throw new InvalidDataException("Truncated or oversized SCL image.");
                if (data.Length == size + 4)
                {
                    uint sum = 0;
                    for (int i = 0; i < size; i++) sum += data[i];
                    if (BitConverter.ToUInt32(data, size) != sum)
                        throw new InvalidDataException("SCL checksum mismatch.");
                }
            }
            else if (ext == ".tap")
            {
                if (data.Length == 0) throw new InvalidDataException("Empty TAP file.");
                long periods = 0;
                for (int p = 0; p < data.Length; )
                {
                    if (p + 2 > data.Length) throw new InvalidDataException("Truncated TAP block header.");
                    int length = data[p] | (data[p + 1] << 8);
                    p += 2;
                    if (length < 2 || p + length > data.Length) throw new InvalidDataException("Truncated TAP block.");
                    // TAP expands into pulse lists. Tiny repeated blocks can
                    // exhaust a 32-bit process despite a small input file.
                    periods += 16L * length + (data[p] < 4 ? 8064 : 3220) + 3;
                    if (periods > 32L * 1024 * 1024)
                        throw new InvalidDataException("TAP is too large for safe pulse buffering. Split the tape into smaller images.");
                    p += length; // Do not reject intentional nonstandard tape checksums.
                }
            }
            else if (ext == ".sna")
            {
                if (data.Length != 49179 && data.Length != 131103)
                    throw new InvalidDataException("Supported SNA sizes: 49179 (48K) or 131103 (128K) bytes.");
                if (data[25] > 2) throw new InvalidDataException("Invalid SNA interrupt mode.");
                int sp = data[23] | (data[24] << 8);
                if (data.Length == 49179 && (sp < 0x4000 || sp == 0xFFFF))
                    throw new InvalidDataException("48K SNA return address is outside saved RAM.");
                if (data.Length == 131103 && ((data[49181] & 7) == 2 || (data[49181] & 7) == 5))
                    throw new InvalidDataException("This SNA uses a duplicated RAM bank variant not supported by this loader.");
            }
            else throw new InvalidDataException("BaseConf Open supports TRD, SCL, TAP and SNA only.");
        }

        private sealed class DriveChoice
        {
            public int Index;
            public string Label;
            public override string ToString() { return Label; }
        }

        // Called with VM stopped. Decode into a detached disk first so a bad
        // file/cancel cannot destroy the currently mounted disk.
        public static bool OpenDisk(Spectrum machine, string path, byte[] data, bool readOnly,
            IUserQuery query, IUserMessage message)
        {
            var controller = machine.BusManager.FindDevice<IBetaDiskDevice>();
            if (controller == null) throw new InvalidOperationException("No floppy controller in this machine.");
            var visibility = controller as IHostFloppyVisibility;
            var choices = Enumerable.Range(0, Math.Min(4, controller.FDD.Length))
                .Where(i => visibility == null || visibility.IsHostDriveVisible(i))
                .Select(i => new DriveChoice { Index = i, Label = ((char)('A' + i)) + ": " +
                    (controller.FDD[i].Present ? Path.GetFileName(controller.FDD[i].FileName) + " (replace)" : "Empty") }).ToArray();
            if (choices.Length == 0) throw new InvalidOperationException(IsTsConf(machine) ? "No physical TS-Conf drive is available." : "All physical drives are overridden by BaseConf virtual drives. Change Virtual Drive in EVO Service first.");
            var choice = choices.FirstOrDefault(c => c.Index == 0 && !controller.FDD[0].Present);
            if (choice == null) choice = query.ObjectSelector(choices.Cast<object>().ToArray(), "Insert disk — select drive") as DriveChoice;
            if (choice == null) return false;

            return InsertDisk(controller, choice.Index, path, data, readOnly, query, message);
        }

        // The FDD toolbar already has a drive letter. Use the same preflight,
        // staged image and save/cancel handling as File/Open without a second picker.
        public static bool OpenDiskAt(IBetaDiskDevice controller, int drive, string path, bool readOnly,
            IUserQuery query, IUserMessage message)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".trd" && ext != ".scl") throw new InvalidDataException("Expected a TRD or SCL disk.");
            return InsertDisk(controller, drive, path, ReadValidated(path), readOnly, query, message);
        }

        private static bool InsertDisk(IBetaDiskDevice controller, int drive, string path, byte[] data,
            bool readOnly, IUserQuery query, IUserMessage message)
        {
            var visibility = controller as IHostFloppyVisibility;
            if (drive < 0 || drive >= controller.FDD.Length ||
                (visibility != null && !visibility.IsHostDriveVisible(drive))) return false;
            var prepared = new DiskImage();
            prepared.Init(700000);
            FormatSerializer loader = Path.GetExtension(path).Equals(".scl", StringComparison.OrdinalIgnoreCase)
                ? (FormatSerializer)new SclSerializer(prepared) : new TrdSerializer(prepared);
            using (var input = new MemoryStream(data, false)) loader.Deserialize(input);
            using (var transfer = new MemoryStream())
            {
                new UdiSerializer(prepared).Serialize(transfer);
                var disk = controller.FDD[drive];
                if (disk.ModifyFlag != ModifyFlag.None)
                {
                    var actions = query as IActionUserQuery;
                    var result = actions != null ? actions.ShowActions("The selected disk has unsaved changes.",
                        "Replace disk", "Save & Replace", "Discard & Replace", "Cancel") :
                        query.Show("Save changes before replacing this disk?", "Replace disk", DlgButtonSet.YesNoCancel, DlgIcon.Question);
                    if (result == DlgResult.Cancel || result == DlgResult.None) return false;
                    if (result == DlgResult.Yes)
                    {
                        // UDI preserves nonstandard tracks too; external source stays untouched.
                        var save = PortablePaths.NewSavePath(Path.ChangeExtension(Path.GetFileName(disk.FileName.Length == 0 ? "disk" : disk.FileName), ".udi"), "Floppy");
                        controller.LoadManagers[drive].SaveFileName(save);
                        message.Info("Disk changes saved:\n" + save);
                    }
                }
                transfer.Position = 0;
                new UdiSerializer(disk).Deserialize(transfer);
                disk.FileName = PortablePaths.Store(path);
                disk.IsWP = readOnly;
                disk.ModifyFlag = ModifyFlag.None;
                disk.Present = true;
            }
            return true;
        }
    }
}
