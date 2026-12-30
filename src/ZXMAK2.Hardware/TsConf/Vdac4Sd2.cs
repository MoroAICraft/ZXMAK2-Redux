using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Esp
    {
        private const int SectorRequest = 0x20;
        private uint dmaLba;
        private int dmaCount;
        private bool dmaFailed, sectorOut;

        private void DiscardSector()
        {
            // A buffer already posted stays on the wire until RD_DONE.
            // Its next reader gets STALE, never a valid sector from another series.
            sectorOut = outstanding = echoGood = false;
        }

        private void CancelSectors()
        {
            if (sectorOut) DiscardSector();
            dmaCount = 0;
            dmaFailed = false;
        }

        // READN bit 7 uses LINK block DMA. One sector in flight, retired only
        // after echo verification. Never spill a damaged block into the frame FIFO.
        private byte PrepareSector()
        {
            if (outstanding && !sectorOut)
            {
                remaining = 0;
                outstanding = echoGood = false;
            }
            if (posted) return sectorOut ? Send : (byte)(Send | Stale);
            if (sectorOut && !echoGood)
            {
                badCopies++;
                writeComplete = false;
                if (++retries >= 3)
                {
                    CancelSectors();
                    return BadEcho;
                }
                posted = true;
                return Send | BadEcho;
            }
            DiscardSector();
            if (dmaFailed)
            {
                CancelSectors();
                return Stale;
            }
            if (dmaCount == 0) return 0;
            if (!ReadSector(dmaLba))
            {
                CancelSectors();
                return Stale;
            }
            dmaLba++;
            dmaCount--;
            Array.Copy(sector,outbound,Block);
            posted = outstanding = sectorOut = true;
            retries = 0;
            sentBlocks++;
            return Send;
        }

        // Only a raw VDISK already held by the guest is an SD2 source.
        // Never translate a guest cluster, file name or offset to a host path.
        private sealed class CardStream
        {
            internal uint[] Blocks;
            internal int Group;
            internal long Start, Length;

            internal uint SectorAt(long pos)
            {
                long n = (Start + pos) / Sector;
                return Blocks[n/Group] + (uint)(n%Group);
            }
        }
        private CardStream direct;

        private bool OpenDirect(int n)
        {
            if (!CardHeld || n < 22 || (frame[9]&8) == 0) return false;
            uint cluster = Get32(13), length = Get32(17), offset = Get32(21), sizeBytes = Get32(5);
            int check = frame[25];
            if (check > 16 || check+22 > n || offset > length || sizeBytes > length-offset ||
                check > length-offset) return false;
            var stream = new CardStream { Start=offset, Length=sizeBytes };
            if (!new CoreCatalog(this).Map(cluster,length,stream)) return false;
            for (int i=0; i<check; i++)
            {
                int j = (int)((offset+i)%Sector);
                if ((i==0 || j==0) && !ReadSector(stream.SectorAt(i))) return false;
                if (sector[j] != frame[26+i]) return false;
            }
            direct = stream;
            return true;
        }

        private void StopDirect()
        {
            if (direct == null) return;
            direct = null;
            owner.Player.Stop();
        }

        // One 32 KiB service budget per frame. The player's input cursor is
        // authoritative, including after AUDIO_FLUSH and seeks while paused.
        internal void PumpSd2()
        {
            if (feed != null) PumpFeed();
            if (direct == null) return;
            var player = owner.Player;
            if (player.State == 0) { direct = null; return; }
            if (player.Paused || player.State != 1) return;
            int left = Math.Min(32768,player.Free);
            long pos = player.InputOffset;
            while (left > 0 && pos < direct.Length)
            {
                int start = (int)((direct.Start+pos)%Sector);
                int bytes = (int)Math.Min(Math.Min(Sector-start,left),direct.Length-pos);
                if (!ReadSector(direct.SectorAt(pos)) || player.Write(sector,start,bytes) != 1)
                {
                    direct = null;
                    player.SourceFailure();
                    return;
                }
                pos += bytes;
                left -= bytes;
            }
            if (pos == direct.Length) player.Drain();
        }
    }
}
