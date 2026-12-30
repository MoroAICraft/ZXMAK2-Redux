using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ZXMAK2.Hardware.TsConf
{
    // Guest side of VDAC4's VDISK protocol. The ESP-to-fb_sdspi boundary is
    // modelled by a sector provider, not the Evo SD ports or host volumes.
    internal sealed partial class Vdac4Esp
    {
        private const byte Ok = 0, Invalid = 1, Unreadable = 2, ReadOnly = 3, Missing = 4, WrongMode = 5;
        private const int Sector = 512;
        private FileStream card;
        private readonly byte[] sector = new byte[Sector];
        private uint capacity, generation, sectorNumber;
        private int sectorCount;
        private byte writeResult;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfoByHandle
        {
            public uint Attributes, CreatedLo, CreatedHi, AccessLo, AccessHi, WrittenLo, WrittenHi;
            public uint Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo;
        }
        [DllImport("kernel32.dll", ExactSpelling=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out FileInfoByHandle info);

        internal bool CardHeld { get { return card != null; } }

        internal void ReleaseCard()
        {
            StopFeed();
            StopDirect();
            CancelSectors();
            writeResult = Ok;
            var stream = card;
            card = null;
            capacity = 0;
            sectorCount = 0;
            if (stream != null) stream.Dispose();
        }

        private bool AcquireCard()
        {
            if (CardHeld) return true;
            if (owner.LinkVersion >> 24 != 1 || (owner.LinkVersion & 65535) < 0x011e) return false;
            // TANG.img stays read-only. Only a separate, explicitly named
            // single-link copy may be changed. Never create or grow a file.
            string folder = Path.Combine(PortablePaths.Root, "Media", "TSConf", "VDAC4");
            string ro = Path.Combine(folder,"TANG.img"), rw = Path.Combine(folder,"TANG-RW.img");
            FileStream stream = null;
            try
            {
                bool copy = PortableFile.Exists(rw);
                if (copy == PortableFile.Exists(ro)) return false;
                string file = copy ? rw : ro;
                PortablePaths.RequireInternal(file);
                bool write = copy && (PortableFile.GetAttributes(file) & FileAttributes.ReadOnly)==0;
                stream = PortableFile.Open(file, FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read,
                    write ? FileShare.None : FileShare.Read);
                FileInfoByHandle info;
                if (write && (!GetFileInformationByHandle(stream.SafeFileHandle,out info) || info.Links != 1))
                    return false;
                long length = stream.Length;
                if (length < Sector || length % Sector != 0 || length / Sector > uint.MaxValue) return false;
                capacity = (uint)(length / Sector);
                card = stream;
                stream = null;
                generation++;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
            finally { if (stream != null) stream.Dispose(); }
        }

        private bool ReadSector(uint lba)
        {
            if (!CardHeld || lba >= capacity) return false;
            try
            {
                card.Position = (long)lba * Sector;
                int total = 0;
                while (total < Sector)
                {
                    int n = card.Read(sector, total, Sector - total);
                    if (n == 0) return false;
                    total += n;
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private byte WriteSector(uint lba, int offset)
        {
            if (!CardHeld || !card.CanWrite || direct != null || Feeding) return ReadOnly;
            try
            {
                if (lba >= capacity || card.Length != (long)capacity*Sector) return Unreadable;
                card.Position = (long)lba*Sector;
                card.Write(frame,offset,Sector);
                card.Flush();
                return Ok;
            }
            catch (IOException) { return Unreadable; }
            catch (UnauthorizedAccessException) { return Unreadable; }
        }

        // Two 256-byte replies per sector. Resume only as the guest makes
        // space in the existing FIFO. Never allocate a whole READN request.
        private bool PumpSectors()
        {
            while (sectorCount > 0)
            {
                if (OutputSize - output.Count < 524) return false;
                if (!ReadSector(sectorNumber++))
                {
                    response[0] = Unreadable;
                    SendFrame(0x9e, 1);
                    sectorCount = 0;
                    break;
                }
                for (int offset = 0; offset < Sector; offset += 256)
                {
                    Array.Copy(sector, offset, response, 0, 256);
                    SendFrame(0x9e, 256);
                }
                sectorCount--;
            }
            return true;
        }

        private byte DiskFlags
        {
            // RAW, READN, DMA, READY + either WRITEN or the read-only flag.
            get { return (byte)(!CardHeld ? 0 : card.CanWrite && direct == null && !Feeding ? 0xf1 : 0x73); }
        }

        private void DiskCommand(byte command)
        {
            int length = size - 5;
            response[0] = Invalid;
            switch (command)
            {
                case 0x19:
                    if (length == 1)
                    {
                        if (frame[4] == 0) { ReleaseCard(); response[0] = Ok; }
                        else if (frame[4] == 1) response[0] = AcquireCard() ? Ok : Missing;
                        else if (frame[4] == 2) response[0] = Missing;
                    }
                    response[1] = DiskFlags;
                    Put32(response, 2, capacity);
                    SendFrame(0x99, 6);
                    break;
                case 0x15:
                    response[0] = Ok;
                    response[1] = DiskFlags;
                    Put32(response, 2, generation);
                    Put32(response, 6, capacity);
                    response[10] = 0; // no virtual directory sources
                    SendFrame(0x95, 11);
                    break;
                case 0x16:
                    int used = 1;
                    if (length == 8 && frame[11] != (CardHeld ? 1 : 0)) response[0] = WrongMode;
                    else if (length == 7 || length == 8)
                    {
                        int offset = frame[8] | (frame[9] << 8), count = frame[10];
                        if (count > 0 && count <= 248 && offset+count <= Sector)
                        {
                            if (ReadSector(Get32(4)))
                            {
                                response[0] = Ok;
                                Array.Copy(sector, offset, response, 1, count);
                                used += count;
                            }
                            else response[0] = Unreadable;
                        }
                    }
                    SendFrame(0x96, used);
                    break;
                case 0x17:
                    response[0] = Ok;
                    Put32(response, 1, generation);
                    SendFrame(0x97, 5);
                    break;
                case 0x18:
                    if (length == 516) response[0] = WriteSector(Get32(4),8);
                    if (length == 517)
                    {
                        if ((frame[8]&1) != 0) writeResult = Ok;
                        if (writeResult == Ok) writeResult = WriteSector(Get32(4),9);
                        // FIRST/LAST series. Preserve the first failure and skip
                        // further writes. The guest only waits for the last ACK.
                        if ((frame[8]&2) == 0) break;
                        response[0] = writeResult;
                        writeResult = Ok;
                    }
                    SendFrame(0x98, 1);
                    break;
                case 0x1e:
                    if (length == 6 && (frame[9]&128) != 0)
                    {
                        dmaLba = Get32(4);
                        dmaFailed = !CardHeld || frame[9] != 0x81 || frame[8] == 0;
                        dmaCount = dmaFailed ? 0 : frame[8];
                        return;
                    }
                    if (length == 6 && frame[8] != 0)
                    {
                        if (frame[9] != (CardHeld ? 1 : 0)) response[0] = WrongMode;
                        else if (!CardHeld) response[0] = Unreadable;
                        else
                        {
                            sectorNumber = Get32(4);
                            sectorCount = frame[8];
                            return;
                        }
                    }
                    SendFrame(0x9e, 1);
                    break;
            }
        }
    }
}
