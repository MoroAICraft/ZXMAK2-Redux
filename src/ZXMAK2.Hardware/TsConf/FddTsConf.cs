using System;
using System.IO;
using ZXMAK2.Dependency;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Serializers;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.General;
using ZXMAK2.Hardware.Circuits.Fdd;

namespace ZXMAK2.Hardware.TsConf
{
    // The factory boot target in TS-BIOS is TR-DOS. It polls the WD1793
    // even without a disk. Decode only the TS ports, in 28 MHz master units.
    public sealed class FddTsConf : FddController, IHostFloppyVisibility
    {
        private MemoryTsConf memory;

        public FddTsConf() : base(8)
        {
            Name = "FDD TS-Conf";
            Description = "WD1793 - TS-Conf disk ports";
        }

        protected override void OnSubscribeIo(IBusManager bus)
        {
            memory = bus.FindDevice<MemoryTsConf>();
            bus.Events.SubscribeWrIo(0x9f, 0x1f, BusWriteFdc);
            bus.Events.SubscribeRdIo(0x9f, 0x1f, BusReadFdc);
            bus.Events.SubscribeWrIo(0xff, 0xff, BusWriteSys);
            bus.Events.SubscribeRdIo(0xff, 0xff, BusReadSys);
            // drive_sel_raw has no reset strobe. The WD holds the same lines.
        }

        public bool IsHostDriveVisible(int driveIndex)
        {
            return driveIndex >= 0 && driveIndex < 4 &&
                (memory == null || (memory.Registers[0x29] & (1 << driveIndex)) == 0);
        }

        protected override bool HostDriveAvailable(int drive)
        {
            return IsHostDriveVisible(drive);
        }

        protected override bool LoadHostDisk(int drive, string path)
        {
            if (!IsHostDriveVisible(drive)) return false;
            string ext = Path.GetExtension(path);
            if (!string.Equals(ext, ".trd", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".scl", StringComparison.OrdinalIgnoreCase))
                return base.LoadHostDisk(drive, path);
            return BaseConfMedia.OpenDiskAt(this, drive, path, false,
                Locator.Resolve<IUserQuery>(), Locator.Resolve<IUserMessage>());
        }

        private bool Enabled { get { return memory != null && memory.FloppyPortsOpen; } }
        private bool VirtualDrive { get { return !IsHostDriveVisible(m_wd.SelectedDrive); } }
        public override bool IsActive { get { return Enabled && !memory.VdosActive && !VirtualDrive; } }

        // TS-Labs zports.v: the old drive selects the current cycle. #FF
        // latches a new drive even when the WD's SYS write is suppressed.
        private bool Intercept(bool system, ref bool handled)
        {
            if (handled || !Enabled) return false;
            if (!memory.VdosActive && !VirtualDrive) return false;
            handled = true;
            if (memory.VdosActive)
            {
                if (!system) memory.ExitVdos();
            }
            else if (memory.DOSEN)
            {
                memory.RequestVdos();
            }
            return true;
        }

        protected override void BusReadFdc(ushort addr, ref byte value, ref bool handled)
        {
            if (!Intercept(false, ref handled)) base.BusReadFdc(addr, ref value, ref handled);
        }

        protected override void BusWriteFdc(ushort addr, byte value, ref bool handled)
        {
            if (!Intercept(false, ref handled)) base.BusWriteFdc(addr, value, ref handled);
        }

        protected override void BusReadSys(ushort addr, ref byte value, ref bool handled)
        {
            if (Intercept(true, ref handled)) value = m_wd.Read(m_cpu.Tact, WD93REG.SYS);
            else base.BusReadSys(addr, ref value, ref handled);
        }

        protected override void BusWriteSys(ushort addr, byte value, ref bool handled)
        {
            if (handled || !Enabled) return;
            if (Intercept(true, ref handled))
            {
                if (m_wd.SelectedDrive != (value & 3)) m_wd.SelectDrive(value);
            }
            else base.BusWriteSys(addr, value, ref handled);
        }
    }
}
