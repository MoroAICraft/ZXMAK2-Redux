using System;

namespace ZXMAK2.Hardware.TsConf
{
    // pentevo/avr/current/rtc.c keeps binary counters, including a separate
    // weekday. Only B.2 selects the external representation. B.7 is ignored.
    internal sealed class TsGlukClock
    {
        private static readonly DateTime Epoch = new DateTime(2000, 1, 1);
        private const long Cycle = 36525L * 86400;
        private const long Second = TimeSpan.TicksPerSecond;
        private readonly byte[] counters = new byte[10];
        private long guest, reference, lastStatus;
        private int weekday;
        private bool custom, binary;
        private long partialSecond;

        // F0..FF are an AVR window and never expose the last 16 backing bytes
        // as CMOS. Keep the 256-byte profile, including TS-BIOS and its CRC.
        // Old profiles keep following PC local time until the first time set.
        internal void Load(byte[] nv, DateTime utc)
        {
            Array.Clear(counters, 0, counters.Length);
            partialSecond = -1;
            binary = false;
            lastStatus = utc.Ticks / Second;
            weekday = nv[243];
            guest = BitConverter.ToUInt32(nv,244);
            reference = BitConverter.ToInt64(nv,248);
            custom = nv[240] == 'R' && nv[241] == 'T' && nv[242] == 1 &&
                weekday >= 1 && weekday <= 7 && guest < Cycle &&
                reference > 0 && reference <= DateTime.MaxValue.Ticks / Second;
        }

        private void Update(DateTime utc)
        {
            if (partialSecond == utc.Ticks / Second) return;
            partialSecond = -1;
            DateTime stamp;
            if (custom)
            {
                long seconds = guest + (utc.Ticks / Second - reference);
                long inCycle = ((seconds % Cycle) + Cycle) % Cycle;
                long days = (seconds - inCycle) / 86400 + inCycle / 86400 - guest / 86400;
                stamp = Epoch.AddTicks(inCycle * Second);
                counters[6] = (byte)(1 + ((weekday - 1 + days % 7 + 7) % 7));
            }
            else
            {
                stamp = utc.ToLocalTime();
                counters[6] = (byte)((int)stamp.DayOfWeek + 1);
            }
            counters[0] = (byte)stamp.Second;
            counters[2] = (byte)stamp.Minute;
            counters[4] = (byte)stamp.Hour;
            counters[7] = (byte)stamp.Day;
            counters[8] = (byte)stamp.Month;
            counters[9] = (byte)(stamp.Year % 100);
        }

        internal byte Read(int index, DateTime utc)
        {
            if (index == 11) return (byte)(binary ? 6 : 2);
            if (index == 12)
            {
                long now = utc.Ticks / Second;
                bool updated = lastStatus != now;
                lastStatus = now;
                return (byte)(updated ? 0x10 : 0);
            }
            Update(utc);
            byte n = counters[index];
            return binary ? n : (byte)((n / 10) * 16 + n % 10);
        }

        internal bool Write(int index, byte value, DateTime utc, byte[] nv)
        {
            if (index == 11)
            {
                binary = (value & 4) != 0;
                return false;
            }
            if (!binary)
            {
                if ((value & 15) > 9 || value > 0x99) return false;
                value = (byte)((value >> 4) * 10 + (value & 15));
            }
            if (index == 1 || index == 3 || index == 5)
            {
                counters[index] = value;
                return false;
            }
            if ((index <= 2 && value > 59) || (index == 4 && value > 23) ||
                (index == 6 && (value < 1 || value > 7)) ||
                (index == 7 && (value < 1 || value > 31)) ||
                (index == 8 && (value < 1 || value > 12)) ||
                (index == 9 && value > 99)) return false;
            Update(utc);
            counters[index] = value;
            int year = 2000 + counters[9];
            // Month/day/year can arrive in any order (e.g. Jan 31 -> Feb 28).
            // Do not commit an intermediate invalid date or throw in guest I/O.
            if (counters[7] > DateTime.DaysInMonth(year,counters[8]))
            {
                partialSecond = utc.Ticks / Second;
                return false;
            }
            partialSecond = -1;
            var stamp = new DateTime(year,counters[8],counters[7],counters[4],counters[2],counters[0]);
            guest = (stamp.Ticks - Epoch.Ticks) / Second;
            reference = utc.Ticks / Second;
            weekday = counters[6];
            custom = true;
            nv[240] = (byte)'R';
            nv[241] = (byte)'T';
            nv[242] = 1;
            nv[243] = counters[6];
            BitConverter.GetBytes((uint)guest).CopyTo(nv,244);
            BitConverter.GetBytes(reference).CopyTo(nv,248);
            return true;
        }
    }
}
