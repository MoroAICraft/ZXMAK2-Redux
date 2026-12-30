using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ZXMAK2.Hardware.Circuits.SecureDigital;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Esp
    {
        // Model path.cfg as up to 64 hints owned by the machine. Only the guest
        // chooses a cluster and checks the application files after a hit.
        internal sealed class Paths
        {
            private const int Limit = 64, RecordSize = 64 + 8 + 64;
            private sealed class Entry
            {
                public string Key, Stamp;
                public uint Cluster;
                public WeakReference Session;
            }
            private readonly List<Entry> entries = new List<Entry>(Limit);

            private static string Digest(string text)
            {
                using (var hash = SHA256.Create())
                    return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
            }

            public uint? Access(Evo.ZsdPentEvo sd, string app, uint? write)
            {
                if (sd == null) return Access(null, null, app, write);
                return sd.InspectMedia((folder, image) => Access(folder, image, app, write));
            }

            private uint? Access(HostFolderFat32Stream folder, SdImageSessionStream image, string app, uint? write)
            {
                string source = folder != null ? "F" + SdSessionStorage.StoreSourcePath(folder.SourceFolder) :
                                image != null ? "I" + SdSessionStorage.StoreSourcePath(image.ImagePath) : "-";
                string key = Digest("1|" + app + "|" + source.ToUpperInvariant());
                lock (entries)
                {
                    int index = entries.FindIndex(e => e.Key == key);
                    if (!write.HasValue && index < 0) return null;
                    uint cluster = write ?? entries[index].Cluster;
                    string identity = folder != null ? folder.SnapshotDirectory(cluster) :
                        image != null && cluster >= 2 && cluster < 0x0ffffff7 ? image.SnapshotFingerprint : null;
                    string stamp = identity == null ? null : Digest(key + cluster.ToString("X8") + identity);
                    object session = (object)folder ?? image;
                    if (!write.HasValue)
                    {
                        var entry = entries[index];
                        if (entry.Stamp != null) return stamp == entry.Stamp ? (uint?)cluster : null;
                        if (session == null ? entry.Session == null :
                            entry.Session != null && ReferenceEquals(entry.Session.Target, session))
                            return cluster;
                        return null;
                    }
                    if (index >= 0) entries.RemoveAt(index);
                    if (entries.Count == Limit) entries.RemoveAt(0);
                    // Synthetic probes and uncommitted SD sessions retain the
                    // original volatile service but never enter the profile.
                    entries.Add(new Entry { Key = key, Cluster = cluster, Stamp = stamp,
                        Session = stamp == null && session != null ? new WeakReference(session) : null });
                    return cluster;
                }
            }

            // Each fixed-size record is a medium+application key, a cluster
            // and a tag binding both to the current snapshot. No PC paths.
            public string Save()
            {
                var text = new StringBuilder();
                lock (entries)
                    foreach (var e in entries)
                        if (e.Stamp != null) text.Append(e.Key).Append(e.Cluster.ToString("X8")).Append(e.Stamp);
                return text.ToString();
            }

            public void Load(string text)
            {
                lock (entries)
                {
                    entries.Clear();
                    if (text.Length > Limit * RecordSize || text.Length % RecordSize != 0) return;
                    foreach (char c in text)
                        if (!(c >= '0' && c <= '9' || c >= 'A' && c <= 'F')) return;
                    for (int i = 0; i < text.Length; i += RecordSize)
                    {
                        string key = text.Substring(i, 64);
                        uint cluster = uint.Parse(text.Substring(i + 64, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        if (cluster < 2 || cluster >= 0x0ffffff7 || entries.Exists(e => e.Key == key))
                        {
                            entries.Clear();
                            return;
                        }
                        entries.Add(new Entry { Key = key, Cluster = cluster, Stamp = text.Substring(i + 72, 64) });
                    }
                }
            }
        }

        private string ServiceName(int start, int limit)
        {
            int end = start;
            while (end < size-1 && frame[end] != 0)
            {
                int c = frame[end++];
                if (end-start > limit || c < 33 || c > 126 || c == ';' || c == '#') return null;
            }
            return end == start ? null : Encoding.ASCII.GetString(frame,start,end-start).ToUpperInvariant();
        }

        private void PathCommand(byte command)
        {
            bool set = command == 0x2b;
            string name = size-5 >= (set ? 10 : 6) ? ServiceName(set ? 12 : 8,12) : null;
            string key = name == null ? null : Get32(4).ToString("X8") + name;
            if (set)
            {
                if (key != null) owner.AppPaths.Access(owner.PathCard, key, Get32(8));
                Ack(command,key != null);
                return;
            }
            uint? cluster = key == null ? null : owner.AppPaths.Access(owner.PathCard, key, null);
            response[0] = (byte)(cluster.HasValue ? 1 : 0);
            Put32(response,1,cluster.GetValueOrDefault());
            SendFrame(0xaa,5);
        }

        // LINK_PROBE shares the DMA channels with bulk and PUT. Inline requests
        // must still pass while the Z80 polls FINISH. Never queue pattern bytes
        // in the ZiFi application FIFO.
        private const int ProbeLimit = 2048;
        private int probeAction, probeLength, probeSeed, probeReceived;
        private bool probeTransferred, probeDone;
        private byte[] probeBuffer;

        private byte Pattern(int index)
        {
            return unchecked((byte)(index + 3*(index>>8) + probeSeed));
        }

        private byte ProbeByte(byte value)
        {
            if (probeDone) return 255;
            if (operation == 4 && probeAction == 1 && written < probeLength+4)
                return Pattern(written++);
            if (operation == 3 && probeAction == 2 && written < ProbeLimit)
                probeBuffer[written++] = value;
            return 255;
        }

        private void EndProbeTransfer()
        {
            if (probeDone) return;
            if (operation == (probeAction == 1 ? 4 : 3))
            {
                probeReceived = written;
                probeTransferred = phase >= 3 && written > 0;
            }
            if (operation == (probeAction == 1 ? 8 : 7) && probeTransferred) probeDone = true;
        }

        private void LinkProbe()
        {
            int action = size >= 6 ? frame[4] : 0;
            int length = size >= 9 ? frame[5] | (frame[6]<<8) : 0;
            Array.Clear(response,0,8);
            response[1] = (byte)action;
            if (size >= 9 && action == 3 && probeAction != 0)
            {
                response[0] = (byte)(probeDone ? 1 : 2);
                if (probeDone)
                {
                    int count = probeAction == 1 ? probeLength : probeReceived;
                    int errors = 0, first = 0;
                    if (probeAction == 2)
                    {
                        for (int i=0; i<Math.Min(count,probeLength); ++i)
                        {
                            if (probeBuffer[i] == Pattern(i)) continue;
                            if (errors == 0) first = i;
                            ++errors;
                        }
                    }
                    Put32(response,2,(uint)(count | (errors<<16)));
                    response[6] = (byte)first;
                    response[7] = (byte)(first>>8);
                    probeAction = 0;
                }
            }
            else if ((action == 1 || action == 2) && length > 0 && length <= ProbeLimit &&
                (length & 1) == 0 && probeAction == 0 && !posted && !outstanding && !putArmed)
            {
                if (action == 2 && probeBuffer == null) probeBuffer = new byte[ProbeLimit];
                probeDone = probeTransferred = false;
                probeAction = action;
                probeLength = length;
                probeSeed = frame[7];
                response[0] = 1;
                Put32(response,2,(uint)length);
            }
            SendFrame(0xbe,8);
        }
    }
}
