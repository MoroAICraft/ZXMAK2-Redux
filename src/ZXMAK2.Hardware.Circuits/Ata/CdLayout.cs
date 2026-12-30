using System;

namespace ZXMAK2.Hardware.Circuits.Ata
{
    // One immutable, validated snapshot. Only the Windows boundary sees MSF
    // input. All internal addresses, including the exclusive end, are LBA.
    internal sealed class CdLayout
    {
        internal readonly byte First, Last;
        internal readonly uint Blocks;
        internal readonly bool HasAudio;
        private readonly byte[] control;
        private readonly uint[] start;
        private readonly byte firstSession, lastSession, sessionTrack;
        private readonly uint sessionStart;

        private CdLayout(byte first, byte last, byte[] flags, uint[] positions,
            byte[] session, uint dataBlocks)
        {
            First = first;
            Last = last;
            control = flags;
            start = positions;
            for (int i = 0; i < flags.Length - 1; i++)
                if ((flags[i] & 4) == 0) HasAudio = true;
            Blocks = !HasAudio && dataBlocks != 0 ? dataBlocks : End;
            firstSession = lastSession = 1;
            sessionTrack = first;
            sessionStart = positions[0];
            if (session != null && session.Length >= 12 && Length(session) >= 12 &&
                session[2] != 0 && session[2] <= session[3] &&
                session[6] >= first && session[6] <= last &&
                Read32(session, 8) == positions[session[6] - first])
            {
                firstSession = session[2];
                lastSession = session[3];
                sessionTrack = session[6];
                sessionStart = Read32(session, 8);
            }
        }

        internal static CdLayout Data(uint blocks)
        {
            return blocks == 0 ? null : new CdLayout(1, 1, new byte[] { 0x14, 0x14 },
                new uint[] { 0, blocks }, null, blocks);
        }

        internal uint End { get { return start[start.Length - 1]; } }
        internal uint Start(int track) { return start[track - First]; }
        internal byte Control(int track) { return control[track - First]; }
        internal int TrackAt(uint lba)
        {
            if (lba < start[0] || lba >= End) return -1;
            int i = Array.BinarySearch(start, lba);
            return First + (i < 0 ? ~i - 1 : i);
        }

        internal bool Covers(uint from, uint until, bool audio)
        {
            if (from >= until || until > (audio ? End : Blocks)) return false;
            if (!HasAudio) return !audio;
            int track = TrackAt(from);
            if (track < 0) return false;
            for (; track <= Last && Start(track) < until; track++)
                if (((Control(track) & 4) == 0) != audio) return false;
            return true;
        }

        internal bool SameAs(CdLayout other)
        {
            if (other == null || First != other.First || Last != other.Last ||
                Blocks != other.Blocks || firstSession != other.firstSession ||
                lastSession != other.lastSession || sessionTrack != other.sessionTrack) return false;
            for (int i = 0; i < start.Length; i++)
                if (control[i] != other.control[i] || start[i] != other.start[i]) return false;
            return true;
        }

        private static int Length(byte[] b) { return (b[0] << 8) + b[1] + 2; }
        private static uint Read32(byte[] b, int i)
        {
            return ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3];
        }

        internal static CdLayout Parse(byte[] b, bool msf, byte[] session, uint dataBlocks)
        {
            if (b == null || b.Length < 4 || b[2] < 1 || b[3] < b[2] || b[3] > 99) return null;
            int n = b[3] - b[2] + 1;
            if (Length(b) != 4 + 8 * (n + 1) || Length(b) > b.Length) return null;
            var flags = new byte[n + 1];
            var positions = new uint[n + 1];
            for (int i = 0; i <= n; i++)
            {
                int p = 4 + 8 * i;
                if (b[p + 2] != (i == n ? 0xAA : b[2] + i)) return null;
                flags[i] = b[p + 1];
                if (msf)
                {
                    if (b[p + 6] >= 60 || b[p + 7] >= 75) return null;
                    int lba = ((b[p + 5] * 60 + b[p + 6]) * 75 + b[p + 7]) - 150;
                    if (lba < 0) return null;
                    positions[i] = (uint)lba;
                }
                else positions[i] = Read32(b, p + 4);
                if (positions[i] > 256u * 60 * 75 - 151 ||
                    (i > 0 && positions[i] <= positions[i - 1])) return null;
            }
            return new CdLayout(b[2], b[3], flags, positions, session, dataBlocks);
        }

        internal static void Address(byte[] result, int p, uint lba, bool msf, bool relative)
        {
            if (msf)
            {
                uint frames = lba + (relative ? 0u : 150u);
                result[p + 1] = (byte)(frames / 4500);
                result[p + 2] = (byte)(frames / 75 % 60);
                result[p + 3] = (byte)(frames % 75);
                return;
            }
            result[p] = (byte)(lba >> 24);
            result[p + 1] = (byte)(lba >> 16);
            result[p + 2] = (byte)(lba >> 8);
            result[p + 3] = (byte)lba;
        }

        internal byte[] Toc(int format, int track, bool msf)
        {
            if (format == 1)
            {
                byte[] info = { 0, 10, firstSession, lastSession, 0, Control(sessionTrack), sessionTrack, 0, 0, 0, 0, 0 };
                Address(info, 8, sessionStart, msf, false);
                return info;
            }
            if (format != 0 || (track > Last && track != 0xAA)) return null;
            int index = track == 0xAA ? start.Length - 1 : Math.Max(0, track - First);
            var result = new byte[4 + (start.Length - index) * 8];
            result[0] = (byte)((result.Length - 2) >> 8);
            result[1] = (byte)(result.Length - 2);
            result[2] = First;
            result[3] = Last;
            for (int p = 4; index < start.Length; index++, p += 8)
            {
                result[p + 1] = control[index];
                result[p + 2] = (byte)(index == start.Length - 1 ? 0xAA : First + index);
                Address(result, p + 4, start[index], msf, false);
            }
            return result;
        }
    }
}
