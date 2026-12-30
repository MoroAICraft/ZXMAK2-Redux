using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4
    {
        // A soft restart replaces the SPI endpoint, not the board's module
        // directory. Never resolve a guest module name against the host FS.
        internal readonly Vdac4Modules Modules = new Vdac4Modules();
    }

    // Store ELF metadata plus one data-only resource. Validate ELF32/Xtensa program and section ranges
    // during COMMIT. Only verified LX7 images retain their payload, as data.
    internal sealed class Vdac4Modules
    {
        internal sealed class Entry
        {
            internal string Name;
            internal int Size;
            internal uint Stamp;
            internal byte[] Resource;
            internal byte[] Image;
            internal string Digest;
        }

        private Entry resource;
        internal void ReleaseResource() { resource = null; }
        internal static bool IsResource(string name) { return name == "MIDI.SF2" || name == "YRW801.ROM"; }

        private const int Capacity = 0x1f0000; // logical limit, no LittleFS overhead
        private const int MaxEntries = 24;
        private readonly List<Entry> lru = new List<Entry>();
        internal int Free { get; private set; }

        internal Vdac4Modules() { Free = Capacity; }

        internal Entry Find(string name)
        {
            if (IsResource(name)) return resource != null && resource.Name == name ? resource : null;
            int p = lru.FindIndex(e => e.Name == name);
            if (p < 0) return null;
            var hit = lru[p];
            lru.RemoveAt(p);
            lru.Add(hit);
            return hit;
        }

        internal bool CanFit(string name, uint size, Entry active)
        {
            if (name == "YRW801.ROM") return size == 2097152;
            if (IsResource(name)) return size >= 12 && size <= 7*1024*1024;
            int held = active != null && active.Name != name && lru.Contains(active) ? active.Size : 0;
            return size <= 2 * 1024 * 1024 && size <= Capacity - held;
        }

        internal bool Store(string name, uint stamp, byte[] bytes, Entry active)
        {
            if (IsResource(name))
            {
                if (bytes == null || !CanFit(name,(uint)bytes.Length,active)) return false;
                if (name == "MIDI.SF2" && (
                    BitConverter.ToUInt32(bytes,0) != 0x46464952 ||
                    BitConverter.ToUInt32(bytes,8) != 0x6b626673 ||
                    BitConverter.ToUInt32(bytes,4) != bytes.Length-8)) return false;
                resource = new Entry { Name = name, Stamp = stamp, Size = bytes.Length, Resource = bytes };
                return true;
            }
            if (!ValidElf(bytes) || !CanFit(name, (uint)bytes.Length, active)) return false;
            string digest;
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            if (!SupportedBuild(name, digest)) return false;
            // Do not evict until the replacement is complete.
            Entry old = Find(name);
            if (old != null) Remove(old);
            while (lru.Count >= MaxEntries || Free < bytes.Length)
                Remove(lru[0] == active ? lru[1] : lru[0]);
            // Interpreter compatibility is enabled per audited binary. The existing
            // cache protocol for other unrecognised modules is unchanged.
            bool lx = (name == "BOING.ELF" &&
                digest == "FDBDE20DB6A12CCF9E0489737FEC2D3B52747E92DD8513398A6B095A7C603CA7") ||
                (name == "ROOMTEST.ELF" &&
                digest == "40D18F4BA45A56D055B1D40B43F8D14B3E33ED6028315BBC21103A2CE140BB53") ||
                (name == "DOOM.ELF" &&
                digest == "DCE200DE6EDD77176C059A84B5710B89BB634C7206CCB520F6A5225528709849");
            lru.Add(new Entry { Name = name, Stamp = stamp, Size = bytes.Length, Digest = digest,
                Image = lx ? (byte[])bytes.Clone() : null });
            Free -= bytes.Length;
            return true;
        }

        private void Remove(Entry item)
        {
            lru.Remove(item);
            Free += item.Size;
        }

        private static bool SupportedBuild(string name, string digest)
        {
            // Only these exact images have a model for their ABI and commands.
            switch (name)
            {
                case "MIDI.ELF": return digest == "68AD4DD13AB3D50D15C7CC8F6ACACD8A9C2DCA25884E3B3BE12A4BCE2B1F5918";
                case "TRACKER.ELF": return digest == "F01BDF1A9ED6089B1660B1AE0E3AD55440E3284EEF8D203AF903335C401CD28E";
                case "OGG.ELF": return digest == "80A32E2E9EB8E2319CDAED74B82F607E2D61EE2071CFC863EE1E5A184BFEA142";
                case "FLAC.ELF": return digest == "88DE6385ABC50DA8C263C92BD4BD12B9689315701DD00EE66E61D60AD02FE201";
                case "OPL.ELF": return digest == "5CB5E7B43BE41987D673504B841EE0568F6CA892A2CFBCA34A6F1CC03AFC8E17";
                case "TSFM.ELF": return digest == "E83B4849A249B286FF74192DCF495D2B15D7A503AD7441BE1370FEEC97147F60";
                case "SAA.ELF": return digest == "59ADBAED518128D130D7B84023994FD84BE863F13B2D40A1839A941B1A0CFA73";
                case "SID.ELF": return digest == "AF6E9F9A71038729537A56F99D1F6BE2188F8B7F513A0961572B9EA8BFC57E0C";
                case "PLAYER.ELF": return digest == "DFA98671F55DD0C5596E1F57998366C949F7047B18FF3C8136502F195ED42CFF";
                case "MP3.ELF": return digest == "5065BBCC40F39B2F45A088E88CBD528BB742BC103BC4FC3E5BB5642F40788A77";
                case "VIDEO.ELF": return digest == "B9613F2BEC8DC9F119D12BE31656BF576CF714603D1D71C3BB3EE132E1F30A2B";
                case "DEMO3D.ELF": return digest == "4EA5DCF96E905EEA0402A2638FF1250F9D4C18784B4B2371186FD2327FF8FA29";
                default: return true; // opaque cache entry, APP_START must refuse it
            }
        }

        private static bool ValidElf(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 52) return false;
            // Fixed header, Elf32_Ehdr on the supported little-endian hosts.
            if (BitConverter.ToUInt32(bytes,0) != 0x464c457f || bytes[4] != 1 ||
                bytes[5] != 1 || bytes[6] != 1 || BitConverter.ToUInt16(bytes,16) != 3 ||
                BitConverter.ToUInt16(bytes,18) != 94 || BitConverter.ToUInt32(bytes,20) != 1 ||
                BitConverter.ToUInt16(bytes,40) != 52 || BitConverter.ToUInt16(bytes,42) != 32 ||
                BitConverter.ToUInt16(bytes,46) != 40) return false;
            uint entry = BitConverter.ToUInt32(bytes,24);
            uint ph = BitConverter.ToUInt32(bytes,28), sh = BitConverter.ToUInt32(bytes,32);
            int np = BitConverter.ToUInt16(bytes,44), ns = BitConverter.ToUInt16(bytes,48);
            if (ph < 52 || sh < 52 || np == 0 || np > 64 || ns == 0 || ns > 512 ||
                (long)ph + np * 32 > bytes.Length || (long)sh + ns * 40 > bytes.Length ||
                BitConverter.ToUInt16(bytes,50) >= ns) return false;
            bool executable = false;
            for (int i = 0; i < np; i++)
            {
                int p = (int)ph + i*32;
                uint addr = BitConverter.ToUInt32(bytes,p+8);
                uint length = BitConverter.ToUInt32(bytes,p+16);
                uint memory = BitConverter.ToUInt32(bytes,p+20);
                if ((long)BitConverter.ToUInt32(bytes,p+4)+length > bytes.Length) return false;
                if (BitConverter.ToUInt32(bytes,p) != 1) continue; // PT_LOAD
                if (length > memory || (long)addr + memory > 0x100000000L) return false;
                if ((BitConverter.ToUInt32(bytes,p+24)&1) != 0 && entry >= addr &&
                    entry - addr < length) executable = true;
            }
            for (int i = 0; i < ns; i++)
            {
                int p = (int)sh + i*40;
                if (BitConverter.ToUInt32(bytes,p+4) == 8) continue; // SHT_NOBITS
                if ((long)BitConverter.ToUInt32(bytes,p+16)+BitConverter.ToUInt32(bytes,p+20) > bytes.Length)
                    return false;
            }
            return executable;
        }
    }
}
