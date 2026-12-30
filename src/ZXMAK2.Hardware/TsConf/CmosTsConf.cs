using System;
using System.IO;
using ZXMAK2.Host.Entities;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Entities;
using ZXMAK2.Engine.Interfaces;

namespace ZXMAK2.Hardware.TsConf
{
    // Gluk clock ports and the battery-backed bytes used by TS-BIOS. The BIOS
    // owns their layout, checksum, recovery and defaults, including future ROMs.
    public sealed class CmosTsConf : BusDeviceBase, IPersistentStateDevice, IBiosSetupButton
    {
        private readonly byte[] nv = new byte[256];
        private MemoryTsConf memory;
        private bool enabled, dirty;
        internal bool ClockEnabled { get { return enabled; } }
        private General.KeyboardDevice keyboard;
        private readonly TsGlukClock clock = new TsGlukClock();
        private Evo.ZsdPentEvo sd;
        private byte bank, control;
        private bool overflow;
        private readonly byte[] eeprom = new byte[4096];
        private static readonly byte[] Header = System.Text.Encoding.ASCII.GetBytes("TSAVR001");
        private string eepromPath;
        private bool eepromDirty;
        private static readonly byte[] Firmware = VersionBlock("TSConf Redux");
        private static readonly byte[] Boot = VersionBlock("Boot Redux");

        private static byte[] VersionBlock(string id)
        {
            // Emulator identifiers, not a claim to have flashed a board ROM.
            var result = new byte[16];
            System.Text.Encoding.ASCII.GetBytes(id).CopyTo(result, 0);
            return result;
        }

        private readonly bool[] previous = new bool[Evo.CmosPentEvo.KeyboardKeys.Length];
        private readonly byte[] fifo = new byte[16];
        private int head, queued;
        private byte extension;
        private bool setupRequested;
        private int setupFrames;
        private string path;

        public CmosTsConf()
        {
            Category = BusDeviceCategory.Other;
            Name = "CMOS TS-Conf";
            Description = "TS-BIOS settings and clock";
        }

        public string PersistentStateFileName { get { return path; } }

        public override void BusInit(IBusManager bus)
        {
            memory = bus.FindDevice<MemoryTsConf>();
            if (memory == null) throw new InvalidOperationException("TS-Conf memory is required for TS-Conf CMOS.");
            path = bus.IsSandbox ? null : bus.GetSatelliteFileName("cmos");
            sd = bus.FindDevice<Evo.ZsdPentEvo>();
            eepromPath = bus.IsSandbox || bus.FindDevice<General.IdeSmuc>() != null
                ? null : bus.GetSatelliteFileName("nvram");
            bus.Events.SubscribeReset(Reset);
            keyboard = bus.FindDevice<General.KeyboardDevice>();
            bus.Events.SubscribeBeginFrame(ScanKeys);
            bus.Events.SubscribeRdIo(0xffff, 0x7ffe, ReadSetupKey);
            bus.Events.SubscribeEndFrame(delegate { if (setupFrames > 0) --setupFrames; });
            bus.Events.SubscribeWrIo(0x1ff, 0x1f7, Write);
            bus.Events.SubscribeRdIo(0x1ff, 0x1f7, Read);
        }

        public override void BusConnect()
        {
            Reset();
            Array.Clear(nv, 0, nv.Length);
            dirty = false;
            LoadEeprom();
            LoadCmos();
            clock.Load(nv, DateTime.UtcNow);
        }

        private void LoadCmos()
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length == nv.Length)
                {
                    for (int pos = 0; pos < nv.Length;)
                    {
                        int n = stream.Read(nv, pos, nv.Length - pos);
                        if (n == 0) throw new EndOfStreamException();
                        pos += n;
                    }
                }
                else if (stream.Length != 0)
                {
                    // Preserve malformed files before the BIOS creates defaults.
                    var backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
                    PortablePaths.WriteAtomic(backup, s => stream.CopyTo(s));
                }
            }
        }

        private void LoadEeprom()
        {
            eepromDirty = false;
            for (int i = 0; i < eeprom.Length; ++i) eeprom[i] = 0xff;
            if (string.IsNullOrEmpty(eepromPath) || !File.Exists(eepromPath)) return;
            // Do not reinterpret or replace another device's NVRAM file.
            using (var stream = File.OpenRead(eepromPath))
            {
                bool own = stream.Length == Header.Length + eeprom.Length;
                for (int i = 0; own && i < Header.Length; ++i) own = stream.ReadByte() == Header[i];
                if (!own) { eepromPath = null; return; }
                using (var reader = new BinaryReader(stream))
                    for (int i = 0; i < eeprom.Length; ++i) eeprom[i] = reader.ReadByte();
            }
        }

        public override void BusDisconnect()
        {
            if (eepromDirty && !string.IsNullOrEmpty(eepromPath))
                PortablePaths.WriteAtomic(eepromPath, stream =>
                {
                    stream.Write(Header, 0, Header.Length);
                    stream.Write(eeprom, 0, eeprom.Length);
                });
            eepromDirty = false;
            if (dirty && !string.IsNullOrEmpty(path))
                PortablePaths.WriteAtomic(path, s => s.Write(nv, 0, nv.Length));
            dirty = false;
        }

        public void ResetPersistentState()
        {
            var empty = new byte[nv.Length];
            if (!string.IsNullOrEmpty(path))
                PortablePaths.WriteAtomic(path, s => s.Write(empty, 0, empty.Length));
            Array.Clear(nv, 0, nv.Length);
            dirty = false;
            clock.Load(nv, DateTime.UtcNow);
            Reset();
        }

        public void HoldForNextReset() { setupRequested = true; }

        private void Reset()
        {
            if (memory != null) memory.WaitAddress = 0;
            extension = 0;
            bank = control = 0;
            Array.Clear(previous, 0, previous.Length);
            FlushKeys();
            enabled = false;
            setupFrames = setupRequested ? 25 : 0;
            setupRequested = false;
        }

        private void ReadSetupKey(ushort port, ref byte value, ref bool handled)
        {
            if (setupFrames == 0) return;
            // Hold Symbol Shift for the first keyboard scan only. No ROM patch
            // or forced entry point; the BIOS still decides how to boot.
            value &= 0xfd;
            handled = true;
            setupFrames = 0;
        }

        private void FlushKeys() { head = queued = 0; overflow = false; }

        private void Enqueue(byte value)
        {
            if (queued == fifo.Length - 1) { overflow = true; return; }
            fifo[(head + queued++) & (fifo.Length - 1)] = value;
        }

        private void ScanKeys()
        {
            var state = keyboard == null ? null : keyboard.KeyboardState;
            for (int i = 0; i < previous.Length; i++)
            {
                bool down = state != null && state[Evo.CmosPentEvo.KeyboardKeys[i]];
                if (previous[i] != down)
                {
                    int code = Evo.CmosPentEvo.KeyboardScanCodes[i];
                    if ((code & 256) != 0) Enqueue(0xe0);
                    if (!down) Enqueue(0xf0);
                    Enqueue((byte)code);
                }
                previous[i] = down;
            }
        }

        private void Write(ushort port, byte value, ref bool handled)
        {
            if (handled || (memory.DOSEN && !memory.VdosActive)) return;
            if (enabled || memory.VdosActive)
            {
                memory.AdvanceDma();
                byte index = memory.WaitAddress;
                if ((port & 0x4000) == 0) WriteRegister(index, value);
                if ((port & 0x2000) == 0) memory.WaitAddress = value;
            }
            if (!memory.DOSEN && (port & 0x1000) == 0) enabled = (value & 128) != 0;
            handled = true;
        }

        private void WriteRegister(byte index, byte value)
        {
            if (index >= 0xf0)
            {
                if ((control & 0x80) == 0) extension = value;
                else
                {
                    int address = bank * 16 + (index & 15);
                    if (eeprom[address] == value) return;
                    eeprom[address] = value;
                    eepromDirty = true;
                }
            }
            else if (index == 10) bank = value;
            else if (index == 12)
            {
                if ((value & 1) != 0) FlushKeys();
                control = (byte)(value & 0x82);
            }
            else if (index < 12)
            {
                if (clock.Write(index, value, DateTime.UtcNow, nv)) dirty = true;
            }
            else if (index > 14 && nv[index] != value)
            {
                nv[index] = value;
                dirty = true;
            }
        }

        private void Read(ushort port, ref byte value, ref bool handled)
        {
            if (handled || (!memory.VdosActive && (memory.DOSEN || !enabled)) || (port & 0x4000) != 0) return;
            // The AVR strobe is enabled in VDOS, but zports.v gates the
            // F7 output with !dos. Keep the read side effects off the bus.
            memory.AdvanceDma();
            byte reply = ReadWait(memory.WaitAddress);
            if (memory.DOSEN) return;
            handled = true;
            value = reply;
        }

        // rtc.c, version.c and ps2.c in the TS-Labs AVR firmware.
        // CPU and WAIT DMA reads consume the same status flags and FIFO.
        internal byte ReadWait(byte index)
        {
            if (index >= 0xf0)
            {
                int offset = index & 15;
                if ((control & 0x80) != 0) return eeprom[bank * 16 + offset];
                switch (extension)
                {
                    case 0: return Firmware[offset];
                    case 1: return Boot[offset];
                    case 2:
                        if (overflow) { FlushKeys(); return 0xff; }
                        if (queued == 0) return 0;
                        byte value = fifo[head];
                        head = (head + 1) & (fifo.Length - 1);
                        --queued;
                        return value;
                    case 3:
                        if (offset == 0) return (byte)((control & 2) << 1);
                        break;
                }
                return 0xff;
            }
            if (index > 14) return nv[index];
            if (index == 10) return bank;
            if (index == 12)
                return (byte)(control | clock.Read(12, DateTime.UtcNow) |
                    (sd != null && sd.IsMediaMounted ? 8 : 0));
            if (index < 12) return clock.Read(index, DateTime.UtcNow);
            var keys = keyboard == null ? null : keyboard.KeyboardState;
            if (keys == null) return 0;
            if (index == 13)
                return (byte)((keys[Key.LeftControl] ? 1 : 0) | (keys[Key.RightControl] ? 2 : 0) |
                    (keys[Key.LeftAlt] ? 4 : 0) | (keys[Key.RightAlt] ? 8 : 0) |
                    (keys[Key.LeftShift] ? 16 : 0) | (keys[Key.RightShift] ? 32 : 0) |
                    (keys[Key.F12] ? 64 : 0));
            return (byte)((keys[Key.LeftWindows] ? 1 : 0) | (keys[Key.RightWindows] ? 2 : 0));
        }
    }
}
