using System;
using System.IO;
using System.Xml;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;

using ZXMAK2.Engine.Cpu;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Services;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Engine.Entities;
using ZXMAK2.Mvvm;
using System.Drawing;



namespace ZXMAK2.Engine
{
    public sealed class VirtualMachine : IVirtualMachine, IDebuggable
    {
        #region Fields

        private readonly object m_sync = new object();
        private readonly AutoResetEvent m_startedEvent = new AutoResetEvent(false);
        private Thread m_thread = null;
        private IFrameVideo m_blankData = new FrameVideo(320, 240, 1F);

        private string m_name = "ZX Spectrum Clone";
        private string m_description = "N/A";
        private bool m_isConfigUpdate;
        private string m_configFileName = string.Empty;
        private bool m_profileManaged;
        private bool m_profileReady = true;


        private IHostService m_host;

        public Spectrum Spectrum { get; private set; }
        public IBus Bus { get { return Spectrum.BusManager; } }

        
        public int DebugFrameStartTact 
        { 
            get { return Spectrum.FrameStartTact; } 
        }

        #endregion Fields


        #region .ctor

        public unsafe VirtualMachine(IHostService host, ICommandManager commandManager)
        {
            m_host = host;
            Spectrum = new Spectrum();
            Spectrum.UpdateState += OnUpdateState;
            Spectrum.Breakpoint += OnBreakpoint;
            Spectrum.BusManager.FrameReady += Bus_OnFrameReady;
            Spectrum.BusManager.CommandManager = commandManager;
            Spectrum.BusManager.ConfigChanged += BusManager_OnConfigChanged;
            Spectrum.BusManager.SampleRate = host.SampleRate;
        }

        public void Dispose()
        {
            DoStop();
            if (m_host != null)
            {
                m_host.CancelPush();
            }
            Spectrum.BusManager.Disconnect();
            // Media may have switched to an owned copy while disconnecting
            // (floppy save), or on first HDD write. Persist the final paths.
            SaveConfig();
            m_startedEvent.Dispose();
        }

        #endregion .ctor


        #region Config

        public void LoadConfigXml(XmlNode parent)
        {
            var infoNode = parent["Info"];
            var busNode = parent["Bus"];
            if (busNode == null)
            {
                Logger.Error("Machine bus configuration not found!");
                throw new ArgumentException("Machine bus configuration not found!");
            }

            m_name = "ZX Spectrum Clone";
            m_description = "N/A";
            if (infoNode != null)
            {
                if (infoNode.Attributes["name"] != null)
                {
                    m_name = infoNode.Attributes["name"].InnerText;
                }
                if (infoNode.Attributes["description"] != null)
                {
                    m_description = infoNode.Attributes["description"].InnerText;
                }
            }
            m_isConfigUpdate = true;
            try
            {
                Spectrum.BusManager.LoadConfigXml(busNode);
            }
            finally
            {
                m_isConfigUpdate = false;
            }
            DoReset();
        }

        public void SaveConfigXml(XmlNode parent)
        {
            var xeInfo = parent.OwnerDocument.CreateElement("Info");
            if (m_name != "ZX Spectrum Clone")
            {
                xeInfo.SetAttribute("name", m_name);
            }
            if (m_description != "N/A")
            {
                xeInfo.SetAttribute("description", m_description);
            }
            parent.AppendChild(xeInfo);
            var xeBus = parent.OwnerDocument.CreateElement("Bus");
            var busNode = parent.AppendChild(xeBus);
            m_isConfigUpdate = true;
            try
            {
                if (m_profileManaged) Spectrum.BusManager.SaveConfigXmlChecked(busNode);
                else Spectrum.BusManager.SaveConfigXml(busNode);
            }
            finally
            {
                m_isConfigUpdate = false;
            }
        }

        private void BusManager_OnConfigChanged(object sender, EventArgs e)
        {
            if (!m_isConfigUpdate)
            {
                SaveConfig();
            }
        }

        public void OpenConfig(string fileName)
        {
            fileName = Path.GetFullPath(fileName);
            if (m_profileManaged)
            {
                if (IsRunning) throw new InvalidOperationException("Stop the machine before importing a profile.");
                var imported = MachineProfiles.Read(fileName);
                var sourceRoot = Path.GetDirectoryName(fileName);
                if (imported.DocumentElement.GetAttribute("pathsRelativeTo") == "Emulator")
                {
                    if (PortablePaths.IsInternal(fileName)) sourceRoot = PortablePaths.Root;
                    else
                    {
                        while (sourceRoot != null && !File.Exists(Path.Combine(sourceRoot, "ZXMAK2.exe")))
                            sourceRoot = Path.GetDirectoryName(sourceRoot);
                        if (sourceRoot == null)
                            throw new InvalidDataException("Import this profile with its emulator folder so relative media paths can be resolved.");
                    }
                }
                RebaseMediaPaths(imported, sourceRoot);
                var state = MachineProfiles.Capture(fileName);
                var descriptorPath = Path.ChangeExtension(fileName, ".vmide");
                if (state[descriptorPath] != null)
                {
                    var descriptor = new XmlDocument();
                    using (var stream = new MemoryStream(state[descriptorPath])) descriptor.Load(stream);
                    RebaseMediaPaths(descriptor, sourceRoot);
                    using (var stream = new MemoryStream())
                    { descriptor.Save(stream); state[descriptorPath] = stream.ToArray(); }
                }
                var importedState = new Dictionary<string, byte[]>();
                foreach (var pair in state) importedState[Path.GetExtension(pair.Key)] = pair.Value;
                SwitchProfile(imported.DocumentElement["Bus"], false, importedState);
                return;
            }
            if (!PortablePaths.IsInternal(fileName))
            {
                var sourceFolder = Path.GetDirectoryName(fileName);
                var target = PortablePaths.NewSavePath(fileName, "Imported-Configurations");
                var imported = new XmlDocument();
                imported.Load(fileName);
                foreach (XmlAttribute reference in imported.SelectNodes("//@fileName|//@ideImage|//@sdImage|//@sdPath"))
                    if (!string.IsNullOrWhiteSpace(reference.Value) && !Path.IsPathRooted(reference.Value))
                        reference.Value = PortablePaths.Store(Path.Combine(sourceFolder, reference.Value));
                PortablePaths.WriteAtomic(target, output => imported.Save(output));
                foreach (var extension in new[] { ".cmos", ".vmide", ".nvram" })
                {
                    var satellite = Path.ChangeExtension(fileName, extension);
                    if (!File.Exists(satellite)) continue;
                    var destination = Path.ChangeExtension(target, extension);
                    if (extension == ".vmide")
                    {
                        var descriptor = new XmlDocument(); descriptor.Load(satellite);
                        var image = descriptor.SelectSingleNode("/IdeDiskDescriptor/Image/@fileName");
                        if (image != null && !string.IsNullOrWhiteSpace(image.Value) && !Path.IsPathRooted(image.Value))
                            image.Value = PortablePaths.Store(Path.Combine(sourceFolder, image.Value));
                        PortablePaths.WriteAtomic(destination, output => descriptor.Save(output));
                    }
                    else File.Copy(satellite, destination);
                }
                fileName = target;
            }
            using (var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                m_configFileName = fileName;
                Spectrum.BusManager.MachineFile = m_configFileName;
                OpenConfig(stream);
            }
        }

        private static void RebaseMediaPaths(XmlDocument xml, string sourceRoot)
        {
            foreach (XmlAttribute reference in xml.SelectNodes("//@fileName|//@ideImage|//@sdImage|//@sdPath|//@neoGsSdImage"))
                if (!string.IsNullOrWhiteSpace(reference.Value) && !Path.IsPathRooted(reference.Value))
                    reference.Value = PortablePaths.Store(Path.Combine(sourceRoot, reference.Value));
        }

        public void SaveConfig()
        {
            if (m_profileReady && !string.IsNullOrEmpty(m_configFileName))
            {
                PortablePaths.WriteAtomic(m_configFileName, SaveConfig);
            }
        }

        public void SaveConfigAs(string fileName)
        {
            fileName = Path.GetFullPath(fileName);
            PortablePaths.RequireInternal(fileName);
            PortablePaths.WriteAtomic(fileName, SaveConfig);
            // Export must not redirect live devices' cached state paths.
            if (m_profileManaged) return;
            m_configFileName = fileName;
            Spectrum.BusManager.MachineFile = m_configFileName;
        }

        public void OpenConfig(Stream stream)
        {
            var xml = new XmlDocument();
            xml.Load(stream);
            var root = xml.DocumentElement;
            if (root == null || string.Compare(root.Name, "VirtualMachine", true)!=0)
            {
                Logger.Error("Invalid Machine Configuration File");
                throw new ArgumentException("Invalid Machine Configuration File");
            }
            LoadConfigXml(root);
        }

        public void SaveConfig(Stream stream)
        {
            var xml = new XmlDocument();
            var root = xml.AppendChild(xml.CreateElement("VirtualMachine"));
            ((XmlElement)root).SetAttribute("pathsRelativeTo", "Emulator");
            SaveConfigXml(root);
            xml.Save(stream);
        }

        #endregion Config

        private IUlaDevice m_ula;

        public void RequestFrame()
        {
            PushFrame();
        }

        private void PushFrame(bool isRequested = true)
        {
            var host = m_host;
            if (host == null)
            {
                return;
            }
            var diagnostic = Spectrum.BusManager.FindDevice<IFrameDiagnosticProvider>();
            var infoFrame = new FrameInfo(
                Spectrum.BusManager.IconDescriptorArray,
                DebugFrameStartTact,
                m_instantUpdateTime,
                Spectrum.BusManager.SoundFrame.SampleRate,
                isRequested,
                diagnostic == null ? string.Empty : diagnostic.FrameDiagnosticText);
            var ula = m_ula ?? Spectrum.BusManager.FindDevice<IUlaDevice>();
            var videoFrame = ula != null && ula.VideoData != null ? ula.VideoData : m_blankData;
            FrameSize = videoFrame.Size;
            FrameRatio = videoFrame.Ratio;
            if (isRequested)
            {
                m_host.PushFrame(infoFrame, videoFrame, null);
                return;
            }
            var soundFrame = Spectrum.BusManager.SoundFrame;
            m_host.PushFrame(infoFrame, videoFrame, soundFrame);
        }

        public event EventHandler FrameSizeChanged;
        
        private Size _frameSize;

        public Size FrameSize
        {
            get { return _frameSize; }
            private set
            {
                _frameSize = value;
                var handler = FrameSizeChanged;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            }
        }

        private float _frameRatio;

        public float FrameRatio
        {
            get { return _frameRatio; }
            private set
            {
                _frameRatio = value;
                var handler = FrameSizeChanged;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            }
        }

        
        public Size GetFrameSize()
        {
            var ula = m_ula ?? Spectrum.BusManager.FindDevice<IUlaDevice>();
            var videoFrame = ula != null && ula.VideoData != null ? ula.VideoData : m_blankData;
            return videoFrame.Size;
        }

        private long _renderTime;

        private void Bus_OnFrameReady()
        {
            if (m_host == null)
            {
                _renderTime = 0;
                return;
            }
            var startTime = Stopwatch.GetTimestamp();
            PushFrame(false);
            _renderTime = Stopwatch.GetTimestamp() - startTime;
        }

        /// <summary>
        /// Debugger Update State
        /// </summary>
        private void OnUpdateState(object sender, EventArgs e)
        {
            Spectrum.BusManager.IconPause.Visible = !Spectrum.IsRunning;
            var handler = UpdateState;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
            var ula = Spectrum.BusManager.FindDevice<IUlaDevice>();
            if (ula != null)
            {
                ula.Flush();
            }
            PushFrame();
        }

        private void OnBreakpoint(object sender, EventArgs e)
        {
            m_bpTriggered = true;
            var handler = Breakpoint;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }


        #region spectrum

        public void Init()
        {
            Spectrum.Init();
            Spectrum.DebugReset();
            Spectrum.BusManager.SetDebuggable(this);
        }

        public string ConfigFileName { get { return m_configFileName; } }

        public void InitProfile(string fileName)
        {
            var profile = MachineProfiles.Read(fileName);
            MachineProfiles.ValidateFile(fileName, profile.DocumentElement["Bus"]);
            m_profileManaged = true;
            m_profileReady = false;
            m_configFileName = fileName;
            Spectrum.BusManager.MachineFile = fileName;
            m_isConfigUpdate = true;
            try
            {
                Spectrum.Init(profile.DocumentElement["Bus"]);
                Spectrum.DebugReset();
                Spectrum.BusManager.SetDebuggable(this);
                m_profileReady = true;
            }
            finally { m_isConfigUpdate = false; }
            MachineProfiles.Select(fileName);
        }

        /// <summary>Caller has confirmed pending media and stopped the guest.</summary>
        public void SwitchProfile(XmlNode nextBus, bool factoryReset = false,
            IDictionary<string, byte[]> importedState = null)
        {
            if (IsRunning) throw new InvalidOperationException("Stop the machine before switching profiles.");
            if (!m_profileManaged || !m_profileReady)
                throw new InvalidOperationException("No active machine profile.");
            if (m_host.IsCaptured) m_host.Uncapture();
            var destination = MachineProfiles.FileForId(MachineProfiles.GetId(nextBus));
            var previous = m_configFileName;
            var next = MachineProfiles.FromBus(nextBus);
            MachineProfiles.ValidateFile(previous, MachineProfiles.Read(previous).DocumentElement["Bus"]);
            if (factoryReset && !string.Equals(previous, destination, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Factory reset may only change the active profile.");
            // Validate/serialize before detaching anything. A failed write leaves the guest intact.
            MachineProfiles.CheckWritableSelection();
            MachineProfiles.CheckWritableState(previous);
            MachineProfiles.CheckWritableState(destination);
            SaveConfig();
            var previousConfig = MachineProfiles.Read(previous);
            var savedTarget = MachineProfiles.Capture(destination);
            bool targetTouched = false;
            m_profileReady = false;
            m_isConfigUpdate = true;
            try
            {
            // Disconnect may change a floppy's path after saving. Persist that final path.
                Spectrum.BusManager.DisconnectChecked();
                PortablePaths.WriteAtomic(previous, SaveConfig);
                previousConfig = MachineProfiles.Read(previous);
                // Include changes flushed on disconnect when resetting the current profile.
                savedTarget = MachineProfiles.Capture(destination);
                targetTouched = true;
                if (factoryReset)
                    foreach (var extension in MachineProfiles.StateExtensions)
                        if (extension != ".vmz") File.Delete(Path.ChangeExtension(destination, extension));
                if (importedState != null)
                    foreach (var extension in MachineProfiles.StateExtensions)
                    {
                        if (extension == ".vmz") continue;
                        var data = importedState[extension];
                        var path = Path.ChangeExtension(destination, extension);
                        if (data == null) { if (File.Exists(path)) File.Delete(path); }
                        else PortablePaths.WriteAtomic(path, stream => stream.Write(data, 0, data.Length));
                    }
                PortablePaths.WriteAtomic(destination, stream => next.Save(stream));
                LoadProfileDevices(destination, next);
                PortablePaths.WriteAtomic(destination, SaveConfig);
                MachineProfiles.Select(destination);
                m_profileReady = true;
            }
            catch (Exception error)
            {
                try
                {
                    Spectrum.BusManager.Disconnect();
                    if (targetTouched) MachineProfiles.Restore(savedTarget);
                    LoadProfileDevices(previous, previousConfig);
                    // Select(destination) is the final atomic commit. Retrying the
                    // same locked selector here would disable saves and switching
                    // even after the previous profile is fully connected again.
                    m_profileReady = true;
                }
                catch (Exception restoreError)
                {
                    throw new AggregateException("Profile restore failed. The machine is stopped; saved profiles are retained.", error, restoreError);
                }
                throw;
            }
            finally { m_isConfigUpdate = false; }
        }

        private void LoadProfileDevices(string path, XmlDocument profile)
        {
            Spectrum.BusManager.Clear();
            m_configFileName = path;
            Spectrum.BusManager.MachineFile = path;
            m_name = "ZX Spectrum Clone";
            m_description = "N/A";
            Spectrum.BusManager.LoadConfigXmlChecked(profile.DocumentElement["Bus"]);
            DoPowerCycle();
        }

        private unsafe void runThreadProc()
        {
            try
            {
                Spectrum.IsRunning = true;
                // DoRun must not return before the VM is observably running.
                // Otherwise an immediate reset/stop can race this thread and
                // execute Spectrum.DebugReset concurrently with ExecuteFrame.
                m_startedEvent.Set();

                var bus = Spectrum.BusManager;
                var host = m_host;
                using (var input = new InputAggregator(
                    host,
                    bus.FindDevices<IKeyboardDevice>().ToArray(),
                    bus.FindDevices<IMouseDevice>().ToArray(),
                    bus.FindDevices<IJoystickDevice>().ToArray()))
                {
                    m_ula = Spectrum.BusManager.FindDevice<IUlaDevice>();
                    var diagnosticClock = bus.FindDevice<ICpuClock>();

                    // main emulation loop
                    while (Spectrum.IsRunning)
                    {
                        var diagnostic = AudioDiagnostics.Current;
                        var inputStart = diagnostic != null ? Stopwatch.GetTimestamp() : 0;
                        input.Scan();
                        var startTime = Stopwatch.GetTimestamp();
                        Spectrum.ExecuteFrame();
                        var stopTime = Stopwatch.GetTimestamp();
                        m_instantUpdateTime = stopTime - startTime - _renderTime;
                        m_instantRenderTime = _renderTime;
                        if (diagnostic != null)
                        {
                            // ExecuteFrame includes the synchronous host callback.
                            // Exclude it exactly as the existing Debug Info does.
                            var work = Math.Max(0, stopTime - startTime - _renderTime);
                            diagnostic.Add(DiagnosticMetric.Frames);
                            diagnostic.Add(DiagnosticMetric.InputTicks, startTime - inputStart);
                            diagnostic.RecordGuestWork(work);
                            diagnostic.Observe(DiagnosticGauge.GuestFrameTicks, bus.FrameTactCount);
                            diagnostic.Observe(DiagnosticGauge.GuestClockMultiplier,
                                diagnosticClock != null ? diagnosticClock.CpuClockMultiplier : 1);
                        }
                    }

                    m_ula = null;
                }
                OnUpdateState(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private double m_instantUpdateTime;
        private double m_instantRenderTime;

        #endregion

        #region IDebuggable

        private bool m_bpTriggered;

        private void ResetHostKeyboard()
        {
            var keyboard = m_host.Keyboard as IResettableHostKeyboard;
            if (keyboard != null) keyboard.ResetState();
        }

        public void DoReset()
        {
            lock (m_sync)
            {
                var run = IsRunning;
                DoStop();
                m_bpTriggered = false;
                ResetHostKeyboard();
                Spectrum.DebugReset();
                if (run && !m_bpTriggered)
                {
                    DoRun();
                }
            }
            PushFrame();
        }

        public void DoPowerCycle()
        {
            lock (m_sync)
            {
                var run = IsRunning;
                DoStop();
                m_bpTriggered = false;

                ResetHostKeyboard();

                // A physical power cycle starts PentEvo with cleared RAM.
                // ERS keeps its initialized SD-card descriptor in RAM, so a
                // CPU-only reset is not sufficient after media replacement.
                var memory = Spectrum.BusManager.FindDevice<IMemoryDevice>();
                if (memory != null)
                {
                    foreach (var page in memory.RamPages)
                    {
                        Array.Clear(page, 0, page.Length);
                    }
                }

                Spectrum.DebugReset();
                Spectrum.CPU.Tact = 0;
                if (run && !m_bpTriggered)
                {
                    DoRun();
                }
            }
            PushFrame();
        }

        public void DoNmi()
        {
            lock (m_sync)
            {
                var run = IsRunning;
                DoStop();
                m_bpTriggered = false;
                Spectrum.DebugNmi();
                if (run && !m_bpTriggered)
                {
                    DoRun();
                }
            }
            PushFrame();
        }

        public void DoStepInto()
        {
            lock (m_sync)
            {
                Spectrum.DebugStepInto();
            }
            PushFrame();
        }

        public void DoStepOver()
        {
            lock (m_sync)
            {
                Spectrum.DebugStepOver();
            }
            PushFrame();
        }

        public void DoRun()
        {
            lock (m_sync)
            {
                if (!m_profileReady || !Spectrum.BusManager.IsConnected) return;
                if (IsRunning)
                {
                    return;
                }
                m_thread = null;
                m_thread = new Thread(new ThreadStart(runThreadProc));
                m_thread.Name = "ZXVM";
                if (Environment.ProcessorCount > 1)
                {
                    m_thread.Priority = ThreadPriority.AboveNormal;
                }
                m_thread.Start();
            }
            m_startedEvent.WaitOne();
            //OnUpdateVideo();
        }

        public void DoStop()
        {
            var thread = default(Thread);
            lock (m_sync)
            {
                if (!IsRunning || m_thread == null)
                {
                    return;
                }
                Spectrum.IsRunning = false;
                var host = m_host;
                if (host != null)
                {
                    host.CancelPush();
                }
                thread = m_thread;
                m_thread = null;
            }
            if (thread != null)
            {
                thread.Join();
            }
            PushFrame();
        }

        public void RaiseUpdateState()
        {
            Spectrum.RaiseUpdateState();
        }

        public byte ReadMemory(ushort addr)
        {
            var data = new byte[1];
            ReadMemory(addr, data, 0, 1);
            return data[0];
        }

        public void WriteMemory(ushort addr, byte value)
        {
            var data = new byte[1];
            data[0] = value;
            WriteMemory(addr, data, 0, 1);
        }

        public void ReadMemory(ushort addr, byte[] data, int offset, int length)
        {
            lock (m_sync)
            {
                var memory = Spectrum.BusManager.FindDevice<IMemoryDevice>();
                ushort ptr = addr;
                for (int i = 0; i < length; i++, ptr++)
                {
                    data[offset + i] = memory.RDMEM_DBG(ptr);
                }
            }
        }

        public void WriteMemory(ushort addr, byte[] data, int offset, int length)
        {
            lock (m_sync)
            {
                var memory = Spectrum.BusManager.FindDevice<IMemoryDevice>();
                ushort ptr = addr;
                for (int i = 0; i < length; i++, ptr++)
                {
                    memory.WRMEM_DBG(ptr, data[offset + i]);
                }
            }
            PushFrame();
        }

        public void AddBreakpoint(Breakpoint bp)
        {
            lock (m_sync)
            {
                Spectrum.DebugAddBreakpoint(bp);
            }
        }

        public void RemoveBreakpoint(Breakpoint bp)
        {
            lock (m_sync)
            {
                Spectrum.DebugRemoveBreakpoint(bp);
            }
        }

        public Breakpoint[] GetBreakpointList()
        {
            lock (m_sync)
            {
                return Spectrum.DebugGetBreakpointList();
            }
        }

        public void ClearBreakpoints()
        {
            lock (m_sync)
            {
                Spectrum.DebugClearBreakpoints();
            }
        }

        public event EventHandler UpdateState;
        public event EventHandler Breakpoint;

        public bool IsRunning
        {
            get { return Spectrum.IsRunning; }
        }

        public CpuUnit CPU
        {
            get { return Spectrum.CPU; }
        }

        public int GetFrameTact()
        {
            return Spectrum.BusManager.GetFrameTact();
        }

        public int FrameTactCount
        {
            get { return Spectrum.BusManager.FrameTactCount; }
        }

        public IRzxState RzxState
        {
            get { return Spectrum.BusManager.RzxHandler; }
        }

        #endregion
    }
}
