using System;
using ZXMAK2.Engine.Cpu;

namespace ZXMAK2.Hardware.TsConf
{
    public enum ZiFiMode { Off, LocalTest, Internet }

    // pentevo/avr/current/rs232.{c,h}: RX and TX rings each keep one
    // slot empty. The count registers saturate at the last DR alias.
    internal sealed class ZiFiPort
    {
        private readonly CpuUnit cpu;
        private readonly UlaTsConf ula;
        private readonly ZiFiModem modem;
        private readonly byte[] rx = new byte[512], tx = new byte[256];
        private int rxTail, rxCount, txTail, txCount;
        private byte result, mask, source, threshold, timeout, rsThreshold, rsTimeout;
        private bool enabled, selected;
        // 28 MHz master clock, UART 115200 8N1. Times with a 9 suffix
        // are in ninths of a master clock, independent of CPU speed.
        private const int Symbol9 = 21875, Millisecond = 28000;
        private long tx9, rx9, lastRx, last, poll;
        internal long Next = long.MaxValue;

        internal ZiFiPort(ZiFiMode mode, CpuUnit cpu, UlaTsConf ula)
        {
            this.cpu = cpu;
            this.ula = ula;
            modem = new ZiFiModem(mode);
            Reset();
        }

        internal void Reset()
        {
            modem.Reset();
            enabled = selected = false;
            result = mask = source = 0;
            threshold = rsThreshold = 128;
            timeout = rsTimeout = 1;
            rxTail = rxCount = txTail = txCount = 0;
            last = lastRx = cpu.Tact;
            poll = Next = long.MaxValue;
            tx9 = rx9 = 0;
        }

        private void Schedule(long now)
        {
            if (modem.HasLink)
            {
                if (poll == long.MaxValue) poll = now + Millisecond;
            }
            else poll = long.MaxValue;
            Next = poll;
            if (txCount != 0) Next = Math.Min(Next, (tx9+8)/9);
            if (rxCount < 511 && modem.HasOutput)
            {
                if (rx9 == 0) rx9 = now*9 + Symbol9;
                Next = Math.Min(Next, (rx9+8)/9);
            }
            else rx9 = 0;
            if (mask == 0) return;
            int bits = rxCount >= threshold ? mask & 1 : 0;
            if ((mask & 2) != 0 && rxCount != 0)
            {
                long deadline = lastRx + timeout*Millisecond;
                if (now >= deadline) bits |= 2;
                else Next = Math.Min(Next, deadline);
            }
            if (bits == 0) return;
            source |= (byte)bits;
            mask = (byte)(mask & ~bits);
            ula.WaitPortInterrupt();
        }

        internal void Advance(long now)
        {
            if (now < last) { Reset(); return; }
            last = now;
            if (now < Next) return;
            while (txCount != 0 && tx9 <= now*9)
            {
                modem.Accept(tx[txTail]);
                txTail = (txTail+1) & 255;
                txCount--;
                tx9 += Symbol9;
            }
            if (now >= poll)
            {
                modem.Pump();
                poll = now + Millisecond;
            }
            while (rx9 != 0 && rx9 <= now*9 && rxCount < 511 && modem.HasOutput)
            {
                rx[(rxTail+rxCount) & 511] = modem.Pop();
                rxCount++;
                lastRx = (rx9+8)/9;
                rx9 += Symbol9;
            }
            Schedule(now);
        }

        internal void Read(ushort port, ref byte value, ref bool handled)
        {
            int reg = port >> 8;
            if (handled || reg > 0xc9) return;
            handled = true;
            value = ReadRegister(reg, cpu.Tact);
        }

        internal byte ReadWait(byte address, long now)
        {
            // slavespi.v compresses the address. zx.c expands it through
            // comport_addr_unpack_tab. F8..FF is the legacy UART, not ZiFi.
            if (address >= 0xf8) return 255;
            int reg = address < 0xc0 || address >= 0xf0 ? 0 : 0xc0 | (address & 15);
            return reg > 0xc9 ? (byte)255 : ReadRegister(reg, now);
        }

        private byte ReadRegister(int reg, long now)
        {
            Advance(now);
            if (!enabled) return 255;
            byte value = 0xff;
            switch (reg)
            {
                case 0xc0: selected = true; value = (byte)Math.Min(191,rxCount); break;
                case 0xc1: selected = true; value = (byte)Math.Min(191,255-txCount); break;
                case 0xc2: selected = false; value = 0; break; // no RS-232 peer
                case 0xc3: selected = false; value = 191; break;
                case 0xc4: value = source; source = 0; break;
                case 0xc5: value = threshold; break;
                case 0xc6: value = timeout; break;
                case 0xc7: value = result; break;
                case 0xc8: value = rsThreshold; break;
                case 0xc9: value = rsTimeout; break;
                default:
                    if (selected && rxCount != 0)
                    {
                        value = rx[rxTail];
                        rxTail = (rxTail+1) & 511;
                        rxCount--;
                        Schedule(now);
                    }
                    break;
            }
            return value;
        }

        internal void Write(ushort port, byte value, ref bool handled)
        {
            int reg = port >> 8;
            if (handled || reg > 0xc9) return;
            handled = true;
            long now = cpu.Tact;
            Advance(now);
            if (reg == 0xc7 && (value & 0xf8) == 0xf0)
            {
                if (value != 0xf1) { Reset(); return; }
                enabled = true;
                result = 0;
                return;
            }
            if (!enabled) return;
            switch (reg)
            {
                case 0xc4: mask |= (byte)(value & 3); break;
                case 0xc5: threshold = value; break;
                case 0xc6: timeout = value; break;
                case 0xc7:
                    if (value == 0xff) result = 1;
                    else if (value <= 3)
                    {
                        if ((value & 1) != 0) rxCount = rxTail = 0;
                        if ((value & 2) != 0) txCount = txTail = 0;
                    }
                    else if (value > 7) result = 0xff;
                    break;
                case 0xc8: rsThreshold = value; break;
                case 0xc9: rsTimeout = value; break;
                default:
                    if (reg <= 0xbf && selected && txCount < 255)
                    {
                        if (txCount == 0) tx9 = now*9 + Symbol9;
                        tx[(txTail+txCount) & 255] = value;
                        txCount++;
                    }
                    break;
            }
            Schedule(now);
        }
    }
}
