namespace ZXMAK2.Hardware.TsConf
{
    // ESP FT host. While active, only the time-stamped ELF packets advance FT.
    // Time arguments are absolute FT ticks (28 MHz), not CPU.Tact after boot.
    internal sealed partial class Vdac4
    {
        private bool lxFtLive;
        private long lxFtStart, lxFtLast;

        // ft_host.cpp boot1024x768. Delay and ID polling occur before guest time zero.
        private static readonly int[] LxMode = {
            0x70,0, 0x38,24, 0x3c,160, 0x30,320, 0x34,1024, 0x2c,1344,
            0x4c,2, 0x50,8, 0x44,37, 0x48,768, 0x40,806, 0x6c,0, 0x68,0, 0x70,1
        };

        // Call after ft.LoadTang(clock) and slot = Slot.Ft, before the first ELF packet.
        internal bool LxOpenFt(long clock)
        {
            if (slot != Slot.Ft || ft == null || lxFtLive || demoRequested) return false;
            accepted = false;
            ft.AbortTang();
            LxHost(0x68,0,clock);
            LxHost(0x44,0,clock);
            LxHost(0x42,0,clock);
            LxHost(0x61,0xc8,clock);
            LxHost(0,0,clock);
            lxFtStart = lxFtLast = clock;
            lxFtLive = true;
            for (int i=0; i<LxMode.Length; i+=2)
            {
                LxAddress(0x302000+LxMode[i],clock);
                int data = LxMode[i+1];
                for (int j=0; j<4; ++j) ft.ExchangeTang(unchecked((byte)(data >> (8*j))),clock);
                ft.EndTang(clock);
            }
            return true;
        }

        private void LxHost(byte op, byte arg, long clock)
        {
            ft.ExchangeTang(op,clock);
            ft.ExchangeTang(arg,clock);
            ft.ExchangeTang(0,clock);
            ft.EndTang(clock);
        }

        private void LxAddress(int addr, long clock)
        {
            ft.ExchangeTang((byte)(0x80 | (addr >> 16)),clock);
            ft.ExchangeTang(unchecked((byte)(addr >> 8)),clock);
            ft.ExchangeTang(unchecked((byte)addr),clock);
        }

        internal long LxFtClock(uint guestMs)
        {
            return After(lxFtStart,28000L*guestMs);
        }

        // A read forces earlier writes through the same Tang SPI bus. The
        // first byte after the address is a dummy, then four bytes, LSB first.
        private uint LxFtRead(int addr, long clock)
        {
            bool common = addr == 0x3020f8 || (addr >= 0x308000 && addr < 0x309000);
            bool allowed = lxRoom && (common || (addr >= 0x1dfe00 && addr < 0x1dfe40));
            if (lxDoom)
            {
                // Loader handover marker, font directory and metrics, frame
                // pacing and command FIFO. All reads use the existing SPI device.
                allowed = common || addr == 0x302004 || addr == 0x302054 || addr == 0x3020fc ||
                    (addr >= 0x7fff0 && addr < 0x80000) || addr == 0x2ffffc ||
                    (addr >= 0x201ee0 && addr < 0x201ee0 + 16 * 148);
            }
            if (!allowed || (addr & 3) != 0 || !LxFtAdvance(clock))
                throw new System.IO.InvalidDataException("Invalid LX7 FT read");
            ft.ExchangeTang((byte)(addr >> 16),clock);
            ft.ExchangeTang(unchecked((byte)(addr >> 8)),clock);
            ft.ExchangeTang(unchecked((byte)addr),clock);
            ft.ExchangeTang(0,clock);
            uint value = 0;
            for (int i=0; i<4; ++i) value |= (uint)ft.ExchangeTang(0,clock) << (8*i);
            ft.EndTang(clock);
            return value;
        }

        // All guests have RAM_G. ROOMTEST uses only the command FIFO,
        // BOING writes raw lists, and DOOM needs both. No flash or host access.
        internal bool LxFtWrite(int addr, byte[] buffer, int offset, int count, long clock)
        {
            if (!lxFtLive || slot!=Slot.Ft || clock<lxFtLast || clock==long.MaxValue ||
                buffer==null || offset<0 || count<=0 || count>(lxDoom ? 64000 : lxRoom ? 16384 : 4096) || offset>buffer.Length-count ||
                (count&3)!=0 || addr<0 || (addr&3)!=0) return false;
            bool commands = lxRoom || lxDoom;
            if (commands && (addr==0x302020 || addr==0x3020f8 || addr==0x3020fc))
            {
                if (count!=4) return false;
                uint word = System.BitConverter.ToUInt32(buffer,offset);
                if (addr==0x302020 ? word>1 : (word & ~4092u)!=0) return false;
            }
            else if (!lxRoom && addr==0x302054)
            {
                if (count!=4 || buffer[offset]!=2 || buffer[offset+1]!=0 ||
                    buffer[offset+2]!=0 || buffer[offset+3]!=0) return false;
            }
            else if (addr>0x200000-count)
            {
                bool list = !lxRoom && addr>=0x300000 && addr<=0x302000-count;
                bool fifo = commands && addr>=0x308000 && addr<=0x309000-count;
                if (!list && !fifo) return false;
            }
            lxFtLast = clock;
            LxAddress(addr,clock);
            ft.WriteTangPayload(buffer, offset, count, clock);
            ft.EndTang(clock);
            return true;
        }

        // End of EVERY packet, even when it contains no writes. Present() then
        // samples the latest completed list, leaving the in-flight swap untouched.
        internal bool LxFtAdvance(long clock)
        {
            if (!lxFtLive || slot!=Slot.Ft || clock<lxFtLast || clock==long.MaxValue) return false;
            lxFtLast = clock;
            ft.Tick(clock); // REG_INT_EN is zero in this restricted host mode.
            return true;
        }

        internal void LxFtClose()
        {
            if (!lxFtLive) return;
            lxFtLive = false;
            ft.AbortTang();
        }
    }
}
