using System;
using System.IO;
using System.Linq;
using System.Xml;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Engine.Entities;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Hardware.Circuits.Ata;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Dependency;
using ZXMAK2.Mvvm;
using ZXMAK2.Resources;


namespace ZXMAK2.Hardware.Evo
{
    public class IdePentEvo : BusDeviceBase, IMediaStatusDevice,
        IOpticalMediaStatus, IAuxiliaryPcm
    {
        #region Fields

        private bool m_sandbox = false;
        private CpuUnit m_cpu;
        private IconDescriptor m_iconHdd = new IconDescriptor("HDD", ResourceImages.OsdHddRd);
        private AtaPort m_ata = new AtaPort();
        private string m_ideFileName;
        private bool m_hasConfiguredImage;
        private int m_ide_write;
        private int m_ide_hi_byte_w;
        private int m_ide_hi_byte_w1;
        private int m_ide_hi_byte_r;
        private int m_ide_read;
        private IdeMediaCommand m_openImageCommand;
        private IdeMediaCommand m_ejectImageCommand;
        private IdeMediaCommand m_connectCdRomCommand;
        private IdeMediaCommand m_disconnectCdRomCommand;

        #endregion Fields


        public IdePentEvo()
        {
            Category = BusDeviceCategory.Disk;
            Name = "IDE PentEvo";
            Description = "PentEvo IDE controller";
        }


        #region IBusDevice Members

        public override void BusInit(IBusManager bmgr)
        {
            m_sandbox = bmgr.IsSandbox;
            tsMemory = bmgr.FindDevice<TsConf.MemoryTsConf>();
            suspended = tsMemory != null && !tsMemory.UsesStandardIde;
            if (suspended) return;
            var bus = bmgr as BusManager;
            int rate = bus == null ? 44100 : bus.SampleRate;
            int count = (int)(rate / 50.0 + 0.5);
            m_ata.Devices[1].Audio.Configure(rate, () =>
                bus == null || bus.FrameTactCount <= 0 ? 0 :
                (int)((long)bus.GetFrameTact() * count / bus.FrameTactCount));
            m_cpu = bmgr.CPU;

            m_ideFileName = bmgr.GetSatelliteFileName("vmide");

            m_openImageCommand = new IdeMediaCommand(
                OpenImageCommand_OnExecute,
                MediaCommand_OnCanExecute,
                "Open HDD image...",
                MediaCommandKind.HardDisk,
                MediaCommandAction.Load);
            m_ejectImageCommand = new IdeMediaCommand(
                EjectImageCommand_OnExecute,
                MediaCommand_OnCanExecute,
                "Eject HDD",
                MediaCommandKind.HardDisk,
                MediaCommandAction.Eject);
            m_connectCdRomCommand = new IdeMediaCommand(
                ConnectCdRomCommand_OnExecute,
                ConnectCdRomCommand_OnCanExecute,
                "Connect CD-ROM...",
                MediaCommandKind.OpticalDisc,
                MediaCommandAction.Load);
            m_disconnectCdRomCommand = new IdeMediaCommand(
                DisconnectCdRomCommand_OnExecute,
                DisconnectCdRomCommand_OnCanExecute,
                "Eject / Disconnect CD-ROM",
                MediaCommandKind.OpticalDisc,
                MediaCommandAction.Eject);
            bmgr.AddCommandUi(m_openImageCommand);
            bmgr.AddCommandUi(m_ejectImageCommand);
            bmgr.AddCommandUi(m_connectCdRomCommand);
            bmgr.AddCommandUi(m_disconnectCdRomCommand);

            bmgr.RegisterIcon(m_iconHdd);
            bmgr.Events.SubscribeBeginFrame(BusBeginFrame);
            bmgr.Events.SubscribeEndFrame(BusEndFrame);

            bmgr.Events.SubscribeReset(BusReset);

            if (tsMemory != null)
            {
                // Standard TS-Labs IDE_HDD (zports.v). C8 is in the x08 group.
                foreach (var port in new[] { 0x10, 0x08, 0x11 })
                {
                    int mask = port == 0x11 ? 255 : 31;
                    bmgr.Events.SubscribeRdIo(mask, port, ReadTsIde);
                    bmgr.Events.SubscribeWrIo(mask, port, WriteTsIde);
                }
                return;
            }

            // BaseConf r1364: IS_NIDE_REGS = low[2:0]==0 and low[3]!=low[4].
            // C8 is part of that set, but selects the ATA alternate-status block.
            // Register it first so the generic x08 family leaves it handled.
            bmgr.Events.SubscribeRdIo(0xFF, 0xC8, ReadIdeAltStatus);
            bmgr.Events.SubscribeWrIo(0xFF, 0xC8, WriteIdeAltStatus);

            bmgr.Events.SubscribeRdIo(0xFF, 0x11, ReadIde);
            bmgr.Events.SubscribeWrIo(0xFF, 0x11, WriteIde);
            bmgr.Events.SubscribeRdIo(0x1F, 0x10, ReadIde);
            bmgr.Events.SubscribeWrIo(0x1F, 0x10, WriteIde);
            bmgr.Events.SubscribeRdIo(0x1F, 0x08, ReadIde);
            bmgr.Events.SubscribeWrIo(0x1F, 0x08, WriteIde);
        }

        public override void BusConnect()
        {
            if (!m_sandbox && !suspended)
            {
                Load();
                m_ata.Open();
            }
        }

        private void Load()
        {
            if (string.IsNullOrEmpty(m_ideFileName))
            {
                return;
            }
            if (!m_hasConfiguredImage && File.Exists(m_ideFileName))
            {
                m_ata.Devices[0].DeviceInfo.Load(m_ideFileName);
            }
            // Keep the legacy sidecar as an automatically maintained internal
            // descriptor.  The user never has to edit it by hand.
            m_ata.Devices[0].DeviceInfo.Save(m_ideFileName);
        }

        public override void BusDisconnect()
        {
            if (!m_sandbox)
                m_ata.Close();
            else if (IsOpticalDeviceConnected)
                m_ata.Devices[1].Dispose();
        }

        private bool suspended;
        private XmlNode parked;
        public bool HasParkedSettings { get { return parked != null; } }

        protected override void OnConfigLoad(XmlNode itemNode)
        {
            base.OnConfigLoad(itemNode);
            Volume = Utils.GetXmlAttributeAsInt32(itemNode, "volume", 100);
            LogIo = Utils.GetXmlAttributeAsBool(itemNode, "logIo", false);
            // Keep the original portable descriptors opaque while a video board owns
            // the connector, even if an external drive is temporarily absent.
            var ts = itemNode.ParentNode == null ? null : itemNode.ParentNode.SelectSingleNode(
                "Device[normalize-space(substring-before(concat(@type, ','), ','))='ZXMAK2.Hardware.TsConf.MemoryTsConf']/@hardware");
            parked = TsConf.MemoryTsConf.ParseHardware(ts) != TsConf.TsHardware.StandardIde
                ? itemNode.CloneNode(false) : null;
            if (parked != null)
            {
                HardDisk.Disconnect();
                CdRom.Disconnect();
                return;
            }
            m_hasConfiguredImage = Utils.GetXmlAttributeAsBool(itemNode, "ideConfigured", false);
            // The same adapter type can be reused between BSconf and TS-Conf.
            // Never inherit a master from the other profile. Load() still
            // restores a legacy .vmide from the new profile when present.
            if (!m_hasConfiguredImage) HardDisk.Disconnect();
            if (m_hasConfiguredImage)
            {
                var image = Utils.GetXmlAttributeAsString(itemNode, "ideImage", string.Empty);
                var readOnly = Utils.GetXmlAttributeAsBool(itemNode, "ideReadOnly", false);
                var cylinders = Utils.GetXmlAttributeAsUInt32(itemNode, "ideCylinders", 20);
                var heads = Utils.GetXmlAttributeAsUInt32(itemNode, "ideHeads", 16);
                var sectors = Utils.GetXmlAttributeAsUInt32(itemNode, "ideSectors", 63);
                var lba = Utils.GetXmlAttributeAsUInt32(itemNode, "ideLba", 20160);
                m_ata.Devices[0].DeviceInfo.Configure(
                    PortablePaths.Resolve(image), readOnly, cylinders, heads, sectors, lba);
            }

            // BusManager may reuse this device instance while applying a
            // changed machine profile.  Always clear the optional slave
            // first; otherwise an ejected CD/DVD from the previous profile
            // survives a reset because there is nothing below to overwrite it
            // when ideCdConfigured is false.
            m_ata.Devices[1].DeviceInfo.Disconnect();

            var hasConfiguredCdRom = Utils.GetXmlAttributeAsBool(itemNode, "ideCdConfigured", false);
            if (hasConfiguredCdRom)
            {
                var drive = Utils.GetXmlAttributeAsString(itemNode, "ideCdDrive", string.Empty);
                if (!string.IsNullOrEmpty(drive))
                {
                    try
                    {
                        m_ata.Devices[1].DeviceInfo.ConfigureCdromDrive(drive);
                    }
                    catch (Exception ex)
                    {
                        // A portable profile can legitimately be opened on a
                        // computer without the previously selected host drive.
                        // Leave the optional slave disconnected rather than
                        // aborting startup of the complete virtual machine.
                        Logger.Warn("IDE CD/DVD drive {0} is unavailable: {1}", drive, ex.Message);
                        m_ata.Devices[1].DeviceInfo.Disconnect();
                    }
                }
            }
        }

        protected override void OnConfigSave(XmlNode itemNode)
        {
            base.OnConfigSave(itemNode);
            Utils.SetXmlAttribute(itemNode, "logIo", LogIo);
            Utils.SetXmlAttribute(itemNode, "volume", Volume);
            if (parked != null)
            {
                foreach (XmlAttribute a in parked.Attributes)
                    if (a.Name.StartsWith("ide", StringComparison.Ordinal))
                        ((XmlElement)itemNode).SetAttribute(a.Name, a.Value);
                return;
            }
            var info = HardDisk;
            Utils.SetXmlAttribute(itemNode, "ideConfigured", true);
            Utils.SetXmlAttribute(itemNode, "ideImage", PortablePaths.Store(info.FileName));
            Utils.SetXmlAttribute(itemNode, "ideReadOnly", info.ReadOnly);
            Utils.SetXmlAttribute(itemNode, "ideCylinders", info.Cylinders);
            Utils.SetXmlAttribute(itemNode, "ideHeads", info.Heads);
            Utils.SetXmlAttribute(itemNode, "ideSectors", info.Sectors);
            Utils.SetXmlAttribute(itemNode, "ideLba", info.Lba);
            var cdrom = CdRom;
            Utils.SetXmlAttribute(itemNode, "ideCdConfigured",
                cdrom.IsCdrom && !string.IsNullOrEmpty(cdrom.FileName));
            Utils.SetXmlAttribute(itemNode, "ideCdDrive", cdrom.FileName ?? string.Empty);
        }

        #endregion


        #region Properties

        public bool LogIo
        {
            get { return m_ata.LogIo; }
            set { m_ata.LogIo = value; }
        }

        public AtaDeviceInfo HardDisk
        {
            get { return m_ata.Devices[0].DeviceInfo; }
        }

        /// <summary>
        /// The documented second device on BaseConf's single Nemo IDE channel.
        /// HDD remains the master; an optional Windows CD/DVD drive is slave.
        /// </summary>
        public AtaDeviceInfo CdRom
        {
            get { return m_ata.Devices[1].DeviceInfo; }
        }

        public void ConfigureHardDisk(string fileName, bool readOnly)
        {
            HardDisk.ConfigureImage(fileName, readOnly);
            m_hasConfiguredImage = true;
        }

        public void DisconnectHardDisk()
        {
            HardDisk.Disconnect();
            m_hasConfiguredImage = true;
        }

        public void ConfigureCdRom(string driveName)
        {
            CdRom.ConfigureCdromDrive(driveName);
        }

        public void DisconnectCdRom()
        {
            CdRom.Disconnect();
        }

        // The standard Volume property allows the settings dialog to update
        // CD gain without reconnecting the IDE master, SD or the sound cards.
        public int Volume
        {
            get { return m_ata.Devices[1].Audio.Volume; }
            set { m_ata.Devices[1].Audio.Volume = value; }
        }

        public uint[] CompletedPcm { get { return suspended ? null : m_ata.Devices[1].Audio.CompletedFrame; } }

        public bool IsOpticalDeviceConnected
        {
            get
            {
                return !suspended && CdRom.IsCdrom &&
                    !string.IsNullOrEmpty(CdRom.FileName);
            }
        }

        public bool IsOpticalMediaReady
        {
            get
            {
                return IsOpticalDeviceConnected && m_ata.Devices[1].OpticalMediaReady;
            }
        }

        public string OpticalDriveName
        {
            get { return CdRom.FileName ?? string.Empty; }
        }

        public MediaStatusKind MediaStatusKind
        {
            get { return MediaStatusKind.HardDisk; }
        }

        public bool IsMediaMounted
        {
            get { return !suspended && m_ata.Devices[0].loaded(); }
        }

        #endregion


        #region Private

        private bool MediaCommand_OnCanExecute(Object arg)
        {
            var viewResolver = Locator.Resolve<IResolver>("View");
            return viewResolver.CheckAvailable<IOpenFileDialog>();
        }

        private void OpenImageCommand_OnExecute(Object arg)
        {
            if (!MediaCommand_OnCanExecute(arg))
            {
                return;
            }
            try
            {
                var viewResolver = Locator.Resolve<IResolver>("View");
                var dialog = viewResolver.TryResolve<IOpenFileDialog>();
                if (dialog == null)
                {
                    return;
                }
                dialog.CheckFileExists = true;
                dialog.Filter = "HDD images (*.hdd, *.img, *.ima, *.vhd)|*.hdd;*.img;*.ima;*.vhd";
                dialog.Multiselect = false;
                if (dialog.ShowDialog(arg) != DlgResult.OK)
                {
                    return;
                }

                MountHardDisk(dialog.FileName, false);
                m_openImageCommand.NotifyExecutedSuccessfully();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                Locator.Resolve<IUserMessage>()
                    .Error("Cannot open HDD image!\n\n{0}", ex.Message);
            }
        }

        private void EjectImageCommand_OnExecute(Object arg)
        {
            try
            {
                EjectHardDisk();
                m_ejectImageCommand.NotifyExecutedSuccessfully();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                Locator.Resolve<IUserMessage>()
                    .Error("Cannot eject HDD!\n\n{0}", ex.Message);
            }
        }

        private bool ConnectCdRomCommand_OnCanExecute(Object arg)
        {
            var viewResolver = Locator.Resolve<IResolver>("View");
            return viewResolver.CheckAvailable<IUserQuery>() &&
                AtapiPasser.GetOpticalDrives().Any();
        }

        private bool DisconnectCdRomCommand_OnCanExecute(Object arg)
        {
            return IsOpticalDeviceConnected;
        }

        private void ConnectCdRomCommand_OnExecute(Object arg)
        {
            try
            {
                var drives = AtapiPasser.GetOpticalDrives().Cast<object>().ToArray();
                if (drives.Length == 0)
                {
                    Locator.Resolve<IUserMessage>().Warning(
                        "No Windows CD/DVD drive is available.");
                    return;
                }
                var query = Locator.Resolve<IResolver>("View").TryResolve<IUserQuery>();
                if (query == null)
                    return;
                var selected = drives.Length == 1
                    ? drives[0]
                    : query.ObjectSelector(drives, "Connect CD/DVD-ROM (IDE Slave)");
                var driveName = selected as string;
                if (string.IsNullOrEmpty(driveName))
                    return;

                m_ata.Close();
                try
                {
                    ConfigureCdRom(driveName);
                    m_ata.Open();
                }
                catch
                {
                    DisconnectCdRom();
                    m_ata.Open();
                    throw;
                }
                m_connectCdRomCommand.NotifyExecutedSuccessfully();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                Locator.Resolve<IUserMessage>().Error(
                    "Cannot connect CD/DVD-ROM!\n\n{0}", ex.Message);
            }
        }

        private void DisconnectCdRomCommand_OnExecute(Object arg)
        {
            try
            {
                m_ata.Close();
                DisconnectCdRom();
                m_ata.Open();
                m_disconnectCdRomCommand.NotifyExecutedSuccessfully();
                Logger.Info("CD/DVD-ROM ejected and IDE Slave disconnected");
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                Locator.Resolve<IUserMessage>().Error(
                    "Cannot disconnect CD/DVD-ROM!\n\n{0}", ex.Message);
            }
        }

        private void MountHardDisk(string fileName, bool readOnly)
        {
            var previous = HardDisk;
            var previousFileName = previous.FileName;
            var previousReadOnly = previous.ReadOnly;
            var previousCylinders = previous.Cylinders;
            var previousHeads = previous.Heads;
            var previousSectors = previous.Sectors;
            var previousLba = previous.Lba;

            m_ata.Close();
            try
            {
                ConfigureHardDisk(fileName, readOnly);
                m_ata.Open();
            }
            catch
            {
                HardDisk.Configure(
                    previousFileName,
                    previousReadOnly,
                    previousCylinders,
                    previousHeads,
                    previousSectors,
                    previousLba);
                m_ata.Open();
                throw;
            }
        }

        private void EjectHardDisk()
        {
            m_ata.Close();
            DisconnectHardDisk();
            m_ata.Open();
            Logger.Info("HDD ejected");
        }

        protected virtual void BusBeginFrame()
        {
            m_ata.LedIo = false;
        }

        protected virtual void BusEndFrame()
        {
            m_iconHdd.Visible = m_ata.LedIo;
            m_ata.Devices[1].Audio.EndFrame();
        }

        protected virtual void BusReset()
        {
            // A hardware reset also resets the 8/16-bit Nemo IDE adapter
            // latches. Keeping a half-word phase across an image replacement
            // corrupts the first ATA command issued to the new disk.
            tsPhase = BytePhase.None;
            m_ide_write = 0;
            m_ide_hi_byte_w = 0;
            m_ide_hi_byte_w1 = 0;
            m_ide_hi_byte_r = 0;
            m_ide_read = 0;
            m_ata.Reset();
        }

        private TsConf.MemoryTsConf tsMemory;

        // DMA accesses the word-wide ATA bus directly, bypassing the CPU byte adapter.
        internal ushort TsReadWord() { return m_ata.ReadData(); }
        internal void TsWriteWord(ushort word) { m_ata.WriteData(word); }

        private enum BytePhase { None, ReadHigh, WroteLow, WroteHigh }
        private BytePhase tsPhase;
        // zports.v ide_req is asserted only on a real ATA cycle. Examine
        // the phase before the port handler consumes it. No DMA side effects.
        internal bool TsRequestsWord(int port, bool write)
        {
            if (port != 0x10) return (port & 31) == 8 || (port & 31) == 16;
            return write ? tsPhase == BytePhase.WroteLow || tsPhase == BytePhase.WroteHigh
                         : tsPhase != BytePhase.ReadHigh;
        }
        private BytePhase BeginTsAccess()
        {
            tsMemory.AdvanceDma();
            var previous = tsPhase;
            tsPhase = BytePhase.None;
            return previous;
        }

        private void ReadTsIde(ushort address, ref byte value, ref bool handled)
        {
            if (handled) return;
            handled = true;
            var phase = BeginTsAccess();
            byte port = (byte)address;
            if (port == 0x11 || (port == 0x10 && phase == BytePhase.ReadHigh))
                value = (byte)m_ide_read;
            else if (port == 0x10 || port == 0x08)
            {
                ushort word = TsReadWord();
                value = (byte)word;
                m_ide_read = word >> 8;
                if (port == 0x10) tsPhase = BytePhase.ReadHigh;
            }
            else value = AtaRead(port == 0xc8 ? AtaReg.ControlAltStatus : (AtaReg)(port >> 5));
        }

        private void WriteTsIde(ushort address, byte value, ref bool handled)
        {
            if (handled) return;
            handled = true;
            var phase = BeginTsAccess();
            byte port = (byte)address;
            if (port == 0x11)
            {
                tsPhase = BytePhase.WroteHigh;
                m_ide_write = value;
            }
            else if (port == 0x10 && phase != BytePhase.WroteHigh && phase != BytePhase.WroteLow)
            {
                tsPhase = BytePhase.WroteLow;
                m_ide_write = value;
            }
            else if (port == 0x10 || port == 0x08)
            {
                int lo = phase == BytePhase.WroteLow ? m_ide_write : value;
                int hi = phase == BytePhase.WroteHigh ? m_ide_write : value;
                TsWriteWord((ushort)(lo | hi << 8));
            }
            else AtaWrite(port == 0xc8 ? AtaReg.ControlAltStatus : (AtaReg)(port >> 5), value);
        }

        protected virtual void WriteIde(ushort addr, byte value, ref bool handled)
        {
            if (handled)
                return;
            handled = true;

            if ((addr & 0xFF) == 0x11)
            {
                m_ide_write = value;
                m_ide_hi_byte_w = 0;
                m_ide_hi_byte_w1 = 1;
                return;
            }
            var data = value;
            if ((addr & 0xFE) == 0x10)
            {
                m_ide_hi_byte_w ^= 1;

                if (m_ide_hi_byte_w1 != 0) // Была запись в порт 0x11 (старший байт уже запомнен)
                {
                    m_ide_hi_byte_w1 = 0;
                }
                else
                {
                    if (m_ide_hi_byte_w != 0) // Запоминаем младший байт
                    {
                        m_ide_write = data;
                        return;
                    }
                    else // Меняем старший и младший байты местами (как этого ожидает write_hdd_5)
                    {
                        var tmp = (byte)m_ide_write;
                        m_ide_write = data;
                        data = tmp;
                    }
                }
            }
            else
            {
                m_ide_hi_byte_w = 0;
            }
            addr >>= 5;
            addr &= 7;
            if (addr != 0)
            {
                AtaWrite((AtaReg)addr, data);
            }
            else
            {
                var dataWord = (ushort)(data | (m_ide_write << 8));
                if (LogIo)
                {
                    Logger.Info("IDE WR DATA: #{0:X4} @ PC=#{1:X4}", dataWord, m_cpu.regs.PC);
                }
                m_ata.WriteData(dataWord);
            }
        }

        protected virtual void ReadIde(ushort addr, ref byte value, ref bool handled)
        {
            if (handled)
                return;
            handled = true;
            
            if ((addr & 0xFF) == 0x11)
            {
                m_ide_hi_byte_r = 0;
                value = (byte)m_ide_read;
                return;
            }

            if ((addr & 0xFE) == 0x10)
            {
                m_ide_hi_byte_r ^= 1;
                if (m_ide_hi_byte_r==0)
                {
                    value = (byte)m_ide_read;
                    return;
                }
            }
            else
            {
                m_ide_hi_byte_r = 0;
            }
            addr >>= 5;
            addr &= 7;
            if (addr != 0)
            {
                value = AtaRead((AtaReg)addr);
                return;
            }
            var dataWord = m_ata.ReadData();
            if (LogIo)
            {
                Logger.Info("IDE RD DATA: #{0:X4} @ PC=#{1:X4}", dataWord, m_cpu.regs.PC);
            }
            m_ide_read = (dataWord >> 8) & 0xFF;
            value = (byte)dataWord;
        }

        protected virtual void WriteIdeAltStatus(ushort addr, byte value, ref bool handled)
        {
            if (handled)
                return;
            handled = true;

            AtaWrite(AtaReg.ControlAltStatus, value);
        }

        protected virtual void ReadIdeAltStatus(ushort addr, ref byte value, ref bool handled)
        {
            if (handled)
                return;
            handled = true;

            value = AtaRead(AtaReg.ControlAltStatus);
        }


        private void AtaWrite(AtaReg ataReg, byte value)
        {
            if (LogIo)
            {
                Logger.Info("IDE WR {0,-13}: #{1:X2} @ PC=#{2:X4}", ataReg, value, m_cpu.regs.PC);
            }
            m_ata.Write(ataReg, value);
        }

        private byte AtaRead(AtaReg ataReg)
        {
            var value = m_ata.Read(ataReg);
            if (LogIo)
            {
                Logger.Info("IDE RD {0,-13}: #{1:X2} @ PC=#{2:X4}", ataReg, value, m_cpu.regs.PC);
            }
            return value;
        }

        private sealed class IdeMediaCommand : CommandDelegate, IMediaCommand
        {
            public IdeMediaCommand(
                Action<object> action,
                Func<object, bool> canExecute,
                string text,
                MediaCommandKind mediaKind,
                MediaCommandAction mediaAction)
                : base(action, canExecute, text)
            {
                MediaKind = mediaKind;
                MediaAction = mediaAction;
            }

            public MediaCommandKind MediaKind
            {
                get;
                private set;
            }

            public MediaCommandAction MediaAction { get; private set; }

            public int DriveIndex
            {
                get { return -1; }
            }

            public event EventHandler ExecutedSuccessfully;

            public void NotifyExecutedSuccessfully()
            {
                var handler = ExecutedSuccessfully;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            }
        }

        //--
        // ??m_ata.reset();
        // ??value = m_ata.read_intrq() & 0x80
        #endregion Private
    }
}
