using System;
using System.Linq;
using System.IO;
using System.Xml;
using System.Reflection;
using System.Collections.Generic;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Serializers;
using ZXMAK2.Dependency;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Entities;
using ZXMAK2.Resources;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Engine.Entities;
using ZXMAK2.Mvvm;


namespace ZXMAK2.Engine
{
    public sealed class BusManager : IBus, IBusManager, IKeyboardJoystickProvider
    {
        private bool m_connected = false;
        private bool m_sandBox = false;
        private String m_machineFile = null;
        private readonly CpuUnit m_cpu;
        private ICpuClock m_cpuClock;
        // Device types cannot change while connected. Cache only interface
        // references/capabilities, never mutable clock rates or timing results.
        private ICpuRefreshClock m_cpuRefreshClock;
        private IConditionalRefreshClock m_conditionalRefresh;
        private ICpuMemoryTiming m_cpuMemoryTiming;
        private ICpuPortTiming m_cpuPortTiming;
        private IDirectionalPortTiming m_directedTiming;
        private bool m_hasCpuClockBusSync;
        private int m_lastCpuClockMultiplier = 1;
        private int m_lastMaxCpuClockMultiplier = 1;
        private int m_cpuClockDivisorShift;
        private int m_cpuClockIntegralExtra;
        private long m_cpuClockRemainder;
        private bool m_cpuClockBusActive;
        private long m_cpuClockBusLastTact;
        private bool m_cpuMemoryReadSeen;
        private IUlaDevice m_ula;
        private IUlaFrameTiming m_ulaFrameTiming;
        private IUlaCurrentFrame m_currentFrame;
        private IDebuggable m_debuggable;
        private List<BusDeviceBase> m_deviceList = new List<BusDeviceBase>();
        private readonly EventManager m_eventManager;
        private readonly RzxHandler m_rzx;
        
        private IIconDescriptor[] m_iconDescList = new IIconDescriptor[0];
        private IconDescriptor m_iconPause = new IconDescriptor(
            "PAUSE",
            ResourceImages.OsdPause);
        private IFrameSound m_soundFrame;

        public event Action FrameReady;
        public event EventHandler BusConnected;
        public event EventHandler BusDisconnect;
        public event EventHandler ConfigChanged;

        public CpuUnit Cpu { get { return m_cpu; } }
        public ISerializeManager LoadManager { get; private set; }
        public ICommandManager CommandManager { get; set; }
        public IIconDescriptor[] IconDescriptorArray { get { return m_iconDescList; } }
        public IconDescriptor IconPause { get { return m_iconPause; } }
        
        public ModelId ModelId { get; set; }
        public string Name { get; set; }
        public int SampleRate { get; set; }
        public int MasterVolume { get; set; }
        // Called only while the VM is stopped; preserve device/timer/filter state.
        public void SetMasterVolumeLive(int value)
        {
            MasterVolume = Math.Max(0, Math.Min(200, value));
            var frame = m_soundFrame as FrameSound;
            if (frame != null) frame.SetMasterVolume(MasterVolume);
        }
        public bool UseLegacyAudioMix { get; set; }
        public bool IsConnected { get { return m_connected; } }

        public RzxHandler RzxHandler 
        {
            get { return m_rzx; }
        }
        
        public IFrameSound SoundFrame 
        { 
            get { return /* m_frameOpened ? null : */ m_soundFrame; } 
        }
            

        
        public BusManager()
        {
            m_cpu = new CpuUnit();
            m_rzx = new RzxHandler(m_cpu);
            m_eventManager = new EventManager(m_cpu, m_rzx);
            ConfigureCpuTimingHandlers();
            SampleRate = 44100;
            MasterVolume = 100;
            m_eventManager.ScanSig += EventManager_ScanSig;
        }


        public void Init(Spectrum spectrum, bool sandBox)
        {
            Init(spectrum, sandBox, null);
        }

        public void Init(Spectrum spectrum, bool sandBox, XmlNode initialConfig)
        {
            m_sandBox = sandBox;
            LoadManager = new LoadManager(spectrum);
            m_iconDescList = new IconDescriptor[0];
            if (CommandManager != null)
            {
                CommandManager.Clear();
            }

            m_deviceList.Clear();
            m_eventManager.Clear();

            if (initialConfig != null)
                LoadConfigXmlChecked(initialConfig);
            else
            {
                var config = new MachinesConfig();
                config.Load();
                LoadConfigXml(config.GetDefaultConfig());
            }
        }

        #region IBusManager

        IEventManager IBusManager.Events
        {
            get { return m_eventManager; }
        }

        void IBusManager.AddSerializer(IFormatSerializer serializer)
        {
            if (LoadManager != null)
                LoadManager.AddSerializer(serializer);
        }

        void IBusManager.RegisterIcon(IIconDescriptor iconDesc)
        {
            var list = new List<IIconDescriptor>(m_iconDescList);
            list.Add(iconDesc);
            m_iconDescList = list.ToArray();
        }

        void IBusManager.AddCommandUi(ICommand command)
        {
            if (CommandManager != null)
            {
                CommandManager.Add(command);
            }
        }

        CpuUnit IBusManager.CPU
        {
            get { return m_cpu; }
        }

        bool IBusManager.IsSandbox
        {
            get { return m_sandBox; }
        }

        String IBusManager.GetSatelliteFileName(string extension)
        {
            if (m_sandBox || string.IsNullOrEmpty(m_machineFile))
                return null;
            extension = extension.Trim();
            if (!extension.StartsWith("."))
                extension = "." + extension;
            var path = Path.ChangeExtension(m_machineFile, extension);
            PortablePaths.RequireInternal(path);
            return path;
        }

        public T FindDevice<T>()
            where T : class
        {
            var type = typeof(T);
            foreach (object device in m_deviceList)
            {
                if (type.IsAssignableFrom(device.GetType()))
                    return (T)device;
            }
            return null;
        }

        public List<T> FindDevices<T>()
            where T : class
        {
            var type = typeof(T);
            var list = new List<T>();
            foreach (object device in m_deviceList)
            {
                if (type.IsAssignableFrom(device.GetType()))
                    list.Add((T)device);
            }
            return list;
        }

        #endregion


        #region Device Add/Remove

        public byte GetKeyboardJoystickMask(ushort address)
        {
            byte pressed = 0;
            foreach (var device in m_deviceList)
            {
                var joystick = device as IJoystickKeyboardDevice;
                if (joystick != null) pressed |= joystick.GetKeyboardMask(address);
            }
            return pressed;
        }

        public void Add(BusDeviceBase device)
        {
            if (m_connected)
            {
                throw new InvalidOperationException("Cannot add device into connected bus!");
            }
            foreach (var device2 in m_deviceList)
            {
                if (device2.GetType() == device.GetType())
                {
                    throw new InvalidOperationException(
                        string.Format(
                            "Cannot add device {0}, because this device already exist!",
                            device.Name));
                }
            }
            if (device is IJtagDevice && FindDevice<IJtagDevice>() != null)
            {
                throw new InvalidOperationException(
                    string.Format(
                        "Cannot add second instance of JtagDevice! '{0}'",
                        device.Name));
            }
            var ula = device as IUlaDevice;
            if (ula != null)
            {
                if (m_ula != null)
                    throw new InvalidOperationException("Cannot add second ULA device!");
                else
                {
                    m_ula = ula;
                    m_ulaFrameTiming = ula as IUlaFrameTiming;
                    m_currentFrame = ula as IUlaCurrentFrame;
                }
            }
            device.BusOrder = m_deviceList.Count;
            m_deviceList.Add(device);
        }

        public void Remove(BusDeviceBase device)
        {
            if (m_connected)
                throw new InvalidOperationException("Cannot remove device from connected bus!");
            if (device is IUlaDevice)
            {
                if (m_ula != device)
                    throw new InvalidOperationException("Cannot remove non-existing ULA device!");
                else
                {
                    m_ula = null;
                    m_ulaFrameTiming = null;
                    m_currentFrame = null;
                }
            }
            m_deviceList.Remove(device);
        }

        public void Clear()
        {
            if (m_connected)
                throw new InvalidOperationException("Cannot remove device from connected bus!");
            m_ula = null;
            m_ulaFrameTiming = null;
            m_currentFrame = null;
            m_soundFrame = null;

            m_eventManager.Clear();
            m_deviceList.Clear();
        }

        #endregion

        public bool Connect()
        {
            bool success = true;
            if (m_connected)
                throw new InvalidOperationException("Cannot connect the bus which is already connected!");
            if (m_ula == null)
                throw new InvalidOperationException("ULA device is missing!");
            m_connected = true;
            m_eventManager.Clear();

            m_deviceList.Sort(DevicePriorityComparison);
            for (int i = 0; i < m_deviceList.Count; i++)
            {
                m_deviceList[i].BusOrder = i;
            }
            var soundRenderers = m_deviceList
                .OfType<ISoundRenderer>()
                .Concat(m_deviceList
                    .OfType<IAdditionalSoundRenderers>()
                    .SelectMany(device => device.SoundRenderers))
                .ToArray();
            foreach (var soundRenderer in soundRenderers)
            {
                soundRenderer.SampleRate = SampleRate;
            }
            if (LoadManager != null)
            {
                LoadManager.Clear();
            }
            m_iconDescList = new IconDescriptor[] { m_iconPause };
            if (CommandManager != null)
            {
                CommandManager.Clear();
            }
            foreach (var device in m_deviceList)
            {
                try 
                { 
                    device.BusInit(this); 
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    success = false; 
                }
            }
            var cpuClockDevices = m_deviceList.OfType<ICpuClock>().ToArray();
            if (cpuClockDevices.Length > 1)
            {
                Logger.Error("More than one CPU clock controller is configured");
                success = false;
                m_cpuClock = null;
            }
            else
            {
                m_cpuClock = cpuClockDevices.FirstOrDefault();
            }
            m_cpuRefreshClock = m_cpuClock as ICpuRefreshClock;
            m_cpuMemoryTiming = m_cpuClock as ICpuMemoryTiming;
            m_cpuPortTiming = m_cpuClock as ICpuPortTiming;
            m_directedTiming = m_cpuPortTiming as IDirectionalPortTiming;
            m_hasCpuClockBusSync = m_cpuClock is ICpuClockBusSync;
            ConfigureCpuTimingHandlers();
            m_lastCpuClockMultiplier = 1;
            m_lastMaxCpuClockMultiplier = 1;
            m_cpuClockDivisorShift = 0;
            m_cpuClockIntegralExtra = 0;
            m_cpuClockRemainder = 0;
            m_frameTactCount = m_ula.FrameTactCount;
            m_fixedFrameOrigin = 0;
            foreach (var device in m_deviceList)
            {
                device.ConfigChanged += Device_OnConfigChanged;
                try 
                { 
                    device.BusConnect(); 
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    success = false; 
                }
            }
            OnBeginFrame();
            if (m_debuggable != null)
            {
                var jtag = FindDevice<IJtagDevice>();
                if (jtag != null)
                    jtag.Attach(m_debuggable);
            }
            var sourceGains = soundRenderers.Select(renderer =>
            {
                var owner = m_deviceList.FirstOrDefault(device =>
                    device is ISoundSourceGainConfiguration &&
                    (ReferenceEquals(device, renderer) ||
                     (device is IAdditionalSoundRenderers &&
                      ((IAdditionalSoundRenderers)device).SoundRenderers
                          .Any(source => ReferenceEquals(source, renderer)))));
                return owner != null
                    ? ((ISoundSourceGainConfiguration)owner).OutputGainPercent
                    : 100;
            }).ToArray();
            m_soundFrame = new FrameSound(
                SampleRate,
                soundRenderers.Select(sr => sr.AudioBuffer),
                m_deviceList
                    .OfType<ISoundMixerConfiguration>()
                    .Any(configuration => configuration.RejectDc),
                MasterVolume,
                sourceGains,
                !UseLegacyAudioMix);
            // TS-Conf retains its IDE profile while another device occupies
            // that connector. Only the active transport returns a frame.
            var transports = m_deviceList.OfType<IAuxiliaryPcm>().ToArray();
            if (transports.Length != 0)
                ((FrameSound)m_soundFrame).BindAuxiliaryWithGain(delegate(out int gain)
                {
                    gain = 100;
                    foreach (var transport in transports)
                    {
                        var pcm = transport.CompletedPcm;
                        if (pcm == null) continue;
                        var adjustable = transport as IAuxiliaryPcmGain;
                        if (adjustable != null) gain = adjustable.AuxiliaryGainPercent;
                        return pcm;
                    }
                    return null;
                });
            OnBusConnected();
            return success;
        }

        public void Disconnect()
        {
            DisconnectCore(false);
        }

        public void DisconnectChecked()
        {
            DisconnectCore(true);
        }

        private void DisconnectCore(bool strict)
        {
            if (!m_connected)
                return;
            m_connected = false;
            m_cpuClock = null;
            m_cpuRefreshClock = null;
            m_cpuMemoryTiming = null;
            m_cpuPortTiming = null;
            m_directedTiming = null;
            m_hasCpuClockBusSync = false;
            ConfigureCpuTimingHandlers();
            m_cpuClockRemainder = 0;
            OnEndFrame();
            OnBusDisconnect();
            m_soundFrame = null;
            if (LoadManager != null)
            {
                LoadManager.Clear();
            }
            m_iconDescList = new IconDescriptor[0];
            if (CommandManager != null)
            {
                CommandManager.Clear();
            }
            if (m_debuggable != null)
            {
                var jtag = FindDevice<IJtagDevice>();
                if (jtag != null)
                    jtag.Detach();
            }
            var errors = new List<Exception>();
            foreach (var device in m_deviceList)
            {
                device.ConfigChanged -= Device_OnConfigChanged;
                try
                {
                    device.BusDisconnect();
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    errors.Add(ex);
                }
            }
            m_eventManager.Clear();
            if (strict && errors.Count != 0)
                throw new AggregateException("Cannot save and disconnect the current machine.", errors);
        }

        private void OnBusConnected()
        {
            var handler = BusConnected;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void OnBusDisconnect()
        {
            var handler = BusDisconnect;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void Device_OnConfigChanged(object sender, EventArgs e)
        {
            var handler = ConfigChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        internal void SetDebuggable(IDebuggable dbg)
        {
            if (m_debuggable != null || dbg == null)
                throw new NotSupportedException("Assign for IDebuggable allowed only once!");
            m_debuggable = dbg;
            if (m_connected)
            {
                var jtag = FindDevice<IJtagDevice>();
                if (jtag != null)
                    jtag.Attach(m_debuggable);
            }
        }

        private int m_frameTactCount;
        private long m_fixedFrameOrigin;

        private int GetFixedFrameOffset(long tact)
        {
            // The cache is always a non-negative multiple of the fixed
            // period. Jumps, rewinds and negative debugger times keep %.
            if (tact >= m_fixedFrameOrigin)
            {
                long offset = tact - m_fixedFrameOrigin;
                if (offset < m_frameTactCount)
                    return (int)offset;
            }
            int result = (int)(tact % m_frameTactCount);
            if (tact >= 0)
                m_fixedFrameOrigin = tact - result;
            return result;
        }

        public int GetFrameTact()
        {
            var timing = m_ulaFrameTiming;
            return timing != null ? timing.GetFrameTact(m_cpu.Tact) :
                (int)(m_cpu.Tact % m_frameTactCount);
        }

        private bool m_frameOpened = false;

        private void OnBeginFrame()
        {
            if (m_frameOpened)
            {
                Logger.Warn("Trying to begin frame twice");
                return;
            }
            m_frameOpened = true;

            var timing = m_ulaFrameTiming;
            if (timing != null)
                timing.BeginFrameTiming(m_cpu.Tact);
            m_eventManager.BeginFrame();
        }

        private void OnEndFrame()
        {
            if (!m_frameOpened)
            {
                Logger.Warn("Trying to end frame twice");
                return;
            }
            m_frameOpened = false;

            m_eventManager.EndFrame();
            var soundFrame = m_soundFrame;
            if (soundFrame != null)
            {
                soundFrame.Refresh();
            }
            var readyHandler = FrameReady;
            if (readyHandler != null)
            {
                readyHandler();
            }
        }

        private int m_lastFrameTact = int.MaxValue;

        public void ExecCycle()
        {
            int frameTact;
            bool frameComplete;
            var timing = m_ulaFrameTiming;
            var current = m_currentFrame;
            if (current != null)
            {
                frameTact = current.GetCurrentFrameOffset(m_cpu.Tact);
                frameComplete = frameTact < 0;
            }
            else if (timing == null)
            {
                frameTact = GetFixedFrameOffset(m_cpu.Tact);
                frameComplete = frameTact < m_lastFrameTact;
            }
            else
            {
                frameTact = timing.GetFrameTact(m_cpu.Tact);
                frameComplete = timing.IsFrameComplete(m_cpu.Tact);
            }
            if (frameComplete)
            {
                OnEndFrame();
                OnBeginFrame();
                if (timing != null)
                    frameTact = GetFrameTact();
            }
            m_lastFrameTact = frameTact;

            m_cpu.INT = m_rzx.IsPlayback ?
                m_rzx.CheckInt(frameTact) :
                m_ula.CheckInt(frameTact);
            m_eventManager.PreCycle();

            var clockMultiplier = 1;
            var maxClockMultiplier = 1;
            if (m_cpuClock != null)
            {
                clockMultiplier = m_cpuClock.CpuClockMultiplier;
                maxClockMultiplier = m_cpuClock.MaxCpuClockMultiplier;
                if (clockMultiplier < 1 ||
                    maxClockMultiplier < clockMultiplier ||
                    maxClockMultiplier > 16)
                {
                    Logger.Error(
                        "Invalid CPU clock ratio: current={0}, maximum={1}",
                        clockMultiplier,
                        maxClockMultiplier);
                    clockMultiplier = 1;
                    maxClockMultiplier = 1;
                }
            }
            if (clockMultiplier != m_lastCpuClockMultiplier ||
                maxClockMultiplier != m_lastMaxCpuClockMultiplier)
            {
                m_cpuClockRemainder = 0;
                m_lastCpuClockMultiplier = clockMultiplier;
                m_lastMaxCpuClockMultiplier = maxClockMultiplier;
                m_cpuClockDivisorShift = GetClockDivisorShift(clockMultiplier);
                m_cpuClockIntegralExtra = maxClockMultiplier % clockMultiplier == 0
                    ? maxClockMultiplier / clockMultiplier - 1 : -1;
            }

            var startTact = m_cpu.Tact;
            var synchronizeBus = m_hasCpuClockBusSync;
            m_cpuClockBusActive = synchronizeBus && clockMultiplier < maxClockMultiplier;
            m_cpuClockBusLastTact = startTact;
            m_cpuMemoryReadSeen = false;
            try
            {
                m_cpu.ExecCycle();
                // Providers without the optional interface retain their
                // existing instruction-end scaling and callback timestamps.
                if (!synchronizeBus && clockMultiplier < maxClockMultiplier)
                {
                    var elapsed = m_cpu.Tact - startTact;
                    m_cpuClockRemainder +=
                        elapsed * (maxClockMultiplier - clockMultiplier);
                    m_cpu.Tact += m_cpuClockRemainder / clockMultiplier;
                    m_cpuClockRemainder %= clockMultiplier;
                }
            }
            finally
            {
                try { SynchronizeCpuClock(); }
                finally { m_cpuClockBusActive = false; }
            }
        }

        private void ConfigureCpuTimingHandlers()
        {
            // Only omit callbacks that are identity operations for this fixed
            // controller type. Do NOT detach at a particular current rate:
            // a live clock (e.g. Evo) can switch ratios inside a bus access.
            m_eventManager.SyncCpuClock = m_hasCpuClockBusSync
                ? (Action)SynchronizeCpuClock : null;
            m_eventManager.CompleteMemoryAccess = m_hasCpuClockBusSync && m_cpuMemoryTiming != null
                ? (EventManager.CompleteMemoryProc)CompleteCpuMemoryAccess : null;
            m_eventManager.InvalidateMemoryBuffer = m_hasCpuClockBusSync && m_cpuMemoryTiming != null
                ? (Action)InvalidateCpuMemoryBuffer : null;
            m_eventManager.ApplyPortTiming = m_hasCpuClockBusSync && m_cpuPortTiming != null
                ? (Action<ushort, bool>)ApplyCpuPortTiming : null;
            m_conditionalRefresh = m_cpuRefreshClock as IConditionalRefreshClock;
            m_cpu.REFRESH = m_hasCpuClockBusSync && m_cpuRefreshClock != null
                ? (m_conditionalRefresh != null ? (Action)RefreshIfPending : RefreshCpuClock) : null;
        }

        private void RefreshIfPending()
        {
            // With an exact divisor there is no rounding at T3. The next bus
            // access (or end of instruction) accounts for the complete delta.
            if (m_cpuClockBusActive && (m_cpuClockIntegralExtra < 0 ||
                m_cpuClockRemainder != 0 || m_conditionalRefresh.RefreshPending))
                RefreshCpuClock();
        }

        private void RefreshCpuClock()
        {
            var clock = m_cpuRefreshClock;
            if (!m_cpuClockBusActive || clock == null)
                return;
            // Settle all elapsed raw CPU tacts at the old applied rate.
            SynchronizeCpuClock();
            clock.LatchClockAtRefresh();
            int current = clock.CpuClockMultiplier;
            int maximum = clock.MaxCpuClockMultiplier;
            if (current < 1 || maximum < current || maximum > 16)
                throw new InvalidOperationException("Invalid refresh CPU clock ratio.");
            if (current != m_lastCpuClockMultiplier ||
                maximum != m_lastMaxCpuClockMultiplier)
            {
                // Evo ratios 1/2/4 divide master ratio 8 exactly, so no
                // fractional remainder can be lost at a mode transition.
                m_cpuClockRemainder = 0;
                m_lastCpuClockMultiplier = current;
                m_lastMaxCpuClockMultiplier = maximum;
                m_cpuClockDivisorShift = GetClockDivisorShift(current);
                m_cpuClockIntegralExtra = maximum % current == 0
                    ? maximum / current - 1 : -1;
            }
            m_cpuClockBusLastTact = m_cpu.Tact;
        }

        private void CompleteCpuMemoryAccess(ushort address,
            CpuMemoryAccess access, ref byte value)
        {
            var timing = m_cpuMemoryTiming;
            if (!m_cpuClockBusActive || timing == null)
                return;
            // The legacy core routes prefix continuation fetches through
            // RDMEM. Only the first read in a segment is an opcode; indexed
            // CB displacement/opcode reads are ordinary reads.
            if (!m_cpuMemoryReadSeen && access == CpuMemoryAccess.Read &&
                !(m_cpu.XFX == CpuModeEx.Cb && m_cpu.FX != CpuModeIndex.None))
                access = CpuMemoryAccess.Opcode;
            if (access != CpuMemoryAccess.Write)
                m_cpuMemoryReadSeen = true;
            var delay = timing.CompleteMemoryAccess(address, access, m_cpu.Tact, ref value);
            if (delay < 0)
                throw new InvalidOperationException("Negative CPU memory delay.");
            m_cpu.Tact += delay;
            // Delay already uses master units. Exclude it from the next
            // raw-CPU-delta scaling, including final synchronization.
            m_cpuClockBusLastTact = m_cpu.Tact;
        }

        private void ApplyCpuPortTiming(ushort address, bool write)
        {
            var timing = m_cpuPortTiming;
            if (!m_cpuClockBusActive || timing == null)
                return;
            int delay = m_directedTiming != null ? m_directedTiming.GetPortWait(address, write) : timing.GetPortWait(address);
            if (delay < 0)
                throw new InvalidOperationException("Negative CPU port delay.");
            m_cpu.Tact += delay;
            m_cpuClockBusLastTact = m_cpu.Tact; // already master units
        }

        private void InvalidateCpuMemoryBuffer()
        {
            var timing = m_cpuMemoryTiming;
            if (m_cpuClockBusActive && timing != null)
                timing.InvalidateMemoryBuffer();
        }

        private void SynchronizeCpuClock()
        {
            if (!m_cpuClockBusActive)
                return;
            var elapsed = m_cpu.Tact - m_cpuClockBusLastTact;
            // At M1 entry no raw clocks have elapsed. A nonzero remainder
            // still follows the exact accumulator path below.
            if (elapsed == 0 && m_cpuClockRemainder == 0)
                return;
            if (elapsed < 0)
                throw new InvalidOperationException("CPU clock moved backwards during an active bus cycle.");
            // Exact integral ratio, bounded delta: no 64-bit divide/multiply
            // helpers are needed on x86. A long overrun or a fractional ratio
            // uses the original accumulator below. The guard also bounds the
            // ORIGINAL accumulator product, so overflow semantics are kept.
            if (m_cpuClockIntegralExtra >= 0 && m_cpuClockRemainder == 0 &&
                elapsed <= int.MaxValue / 16)
            {
                m_cpu.Tact += (int)elapsed * m_cpuClockIntegralExtra;
                m_cpuClockBusLastTact = m_cpu.Tact;
                return;
            }
            m_cpuClockRemainder += elapsed *
                (m_lastMaxCpuClockMultiplier - m_lastCpuClockMultiplier);
            // All ordinary Evo divisors are powers of two. On x86 the old
            // long division/remainder each call a runtime helper, at every
            // memory/IO boundary. Keep the exact accumulator and timestamps;
            // only replace positive integer division with its identity.
            // Non-power-of-two clocks and overflowed negative values retain
            // the original signed division semantics (truncation to zero).
            if (m_cpuClockDivisorShift >= 0 && m_cpuClockRemainder >= 0)
            {
                m_cpu.Tact += m_cpuClockRemainder >> m_cpuClockDivisorShift;
                m_cpuClockRemainder &= m_lastCpuClockMultiplier - 1;
            }
            else
            {
                m_cpu.Tact += m_cpuClockRemainder / m_lastCpuClockMultiplier;
                m_cpuClockRemainder %= m_lastCpuClockMultiplier;
            }
            m_cpuClockBusLastTact = m_cpu.Tact;
        }

        private static int GetClockDivisorShift(int divisor)
        {
            switch (divisor)
            {
                case 1: return 0;
                case 2: return 1;
                case 4: return 2;
                case 8: return 3;
                case 16: return 4;
                default: return -1;
            }
        }

        private void EventManager_ScanSig()
        {
            int frameTact = GetFrameTact();
            m_cpu.INT = m_rzx.IsPlayback ?
                m_rzx.CheckInt(frameTact) :
                m_ula.CheckInt(frameTact);
        }

        internal String MachineFile
        {
            get { return m_machineFile; }
            set { m_machineFile = value; }
        }

        public string ProfileId { get; private set; }

        public int FrameTactCount 
        { 
            get { return m_ulaFrameTiming != null ? m_ula.FrameTactCount : m_frameTactCount; }
        }

        public void LoadConfigXml(XmlNode busNode)
        {
            LoadConfigXmlCore(busNode, false);
        }

        public void LoadConfigXmlChecked(XmlNode busNode)
        {
            LoadConfigXmlCore(busNode, true);
        }

        private void LoadConfigXmlCore(XmlNode busNode, bool strict)
        {
            //LogAgent.Debug("time begin BusManager.LoadConfig");
            Disconnect();

            Name = null;
            ProfileId = GetAttrString(busNode, "profileId");
            if (string.Equals(ProfileId, "TSConf", StringComparison.OrdinalIgnoreCase))
                busNode = MachinesConfig.UpgradeTsDevices(busNode);
            if (busNode.Attributes["name"] != null)
            {
                Name = busNode.Attributes["name"].InnerText;
            }
            MasterVolume = 100;
            bool legacyAudio;
            UseLegacyAudioMix = bool.TryParse(GetAttrString(busNode, "legacyAudioMix"), out legacyAudio) && legacyAudio;
            int masterVolume;
            if (int.TryParse(GetAttrString(busNode, "masterVolume"), out masterVolume) &&
                masterVolume >= 0 && masterVolume <= 200)
            {
                MasterVolume = masterVolume;
            }
            ModelId = ModelId.None;
            if (busNode.Attributes["modelId"] != null)
            {
                var value = busNode.Attributes["modelId"].InnerText;
                var modelId = ModelId.None;
                if (!Enum.TryParse<ModelId>(value, out modelId))
                {
                    Logger.Warn("Unknown modelId: {0}", value);
                }
                else
                {
                    ModelId = modelId;
                }
            }

            // store old devices to allow reuse & save state
            var oldDevices = new Dictionary<string, BusDeviceBase>();
            foreach (BusDeviceBase device in m_deviceList)
            {
                oldDevices.Add(getDeviceKey(device.GetType()), device);
            }
            Clear();
            var orderCounter = 0;
            // "Device"
            var deviceNodes = busNode.ChildNodes
                .OfType<XmlNode>()
                .Where(node => string.Compare(node.Name, "Device", true) == 0)
                .Where(node => !string.IsNullOrEmpty(GetAttrString(node, "type")))
                .Where(node => GetAttrString(node, "type").Trim() != string.Empty);
            foreach (XmlNode node in deviceNodes)
            {
                try
                {
                    var fullTypeName = GetAttrString(node, "type");
                    var type = GetTypeByName(fullTypeName, GetAttrString(node, "assembly"));
                    if (type == null)
                    {
                        if (strict) throw new InvalidOperationException("Device type not found: " + fullTypeName);
                        Logger.Error("Type not found: {0}", fullTypeName);
                        continue;
                    }
                    if (!typeof(BusDeviceBase).IsAssignableFrom(type))
                    {
                        if (strict) throw new InvalidOperationException("Invalid device: " + fullTypeName);
                        Logger.Error("Invalid Device: {0}", type.FullName);
                        continue;
                    }
                    BusDeviceBase device = null;
                    string key = getDeviceKey(type);
                    if (oldDevices.ContainsKey(key))
                    {
                        //reuse
                        device = oldDevices[key];
                    }
                    else
                    {
                        //create new
                        device = (BusDeviceBase)Activator.CreateInstance(type);
                    }
                    device.BusOrder = orderCounter++;

                    device.LoadConfigXml(node);
                    Add(device);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    if (strict) throw;
                    Locator.Resolve<IUserMessage>()
                        .Error("Load device failed: {0}", ex.Message);
                }
            }
            Sort();
            var connected = Connect();
            if (strict && !connected) throw new InvalidOperationException("Cannot connect the requested machine configuration.");
            //LogAgent.Debug("time end BusManager.LoadConfig");
        }

        private static string GetNameByType(Type type)
        {
            return string.Format(
                "{0}, {1}",
                type.FullName,
                type.Assembly.GetName().Name);
        }

        private static bool CheckIsLocalAssembly(Assembly asm)
        {
            return PortablePaths.IsInternal(asm.Location);
        }

        private static Type GetTypeByName(string fullTypeName, string oldAsmName)
        {
            var asmName = (string)null;
            var typeName = fullTypeName;
            if (fullTypeName.Contains(','))
            {
                var nameParts = fullTypeName.Split(',')
                    .Select(namePart => namePart.Trim());
                typeName = nameParts.First();
                asmName = nameParts.Skip(1).First();
            }
            asmName = GetTrimmedString(asmName);
            if (asmName == null)
            {
                asmName = "ZXMAK2.Hardware";
            }
            var asm = asmName != null ?
                Assembly.Load(asmName) :
                oldAsmName != null ? Assembly.LoadFrom(oldAsmName) : null;
            if (asm != null)
            {
                return asm.GetType(typeName);
            }
            return null;
        }

        private static string GetTrimmedString(string value)
        {
            if (value == null)
            {
                return null;
            }
            value = value.Trim();
            if (value == string.Empty)
            {
                return null;
            }
            return value;
        }

        private static string GetAttrString(XmlNode node, string name)
        {
            var attr = node.Attributes[name];
            if (attr == null)
            {
                return null;
            }
            return attr.InnerText;
        }

        private string getDeviceKey(Type type)
        {
            string asm = string.Empty;
            if (type.Assembly != Assembly.GetExecutingAssembly())
                asm = type.Assembly.Location;
            return string.Format("{0}|{1}", asm, type.FullName);
        }

        public void SaveConfigXml(XmlNode busNode)
        {
            SaveConfigXmlCore(busNode, false);
        }

        public void SaveConfigXmlChecked(XmlNode busNode)
        {
            SaveConfigXmlCore(busNode, true);
        }

        private void SaveConfigXmlCore(XmlNode busNode, bool strict)
        {
            //LogAgent.Debug("time begin BusManager.SaveConfig");
            if (!string.IsNullOrEmpty(Name))
            {
                var el = (XmlElement)busNode;
                el.SetAttribute("name", Name);
            }
            if (ModelId != ModelId.None)
            {
                var el = (XmlElement)busNode;
                el.SetAttribute("modelId", ModelId.ToString());
            }
            if (!string.IsNullOrEmpty(ProfileId))
                ((XmlElement)busNode).SetAttribute("profileId", ProfileId);
            if (MasterVolume != 100)
            {
                var el = (XmlElement)busNode;
                el.SetAttribute("masterVolume", MasterVolume.ToString());
            }
            ((XmlElement)busNode).RemoveAttribute("legacyAudioMix");
            if (UseLegacyAudioMix)
                ((XmlElement)busNode).SetAttribute("legacyAudioMix", "true");
            foreach (var device in m_deviceList)
            {
                try
                {
                    var type = device.GetType();
                    var fullTypeName = GetNameByType(type);
                    var xe = busNode.OwnerDocument.CreateElement("Device");
                    xe.SetAttribute("type", fullTypeName);
                    if (!CheckIsLocalAssembly(type.Assembly))
                    {
                        // non local assembly
                        xe.SetAttribute("assembly", type.Assembly.Location);
                    }
                    var node = busNode.AppendChild(xe);
                    device.SaveConfigXml(node);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    if (strict) throw;
                }
            }
            //LogAgent.Debug("time end BusManager.SaveConfig");
        }

        public void Sort()
        {
            m_deviceList.Sort(DevicePriorityComparison);
            for (int i = 0; i < m_deviceList.Count; i++)
                m_deviceList[i].BusOrder = i;
        }

        private static int DevicePriorityComparison(
            BusDeviceBase x,
            BusDeviceBase y)
        {
            if (x == y)
                return 0;
            if (x is IUlaDevice)      // should be first
                return -1;
            if (x is IMemoryDevice)   // should be last
                return 1;
            if (y is IUlaDevice)      // should be first
                return 1;
            if (y is IMemoryDevice)   // should be last
                return -1;
            // priority for other devices is not implemented yet
            return x.BusOrder < y.BusOrder ?
                -1 :
                x.BusOrder > y.BusOrder ? 1 : 0;
        }

        public void RequestNmi(int timeOut)
        {
            m_eventManager.RequestNmi(timeOut);
            //m_pendingNmiLastTact = m_cpu.Tact;
            //m_pendingNmi = timeOut;
        }
    }
}
