using System;

namespace ZXMAK2.Hardware.Circuits.Ata
{
    // One consumer, on the emulation thread. The raw reader knows nothing
    // about the guest clock. In particular prefetch never advances SUB-Q.
    public sealed class CdAudio
    {
        private readonly AtapiPasser source;
        private CdPcmReader reader;
        private CdLayout disc;
        private Func<int> sampleClock;
        private int rate = 44100, frameSize = 882, offset, phase;
        private uint[] writing, spare;
        private bool haveAudio;
        private long sample, limit;
        private byte status = 0x15;
        private int volume = 100;

        internal CdAudio(AtapiPasser source) { this.source = source; }
        public int Volume
        {
            get { return volume; }
            set { volume = Math.Max(0, Math.Min(100, value)); }
        }
        public uint[] CompletedFrame { get; private set; }

        public void Configure(int sampleRate, Func<int> currentSample)
        {
            Reset();
            rate = sampleRate;
            frameSize = (int)(rate / 50.0 + 0.5);
            sampleClock = currentSample;
            writing = spare = null;
        }

        internal void Stop()
        {
            if (reader != null) reader.Stop();
            status = 0x15;
            sample = limit = phase = 0;
            disc = null;
        }

        internal void Reset()
        {
            Stop();
            CompletedFrame = null;
            offset = 0;
            haveAudio = false;
        }

        internal void Synchronize()
        {
            if (sampleClock != null) Render(Math.Min(frameSize, Math.Max(0, sampleClock())));
        }

        public void EndFrame()
        {
            if (status == 0x11 || status == 0x12) Render(frameSize);
            if (haveAudio)
            {
                CompletedFrame = writing;
                writing = spare;
                spare = CompletedFrame;
            }
            else CompletedFrame = null;
            haveAudio = false;
            offset = 0;
        }

        private void Render(int until)
        {
            if (disc != null && !source.StillMounted(disc)) Stop();
            if (until <= offset) return;
            if (status == 0x11)
            {
                if (writing == null) writing = new uint[frameSize];
                if (!haveAudio) Array.Clear(writing, 0, writing.Length);
                int consumed;
                bool error;
                int produced = reader.Pull(writing, offset, until - offset, rate, ref phase, out consumed, out error);
                if (volume != 100)
                {
                    for (int i = offset; i < offset + produced; i++)
                    {
                        uint p = writing[i];
                        int l = (short)p * volume / 100;
                        int r = (short)(p >> 16) * volume / 100;
                        writing[i] = (uint)(ushort)l | ((uint)(ushort)r << 16);
                    }
                }
                haveAudio |= produced != 0 && volume != 0;
                sample += consumed;
                if (error) status = 0x14;
                else if (sample >= limit) status = 0x13;
            }
            offset = until;
        }

        private static int Msf(byte[] packet, int p)
        {
            if (packet[p+1] >= 60 || packet[p+2] >= 75) return int.MinValue;
            return (packet[p] * 60 + packet[p+1]) * 75 + packet[p+2] - 150;
        }

        internal byte Play(byte[] packet)
        {
            int from = Msf(packet, 3), until = Msf(packet, 6);
            bool resume = packet[3] == 255 && packet[4] == 255 && packet[5] == 255;
            if (resume) from = (int)(sample / CdPcmReader.Samples);
            if (from == int.MinValue || until == int.MinValue || from > until) return 0x24;
            if (from < 0 || until > source.Disc.End) return 0x21;
            if (from == until) { Stop(); return 0; }
            if (!source.Disc.Covers((uint)from, (uint)until, true)) return 0x64;
            if (reader == null) reader = new CdPcmReader();
            disc = source.Disc;
            phase = 0;
            sample = (long)from * CdPcmReader.Samples;
            limit = (long)until * CdPcmReader.Samples;
            reader.Start(source.DriveName, (uint)from, (uint)until);
            status = 0x11;
            return 0;
        }

        internal bool Pause(bool resume)
        {
            if (status != 0x11 && status != 0x12) return false;
            status = (byte)(resume ? 0x11 : 0x12);
            return true;
        }

        internal byte[] Position(bool q, bool msf)
        {
            var result = new byte[q ? 16 : 4];
            result[1] = status;
            if (!q) return result;
            var layout = source.Disc;
            uint lba = (uint)(sample / CdPcmReader.Samples);
            if (lba < layout.Start(layout.First)) lba = layout.Start(layout.First);
            // At a completed boundary report the duration of the track just
            // played, not the next track at 00:00:00.
            int track = layout.TrackAt(status == 0x13 && lba > 0 ? lba - 1 : lba);
            if (track < 0) track = layout.Last;
            result[3] = 12;
            result[4] = 1;
            result[5] = layout.Control(track);
            result[6] = (byte)track;
            result[7] = 1;
            CdLayout.Address(result, 8, lba, msf, false);
            CdLayout.Address(result, 12, lba - layout.Start(track), msf, true);
            return result;
        }
    }
}
