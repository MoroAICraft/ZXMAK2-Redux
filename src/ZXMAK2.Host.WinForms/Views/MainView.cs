using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using ZXMAK2.Dependency;
using ZXMAK2.Engine;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Host.Presentation.Interfaces;
using ZXMAK2.Host.WinForms.Mdx;
using ZXMAK2.Host.WinForms.Controls;
using ZXMAK2.Host.WinForms.Tools;
using ZXMAK2.Host.WinForms.Services;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Services;
using ZXMAK2.Resources;
using ZXMAK2.Mvvm;
using ZXMAK2.Mvvm.BindingTools;
using ZXMAK2.Host.WinForms.BindingTools;


namespace ZXMAK2.Host.WinForms.Views
{
    public partial class MainView : Form, IMainView, ICommandManager, INotifyPropertyChanged
    {
        #region Fields

        private readonly IResolver _resolver;
        private readonly BindingService _binding;
        private readonly ToolStripMenuItem _menuToolsQuickBoot = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _menuAudioDiagnostics = new ToolStripMenuItem("Audio diagnostics...");
        private readonly AudioDiagnosticReport _audioDiagnostics = new AudioDiagnosticReport();
        private AudioDiagnosticsForm _audioDiagnosticsForm;
        private readonly ToolStripMenuItem _menuEvoDisplayMode =
            new ToolStripMenuItem("EVO Display Mode");
        private readonly Timer _quickBootStateTimer = new Timer();
        // This is deliberately the only size constant for all three status dots.
        // It can be adjusted after visual feedback without redrawing the toolbar icons.
        private const int MediaStatusDotDiameter = 10;
        private const int MediaToolbarArtworkWidth = 52;
        private const int MediaToolbarArtworkHeight = 36;
        private const int MediaToolbarDropDownWidth = 74;
        private const int MediaToolbarDropDownHeight = 42;
        private readonly Dictionary<MediaStatusKind, ToolStripDropDownButton> _mediaButtons =
            new Dictionary<MediaStatusKind, ToolStripDropDownButton>();
        private readonly Dictionary<MediaStatusKind, MediaState?> _mediaMountedStates =
            new Dictionary<MediaStatusKind, MediaState?>();
        private readonly List<ToolStripItemBindingAdapter> _mediaItemAdapters =
            new List<ToolStripItemBindingAdapter>();
        private bool? _quickBootAvailable;
        private readonly ISuccessCommand[] _openSdCommands =
            new ISuccessCommand[2];
        private ISuccessCommand _mountFolderSdCommand;
        private ISuccessCommand _refreshFolderSdCommand;
        private ISuccessCommand _exportFolderSdCommand;
        private ToolStripMenuItem _exportSdMenuItem;
        private ToolStripMenuItem _refreshSdMenuItem;
        private readonly ISuccessCommand[] _ejectSdCommands =
            new ISuccessCommand[2];
        private readonly ToolStripMenuItem[] _ejectSdMenuItems =
            new ToolStripMenuItem[2];
        private readonly MediaState?[] _sdMountedStates = new MediaState?[2];
        private ISuccessCommand _openHddCommand;
        private ISuccessCommand _ejectHddCommand;
        private readonly ISuccessCommand[] _openFddCommands = new ISuccessCommand[4];
        private readonly ISuccessCommand[] _ejectFddCommands = new ISuccessCommand[4];
        private readonly ToolStripMenuItem[] _loadFddMenuItems = new ToolStripMenuItem[4];
        private readonly ToolStripMenuItem[] _ejectFddMenuItems =
            new ToolStripMenuItem[4];
        private readonly MediaState?[] _fddMountedStates = new MediaState?[4];
        private ISuccessCommand _connectOpticalCommand;
        private ISuccessCommand _ejectOpticalCommand;
        private ToolStripSplitButton _tapeButton;
        private ToolStripSplitButton _opticalButton;
        private ToolStripMenuItem _opticalEjectMenuItem;
        private MediaState? _tapeState;
        private MediaState? _opticalState;
        private readonly ToolStripMenuItem _tapeLoadMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _tapeEjectMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _tapePlayMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _tapeStopMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _tapeRewindMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _tapeQuickLoadMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _tapeAutoPlayMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _tapePlayerMenuItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _opticalSettingsMenuItem = new ToolStripMenuItem("CD-ROM Settings...");

        private IHostService _host;

        //private Size _size;
        private Point _location;
        private FormBorderStyle _style;
        private bool _isToolBarPopupActive;
        private bool _isFullScreenChanging;
        private bool _isFormShown;
        private bool _openingExternalFile;
        private readonly HostKeyboardRouter _keyboardRouter = new HostKeyboardRouter();
        private HostKeyboardMessageFilter _keyboardMessages;

        internal HostKeyboardRouter KeyboardRouter { get { return _keyboardRouter; } }

        #endregion Fields


        static MainView()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => Logger.Error(e.Exception, "Application.ThreadException");
        }

        public MainView(IResolver resolver)
        {
            _resolver = resolver;
            _binding = new BindingService();
            _binding.RegisterAdapterFactory<Control>(
                arg => new ControlBindingAdapter(arg));
            _binding.RegisterAdapterFactory<ToolStripItem>(
                arg => new ToolStripItemBindingAdapter(arg));

            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
            InitializeComponent();
            _keyboardMessages = new HostKeyboardMessageFilter(this, _keyboardRouter);
            _keyboardMessages.TrackStrip(mnuStrip);
            _keyboardMessages.TrackStrip(tbrStrip);
            InitializeEvoDisplayMenu();
            InitializePixelScaling();
            InitializeRecording();
            InitializeMediaToolbar();
            var setup = new ToolStripMenuItem("Reset to TS-BIOS Setup") {
                Name = "menuVmTsSetup", ShortcutKeyDisplayString = "Shift+F12", Visible = false
            };
            menuVm.DropDownItems.Insert(menuVm.DropDownItems.IndexOf(menuVmWarmReset) + 1, setup);
            menuVm.DropDownOpening += delegate {
                var model = DataContext as IMainViewModel;
                setup.Visible = model != null && model.HasBiosSetup;
            };
            setup.Click += delegate { TryOpenBiosSetup(); };
            TrackHostMenu(menuFile);
            TrackHostMenu(menuView);
            TrackHostMenu(menuVm);
            TrackHostMenu(menuTools);
            TrackHostMenu(menuHelp);
            TrackHostMenu(tbrDropDownMachines);
            Icon = ResourceImages.IconApp;
            LoadMachineMenu();

            Bind();
            InitializeKeyboardShortcuts();

            _quickBootStateTimer.Interval = 100;
            _quickBootStateTimer.Tick += QuickBootStateTimer_OnTick;
            _quickBootStateTimer.Start();
            menuTools.DropDownOpening += MenuTools_OnDropDownOpening;
            _menuAudioDiagnostics.Click += (sender, args) => ShowAudioDiagnostics();
        }

        private void ShowAudioDiagnostics()
        {
            if (_audioDiagnosticsForm == null || _audioDiagnosticsForm.IsDisposed)
                _audioDiagnosticsForm = new AudioDiagnosticsForm(_audioDiagnostics, GetAudioDiagnosticMetadata);
            if (!_audioDiagnosticsForm.Visible) _audioDiagnosticsForm.Show(this);
            _audioDiagnosticsForm.Activate();
        }

        private IDictionary<string, string> GetAudioDiagnosticMetadata()
        {
            var model = DataContext as ZXMAK2.Host.Presentation.MainViewModel;
            var result = model == null ? new Dictionary<string, string>() : model.GetAudioDiagnosticMetadata();
            result["Video.PixelScaling"] = renderVideo.ScalingStatus;
            if (_host != null)
            {
                result["Host.Type"] = _host.GetType().FullName;
                result["Host.SampleRate"] = _host.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                result["Host.SyncSource"] = _host.SyncSource.ToString();
                result["Host.MediaRecorderActive"] = (_host.MediaRecorder != null).ToString();
            }
            return result;
        }

        private void InitializePixelScaling()
        {
            // The singleton also owns window size and the legacy Antialias
            // preference. Keep both choices independent in interface.xml.
            var settings = _resolver == null ? null : _resolver.TryResolve<ISettingService>() as SettingService;
            var option = new ToolStripMenuItem("Pixel-aware scaling")
            {
                Name = "menuViewPixelScaling",
                CheckOnClick = true,
                Checked = settings != null && settings.RenderPixelScaling
            };
            renderVideo.PixelScaling = option.Checked;
            option.CheckedChanged += delegate
            {
                renderVideo.PixelScaling = option.Checked;
                if (settings != null) settings.RenderPixelScaling = option.Checked;
            };
            menuView.DropDownItems.Insert(menuView.DropDownItems.IndexOf(menuViewSmoothing), option);
            menuView.DropDownOpening += delegate
            {
                option.Text = option.Checked
                    ? "Pixel-aware scaling (" + renderVideo.ScalingStatus + ")"
                    : "Pixel-aware scaling";
                menuViewSmoothing.Visible = !option.Checked;
            };
        }

        private void InitializeEvoDisplayMenu()
        {
            var names = new[]
            {
                "TV - Normal", "TV - 60 Hz", "TV - 48K", "TV - 128K",
                "VGA - Normal", "VGA - 60 Hz", "VGA - 48K", "VGA - 128K",
            };
            for (var mode = 0; mode < names.Length; mode++)
            {
                var item = new ToolStripMenuItem(names[mode]);
                item.Tag = mode;
                item.Click += (sender, args) =>
                {
                    var model = DataContext as IMainViewModel;
                    if (model != null)
                        model.SetEvoDisplayMode((int)((ToolStripMenuItem)sender).Tag);
                };
                _menuEvoDisplayMode.DropDownItems.Add(item);
            }
            _menuEvoDisplayMode.DropDownOpening += (sender, args) =>
            {
                var model = DataContext as IMainViewModel;
                var selected = model == null ? -1 : model.GetEvoDisplayMode();
                foreach (ToolStripMenuItem item in _menuEvoDisplayMode.DropDownItems)
                    item.Checked = (int)item.Tag == selected;
            };
            menuView.DropDownOpening += (sender, args) =>
            {
                var model = DataContext as IMainViewModel;
                _menuEvoDisplayMode.Enabled =
                    model != null && model.GetEvoDisplayMode() >= 0;
            };
            menuView.DropDownItems.Insert(
                menuView.DropDownItems.IndexOf(menuViewVideoFilter) + 1,
                _menuEvoDisplayMode);
        }


        private void Bind()
        {
            _binding.Bind(this, "IsToolBarEnabled", "IsToolBarEnabled");
            _binding.Bind(this, "IsStatusBarEnabled", "IsStatusBarEnabled");
            _binding.Bind(this, "RenderSize", "RenderSize");
            BindCommandLight(menuViewSizeX1, "CommandViewScaleRatio", 1);
            BindCommandLight(menuViewSizeX2, "CommandViewScaleRatio", 2);
            BindCommandLight(menuViewSizeX3, "CommandViewScaleRatio", 3);
            BindCommandLight(menuViewSizeX4, "CommandViewScaleRatio", 4);
            _binding.Bind(this, "RenderScaleRatio", "RenderScaleRatio");

            BindCommand(menuFileOpen, "CommandFileOpen", this);
            BindCommand(menuFileSaveAs, "CommandFileSave", this);
            BindCommand(menuFileExit, "CommandFileExit");
            BindCommand(menuViewFullScreen, "CommandViewFullScreen");
            BindCommand(menuVmPause, "CommandVmPause");
            BindCommand(menuVmMaximumSpeed, "CommandVmMaxSpeed");
            BindCommand(menuVmWarmReset, "CommandVmWarmReset");
            BindCommand(menuVmColdReset, "CommandVmColdReset");
            BindCommand(menuVmNmi, "CommandVmNmi");
            BindCommand(menuVmSettings, "CommandVmSettings", this);
            BindCommand(menuHelpViewHelp, "CommandHelpViewHelp", this);
            BindCommand(menuHelpKeyboardHelp, "CommandHelpKeyboardHelp", this);
            BindCommand(menuHelpAbout, "CommandHelpAbout", this);

            BindCommand(tbrButtonOpen, "CommandFileOpen", this);
            BindCommand(tbrButtonSave, "CommandFileSave", this);
            BindCommand(tbrButtonPause, "CommandVmPause");
            BindCommand(tbrButtonMaxSpeed, "CommandVmMaxSpeed");
            BindCommand(tbrButtonWarmReset, "CommandVmWarmReset");
            BindCommand(tbrButtonColdReset, "CommandVmColdReset");
            BindCommand(tbrButtonFullScreen, "CommandViewFullScreen");
            BindCommand(tbrButtonQuickLoad, "CommandQuickLoad");
            BindCommand(_menuToolsQuickBoot, "CommandQuickLoad");
            BindCommand(tbrButtonSettings, "CommandVmSettings", this);
            BindCommand(_tapeLoadMenuItem, "CommandTapeLoad");
            BindCommand(_tapeEjectMenuItem, "CommandTapeEject");
            BindCommand(_tapePlayMenuItem, "CommandTapePlay");
            BindCommand(_tapeStopMenuItem, "CommandTapeStop");
            BindCommand(_tapeRewindMenuItem, "CommandTapeRewind");
            BindCommand(_tapeQuickLoadMenuItem, "CommandTapeQuickLoad");
            BindCommand(_tapeAutoPlayMenuItem, "CommandTapeAutoPlay");
            BindCommand(_tapePlayerMenuItem, "CommandTapeOpenPlayer");
            // Keep the CD-specific caption when sharing the Machine Settings command.
            BindCommandLight(
                _opticalSettingsMenuItem,
                "CommandVmSettings",
                "IDE PentEvo");

            BindCommand(menuViewCustomizeShowToolBar, "CommandViewToolBar");
            BindCommand(menuViewCustomizeShowStatusBar, "CommandViewStatusBar");
            _binding.Bind(this, "IsToolBarEnabled", "CommandViewToolBar.Checked");
            _binding.Bind(this, "IsStatusBarEnabled", "CommandViewStatusBar.Checked");

            BindCommandLight(menuViewFrameSyncTime, "CommandViewSyncSource", SyncSource.Time);
            BindCommandLight(menuViewFrameSyncSound, "CommandViewSyncSource", SyncSource.Sound);
            BindCommandLight(menuViewFrameSyncVideo, "CommandViewSyncSource", SyncSource.Video);
            _binding.Bind(this, "SelectedSyncSource", "SyncSource");

            BindCommandLight(menuViewScaleModeStretch, "CommandViewScaleMode", ScaleMode.Stretch);
            BindCommandLight(menuViewScaleModeKeepProportion, "CommandViewScaleMode", ScaleMode.KeepProportion);
            BindCommandLight(menuViewScaleModeFixedPixelSize, "CommandViewScaleMode", ScaleMode.FixedPixelSize);
            BindCommandLight(menuViewScaleModeSquarePixelSize, "CommandViewScaleMode", ScaleMode.SquarePixelSize);
            BindCommand(menuViewScaleModeNoBorder, "CommandViewNoBorder");
            _binding.Bind(this, "SelectedScaleMode", "RenderScaleMode");
            _binding.Bind(renderVideo, "NoBorder", "RenderNoBorder");
            _binding.Bind(menuViewScaleModeNoBorder, "Checked", "RenderNoBorder");

            BindCommandLight(menuViewVideoFilterNone, "CommandViewVideoFilter", VideoFilter.None);
            BindCommandLight(menuViewVideoFilterNoFlick, "CommandViewVideoFilter", VideoFilter.NoFlick);
            _binding.Bind(this, "SelectedVideoFilter", "RenderVideoFilter");

            BindCommand(menuViewSmoothing, "CommandViewSmooth");
            BindCommand(menuViewMimicTv, "CommandViewMimicTv");
            BindCommand(menuViewDisplayIcon, "CommandViewDisplayIcon");
            BindCommand(menuViewDebugInfo, "CommandViewDebugInfo");

            _binding.Bind(renderVideo, "AntiAlias", "CommandViewSmooth.Checked");
            _binding.Bind(renderVideo, "MimicTv", "CommandViewMimicTv.Checked");
            _binding.Bind(renderVideo, "DisplayIcon", "CommandViewDisplayIcon.Checked");
            _binding.Bind(renderVideo, "DebugInfo", "CommandViewDebugInfo.Checked");

            _binding.Bind(this, "Title", "Title");
            _binding.Bind(this, "IsFullScreen", "IsFullScreen");
            _binding.Bind(this, "IsRunning", "IsRunning");
            _binding.Bind(renderVideo, "IsRunning", "IsRunning");

            var imagePause = global::ZXMAK2.Host.WinForms.Properties.Resources.EmuPause_32x32;
            var imageResume = global::ZXMAK2.Host.WinForms.Properties.Resources.EmuResume_32x32;
            var imageWindowed = global::ZXMAK2.Host.WinForms.Properties.Resources.EmuWindowed_32x32;
            var imageFullScreen = global::ZXMAK2.Host.WinForms.Properties.Resources.EmuFullScreen_32x32;
            _binding.Bind(
                tbrButtonPause,
                "Image",
                "IsRunning",
                arg => (bool)arg ? imagePause : imageResume);
            _binding.Bind(
                tbrButtonFullScreen,
                "Image",
                "IsFullScreen",
                arg => (bool)arg ? imageWindowed : imageFullScreen);

            _binding.Bind(this, "CommandViewFullScreen", "CommandViewFullScreen");
            _binding.Bind(this, "CommandVmPause", "CommandVmPause");
            _binding.Bind(this, "CommandVmMaxSpeed", "CommandVmMaxSpeed");
            _binding.Bind(this, "CommandVmWarmReset", "CommandVmWarmReset");
            _binding.Bind(this, "CommandTapePause", "CommandTapePause");
            _binding.Bind(this, "CommandTapeOpenPlayer", "CommandTapeOpenPlayer");
            _binding.Bind(this, "CommandQuickLoad", "CommandQuickLoad");
            _binding.Bind(this, "CommandOpenUri", "CommandOpenUri");
            _binding.Bind(this, "CommandMachineSwitch", "CommandMachineSwitch");
        }


        #region Commands

        public ICommand CommandViewFullScreen { get; set; }
        public ICommand CommandViewNoBorder { get; set; }
        public ICommand CommandVmPause { get; set; }
        public ICommand CommandVmMaxSpeed { get; set; }
        public ICommand CommandVmWarmReset { get; set; }
        public ICommand CommandTapePause { get; set; }
        public ICommand CommandTapeOpenPlayer { get; set; }
        public ICommand CommandQuickLoad { get; set; }
        public ICommand CommandOpenUri { get; set; }
        public ICommand CommandMachineSwitch { get; set; }

        #endregion Commands


        #region IMainView

        public object DataContext
        {
            get { return _binding.DataContext; }
            set { _binding.DataContext = value; }
        }

        private string _title;
        
        public string Title
        {
            get { return _title; }
            set
            {
                _title = value;
                UpdateTitle();
            }
        }

        private bool _isRunning;

        public bool IsRunning
        {
            get { return _isRunning; }
            set
            {
                _isRunning = value;
                UpdateTitle();
            }
        }

        public IHostService Host
        {
            get { return _host; }
        }

        public ICommandManager CommandManager
        {
            get { return this; }
        }

        public event EventHandler ViewOpened;
        public event EventHandler ViewClosed;
        public event EventHandler RequestFrame;

        public void Run()
        {
            Application.Run(this);
        }

        #endregion IMainView


        #region IHostUi

        private List<ToolStripItemBindingAdapter> _deviceItemAdapters = new List<ToolStripItemBindingAdapter>();

        public void Clear()
        {
            _deviceItemAdapters
                .ForEach(arg => arg.Dispose());
            _deviceItemAdapters.Clear();
            menuTools.DropDownItems.Clear();
            Array.Clear(_openSdCommands, 0, _openSdCommands.Length);
            _mountFolderSdCommand = null;
            _refreshFolderSdCommand = null;
            _exportFolderSdCommand = null;
            _exportSdMenuItem = null;
            Array.Clear(_ejectSdCommands, 0, _ejectSdCommands.Length);
            _openHddCommand = null;
            _ejectHddCommand = null;
            Array.Clear(_openFddCommands, 0, _openFddCommands.Length);
            Array.Clear(_ejectFddCommands, 0, _ejectFddCommands.Length);
            _connectOpticalCommand = null;
            _ejectOpticalCommand = null;
            _mediaMountedStates.Clear();
            ClearMediaToolbarMenus();
            UpdateMediaToolbarStates();
            _quickBootAvailable = null;
        }

        public void Add(ICommand command)
        {
            if (RegisterMediaCommand(command))
            {
                RebuildMediaToolbarMenus();
                return;
            }
            var subMenu = menuTools.DropDownItems.Add(command.Text) as ToolStripMenuItem;
            if (subMenu == null)
            {
                return;
            }
            var adapter = new ToolStripItemBindingAdapter(subMenu);
            adapter.CommandParameter = this;
            adapter.Command = command;
            _deviceItemAdapters.Add(adapter);
            SortMenuTools();
        }

        private bool RegisterMediaCommand(ICommand command)
        {
            var mediaCommand = command as IMediaCommand;
            if (mediaCommand == null)
            {
                return false;
            }
            switch (mediaCommand.MediaKind)
            {
                case MediaCommandKind.SecureDigital:
                    if (mediaCommand.DriveIndex < 0 ||
                        mediaCommand.DriveIndex >= _openSdCommands.Length)
                    {
                        return false;
                    }
                    if (mediaCommand.MediaAction == MediaCommandAction.Load)
                    {
                        _openSdCommands[mediaCommand.DriveIndex] = mediaCommand;
                    }
                    else if (mediaCommand.MediaAction == MediaCommandAction.MountFolder &&
                        mediaCommand.DriveIndex == 0)
                    {
                        _mountFolderSdCommand = mediaCommand;
                    }
                    else if (mediaCommand.MediaAction == MediaCommandAction.Refresh &&
                        mediaCommand.DriveIndex == 0)
                    {
                        _refreshFolderSdCommand = mediaCommand;
                    }
                    else if (mediaCommand.MediaAction == MediaCommandAction.Export &&
                        mediaCommand.DriveIndex == 0)
                    {
                        _exportFolderSdCommand = mediaCommand;
                    }
                    else if (mediaCommand.MediaAction == MediaCommandAction.Eject)
                    {
                        _ejectSdCommands[mediaCommand.DriveIndex] = mediaCommand;
                    }
                    return true;
                case MediaCommandKind.HardDisk:
                    if (mediaCommand.MediaAction == MediaCommandAction.Load)
                    {
                        _openHddCommand = mediaCommand;
                    }
                    else
                    {
                        _ejectHddCommand = mediaCommand;
                    }
                    return true;
                case MediaCommandKind.Floppy:
                    if (mediaCommand.DriveIndex < 0 ||
                        mediaCommand.DriveIndex >= _openFddCommands.Length)
                    {
                        return false;
                    }
                    if (mediaCommand.MediaAction == MediaCommandAction.Load)
                    {
                        _openFddCommands[mediaCommand.DriveIndex] = mediaCommand;
                    }
                    else
                    {
                        _ejectFddCommands[mediaCommand.DriveIndex] = mediaCommand;
                    }
                    return true;
                case MediaCommandKind.OpticalDisc:
                    if (mediaCommand.MediaAction == MediaCommandAction.Load)
                    {
                        _connectOpticalCommand = mediaCommand;
                    }
                    else
                    {
                        _ejectOpticalCommand = mediaCommand;
                    }
                    return true;
            }
            return false;
        }

        private void InitializeMediaToolbar()
        {
            // Keep every toolbar drop-down equally wide: its artwork must not compete
            // with the arrow that opens the corresponding menu.
            tbrDropDownMachines.AutoSize = false;
            tbrDropDownMachines.ImageScaling = ToolStripItemImageScaling.None;
            tbrDropDownMachines.Size = new Size(
                MediaToolbarDropDownWidth,
                MediaToolbarDropDownHeight);
            var index = tbrStrip.Items.IndexOf(tbrButtonSdImage);
            tbrStrip.Items.Remove(tbrButtonSdImage);
            tbrButtonSdImage.Dispose();
            _tapeButton = AddMediaSplitButton(
                MediaStatusKind.Tape,
                "Tape",
                index++);
            _tapeButton.ButtonClick += TapeButton_OnClick;
            InitializeTapeMenu();
            AddMediaToolbarButton(MediaStatusKind.Floppy, "Floppy disk images", index++);
            AddMediaToolbarButton(MediaStatusKind.HardDisk, "HDD image", index++);
            AddMediaToolbarButton(MediaStatusKind.SecureDigital, "SD card", index++);
            _opticalButton = AddMediaSplitButton(
                MediaStatusKind.OpticalDisc,
                "CD-ROM / DVD-ROM",
                index);
            _opticalButton.ButtonClick += OpticalButton_OnClick;
        }

        private ToolStripSplitButton AddMediaSplitButton(
            MediaStatusKind mediaKind,
            string toolTip,
            int index)
        {
            var button = new ToolStripSplitButton();
            button.DisplayStyle = ToolStripItemDisplayStyle.Image;
            button.ImageTransparentColor = Color.Transparent;
            button.ImageScaling = ToolStripItemImageScaling.None;
            button.AutoSize = false;
            button.Size = new Size(
                MediaToolbarDropDownWidth,
                MediaToolbarDropDownHeight);
            button.Text = toolTip;
            button.ToolTipText = toolTip;
            button.Enabled = false;
            TrackHostMenu(button);
            tbrStrip.Items.Insert(index, button);
            SetSplitButtonImage(button, mediaKind, MediaState.Unavailable);
            return button;
        }

        private void InitializeTapeMenu()
        {
            // System renderer draws its small check bitmap at the top-left
            // of a larger DPI-scaled image rectangle. Keep standard glyphs
            // and system colors, but fit/center them in this dropdown only.
            // An auto-generated dropdown inherits its owner's renderer even
            // after setting Renderer. An explicitly owned menu keeps this one.
            _tapeButton.DropDown = new ToolStripDropDownMenu
            {
                Renderer = new TapeMenuRenderer(),
            };
            if (components == null)
                components = new Container();
            components.Add(_tapeButton.DropDown);
            _tapeButton.DropDownItems.AddRange(new ToolStripItem[]
            {
                _tapeLoadMenuItem,
                _tapeEjectMenuItem,
                new ToolStripSeparator(),
                _tapePlayMenuItem,
                _tapeStopMenuItem,
                _tapeRewindMenuItem,
                new ToolStripSeparator(),
                _tapeQuickLoadMenuItem,
                _tapeAutoPlayMenuItem,
                new ToolStripSeparator(),
                _tapePlayerMenuItem,
            });
        }

        private sealed class TapeMenuRenderer : ToolStripSystemRenderer
        {
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                if (e.Image == null)
                {
                    base.OnRenderItemCheck(e);
                    return;
                }
                var bounds = e.ImageRectangle;
                bounds.Y = (e.Item.Height - bounds.Height) / 2;
                ControlPaint.DrawMenuGlyph(e.Graphics, bounds, MenuGlyph.Checkmark,
                    e.Item.Enabled ? SystemColors.MenuText : SystemColors.GrayText,
                    Color.Transparent);
            }
        }

        private void TapeButton_OnClick(object sender, EventArgs e)
        {
            OnCommand(CommandTapeOpenPlayer);
        }

        private void OpticalButton_OnClick(object sender, EventArgs e)
        {
            if (_connectOpticalCommand != null &&
                _connectOpticalCommand.CanExecute(this))
            {
                ExecuteMediaCommand(_connectOpticalCommand, this, true);
            }
        }

        private void AddMediaToolbarButton(MediaStatusKind mediaKind, string toolTip, int index)
        {
            var button = new ToolStripDropDownButton();
            button.DisplayStyle = ToolStripItemDisplayStyle.Image;
            button.ImageTransparentColor = Color.Transparent;
            button.ImageScaling = ToolStripItemImageScaling.None;
            button.AutoSize = false;
            button.Size = new Size(
                MediaToolbarDropDownWidth,
                MediaToolbarDropDownHeight);
            button.Text = toolTip;
            button.ToolTipText = toolTip;
            button.Enabled = false;
            TrackHostMenu(button);
            _mediaButtons.Add(mediaKind, button);
            tbrStrip.Items.Insert(index, button);
            SetMediaToolbarImage(mediaKind, MediaState.Unavailable);
        }

        private void TrackHostMenu(ToolStripDropDownItem item)
        {
            _keyboardMessages.TrackMenu(item);
        }

        private void ClearMediaToolbarMenus()
        {
            _refreshSdMenuItem = null;
            _mediaItemAdapters.ForEach(adapter => adapter.Dispose());
            _mediaItemAdapters.Clear();
            foreach (var item in _ejectFddMenuItems)
            {
                if (item != null && item.Image != null)
                {
                    item.Image.Dispose();
                    item.Image = null;
                }
            }
            foreach (var item in _ejectSdMenuItems)
            {
                if (item != null && item.Image != null)
                {
                    item.Image.Dispose();
                    item.Image = null;
                }
            }
            foreach (var button in _mediaButtons.Values)
            {
                button.DropDownItems.Clear();
                button.Enabled = false;
            }
            Array.Clear(_loadFddMenuItems, 0, _loadFddMenuItems.Length);
            Array.Clear(_ejectFddMenuItems, 0, _ejectFddMenuItems.Length);
            Array.Clear(_fddMountedStates, 0, _fddMountedStates.Length);
            Array.Clear(_ejectSdMenuItems, 0, _ejectSdMenuItems.Length);
            Array.Clear(_sdMountedStates, 0, _sdMountedStates.Length);
            if (_opticalEjectMenuItem != null && _opticalEjectMenuItem.Image != null)
            {
                _opticalEjectMenuItem.Image.Dispose();
                _opticalEjectMenuItem.Image = null;
            }
            if (_opticalButton != null)
            {
                _opticalButton.DropDownItems.Clear();
                _opticalButton.Enabled = false;
            }
            _opticalEjectMenuItem = null;
            _opticalState = null;
        }

        private void RebuildMediaToolbarMenus()
        {
            ClearMediaToolbarMenus();
            AddMediaMenuItem(
                MediaStatusKind.SecureDigital,
                "Load SD image...",
                _openSdCommands[0],
                true);
            AddMediaMenuItem(
                MediaStatusKind.SecureDigital,
                "Mount folder as SD...",
                _mountFolderSdCommand,
                true);
            _refreshSdMenuItem = AddMediaMenuItem(
                MediaStatusKind.SecureDigital,
                "Refresh mounted folder",
                _refreshFolderSdCommand,
                true);
            _exportSdMenuItem = AddMediaMenuItem(
                MediaStatusKind.SecureDigital,
                "Save SD session as image...",
                _exportFolderSdCommand,
                false);
            _ejectSdMenuItems[0] = AddMediaMenuItem(
                MediaStatusKind.SecureDigital,
                "Eject SD",
                _ejectSdCommands[0],
                true);
            _mediaButtons[MediaStatusKind.SecureDigital]
                .DropDownItems.Add(new ToolStripSeparator());
            AddMediaMenuItem(
                MediaStatusKind.SecureDigital,
                "Load NeoGS",
                _openSdCommands[1],
                true);
            _ejectSdMenuItems[1] = AddMediaMenuItem(
                MediaStatusKind.SecureDigital,
                "Eject NeoGS",
                _ejectSdCommands[1],
                true);
            AddMediaMenuItem(MediaStatusKind.HardDisk, "Load HDD", _openHddCommand, true);
            AddMediaMenuItem(MediaStatusKind.HardDisk, "Eject HDD", _ejectHddCommand, true);
            for (var drive = 0; drive < 4; drive++)
            {
                _loadFddMenuItems[drive] = AddMediaMenuItem(
                    MediaStatusKind.Floppy,
                    string.Format("Load {0}:", (char)('A' + drive)),
                    _openFddCommands[drive],
                    false);
                _ejectFddMenuItems[drive] = AddMediaMenuItem(
                    MediaStatusKind.Floppy,
                    string.Format("Eject {0}:", (char)('A' + drive)),
                    _ejectFddCommands[drive],
                    false);
            }
            foreach (var pair in _mediaButtons)
            {
                pair.Value.Enabled = pair.Value.DropDownItems.Count > 0;
            }
            AddMediaMenuItem(
                _opticalButton.DropDownItems,
                "Connect CD-ROM / DVD-ROM...",
                _connectOpticalCommand,
                true);
            _opticalEjectMenuItem = AddMediaMenuItem(
                _opticalButton.DropDownItems,
                "Eject / Disconnect CD-ROM",
                _ejectOpticalCommand,
                true);
            _opticalButton.DropDownItems.Add(new ToolStripSeparator());
            _opticalButton.DropDownItems.Add(_opticalSettingsMenuItem);
            UpdateMediaToolbarStates();
        }

        private ToolStripMenuItem AddMediaMenuItem(
            MediaStatusKind mediaKind,
            string text,
            ISuccessCommand sourceCommand,
            bool requiresPowerCycle)
        {
            return AddMediaMenuItem(
                _mediaButtons[mediaKind].DropDownItems,
                text,
                sourceCommand,
                requiresPowerCycle);
        }

        private ToolStripMenuItem AddMediaMenuItem(
            ToolStripItemCollection target,
            string text,
            ISuccessCommand sourceCommand,
            bool requiresPowerCycle)
        {
            var item = new ToolStripMenuItem(text);
            if (sourceCommand == null)
            {
                item.Enabled = false;
                target.Add(item);
                return item;
            }
            var command = new CommandDelegate(
                arg => ExecuteMediaCommand(sourceCommand, arg, requiresPowerCycle),
                arg => sourceCommand.CanExecute(arg),
                text);
            var adapter = new ToolStripItemBindingAdapter(item);
            adapter.CommandParameter = this;
            adapter.Command = command;
            _mediaItemAdapters.Add(adapter);
            target.Add(item);
            return item;
        }

        private void ExecuteMediaCommand(
            ISuccessCommand command,
            object commandParameter,
            bool requiresPowerCycle)
        {
            var previousCursor = Cursor.Current;
            UseWaitCursor = true;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                var viewModel = DataContext as IMainViewModel;
                if (viewModel == null)
                {
                    command.Execute(commandParameter);
                    return;
                }
                if (requiresPowerCycle)
                {
                    viewModel.ExecuteMediaChange(command, commandParameter);
                }
                else
                {
                    viewModel.ExecuteFloppyMediaChange(command, commandParameter);
                }
            }
            finally
            {
                UseWaitCursor = false;
                Cursor.Current = previousCursor;
            }
        }

        #endregion IHostUi


        #region IMainView Events

        private void OnViewOpened()
        {
            var handler = ViewOpened;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void OnViewClosed()
        {
            var handler = ViewClosed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void OnRequestFrame()
        {
            var handler = RequestFrame;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        #endregion IMainView Events


        #region Form Event Handlers

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                NativeMethods.TimeBeginPeriod(1);
                renderVideo.InitWnd();
                _host = CreateHost();
                OnViewOpened();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private IHostService CreateHost()
        {
            var viewResolver = Locator.TryResolve<IResolver>("View");
            if (viewResolver == null)
            {
                return new HostService(renderVideo, null, null, null, null);
            }
            var arg = new Argument("form", this);
            var sound = viewResolver.TryResolve<IHostSound>(arg);
            var keyboard = viewResolver.TryResolve<IHostKeyboard>(arg);
            var mouse = viewResolver.TryResolve<IHostMouse>(arg);
            var joystick = viewResolver.TryResolve<IHostJoystick>(arg);
            return new HostService(renderVideo, sound, keyboard, mouse, joystick);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _isFormShown = true;
            PortableLaunch.WindowReady();
            Application.Idle += OpenQueuedFile;
            var available = Screen.FromControl(this).WorkingArea;
            Location = new Point(Math.Max(available.Left, Math.Min(Left, available.Right - Width)),
                Math.Max(available.Top, Math.Min(Top, available.Bottom - Height)));
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!PortableLaunch.TryBeginClose())
            {
                e.Cancel = true;
                MessageBox.Show(this, "A file from Open With is waiting. Finish opening it before closing this window.",
                    "ZXMAK2", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                var model = DataContext as IMainViewModel;
                if (!e.Cancel && model != null && !model.PrepareClose())
                    e.Cancel = true;
                base.OnClosing(e);
                if (!e.Cancel)
                    _isFormShown = false;
            }
            finally
            {
                if (e.Cancel || _isFormShown) PortableLaunch.CancelClose();
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Application.Idle -= OpenQueuedFile;
            _audioDiagnostics.Stop();
            _audioDiagnostics.WaitForSave(1000);
            CloseRecording();
            base.OnFormClosed(e);
            try
            {
                _quickBootStateTimer.Stop();
                _quickBootStateTimer.Tick -= QuickBootStateTimer_OnTick;
                _quickBootStateTimer.Dispose();
                menuTools.DropDownOpening -= MenuTools_OnDropDownOpening;
                _mediaItemAdapters.ForEach(adapter => adapter.Dispose());
                _mediaItemAdapters.Clear();
                foreach (var button in _mediaButtons.Values)
                {
                    if (button.Image != null)
                    {
                        button.Image.Dispose();
                        button.Image = null;
                    }
                }
                if (_tapeButton != null && _tapeButton.Image != null)
                {
                    _tapeButton.Image.Dispose();
                    _tapeButton.Image = null;
                }
                if (_opticalButton != null && _opticalButton.Image != null)
                {
                    _opticalButton.Image.Dispose();
                    _opticalButton.Image = null;
                }
                if (_tapeEjectMenuItem.Image != null)
                {
                    _tapeEjectMenuItem.Image.Dispose();
                    _tapeEjectMenuItem.Image = null;
                }
                if (_opticalEjectMenuItem != null &&
                    _opticalEjectMenuItem.Image != null)
                {
                    _opticalEjectMenuItem.Image.Dispose();
                    _opticalEjectMenuItem.Image = null;
                }
                OnViewClosed();
                if (_host != null)
                {
                    _host.Dispose();
                    _host = null;
                }
                renderVideo.FreeWnd();
                NativeMethods.TimeEndPeriod(1);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                _resolver.Resolve<IUserMessage>().ErrorDetails(ex);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Relayout(true);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F9) && (msg.LParam.ToInt64() & 0x40000000L) != 0)
                return true; // do not stop the recording on key auto-repeat
            // Also cover direct WinForms preprocessing, before MenuStrip sees
            // F10. Guest input is supplied independently by physical polling.
            if ((keyData & Keys.KeyCode) == Keys.F10)
                return true;
            if ((keyData & (Keys.Control | Keys.Alt)) == (Keys.Control | Keys.Alt) && _host != null)
                _host.Uncapture();
            if (TryExecuteHostShortcut(keyData))
                return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Alt && e.Control && _host != null)
                _host.Uncapture();
            if (TryExecuteHostShortcut(e.KeyData))
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
            if (_host != null && _host.IsCaptured)
            {
                e.SuppressKeyPress = true;
            }
        }

        private bool TryOpenBiosSetup()
        {
            var model = DataContext as IMainViewModel;
            if (model == null || !model.HasBiosSetup) return false;
            model.OpenBiosSetup();
            RefreshMediaToolbarStates();
            return true;
        }

        private bool TryExecuteHostShortcut(Keys keyData)
        {
            if (keyData == (Keys.Shift | Keys.F12) && TryOpenBiosSetup()) return true;
            return _keyboardRouter.ExecuteShortcut(keyData,
                (NativeMethods.GetKeyState(0xA5) & 0x8000) != 0);
        }

        private void InitializeKeyboardShortcuts()
        {
            // Menu ShortcutKeys are the source of truth, including future additions.
            RegisterMenuShortcuts(mnuStrip.Items);
            _keyboardRouter.RegisterShortcut(Keys.Control | Keys.F, () =>
                ClickShortcut(menuViewVideoFilterNoFlick.Checked ? menuViewVideoFilterNone : menuViewVideoFilterNoFlick));
            menuViewVideoFilterNoFlick.ShortcutKeyDisplayString = "Ctrl+F";
            _keyboardRouter.RegisterShortcut(Keys.Alt | Keys.P, () => ClickShortcut(menuVmSettings));
            _keyboardRouter.RegisterShortcut(Keys.Alt | Keys.Enter, () => ClickShortcut(menuViewFullScreen));
            _keyboardRouter.RegisterShortcut(Keys.Control | Keys.S, () => ClickShortcut(menuVmMaximumSpeed));
            _keyboardRouter.RegisterShortcut(Keys.Pause, () => OnCommand(CommandVmPause));
            _keyboardRouter.RegisterShortcut(Keys.PrintScreen, () => ClickShortcut(menuVmNmi));
            menuVmNmi.ShortcutKeyDisplayString = "PrintScreen";
            _keyboardRouter.RegisterShortcut(Keys.F12, () =>
            {
                OnCommand(CommandVmWarmReset);
                RefreshMediaToolbarStates();
            });
            _keyboardRouter.RegisterShortcut(Keys.Control | Keys.F12, RequestCmosReset);
            _keyboardRouter.RegisterShortcut(Keys.Control | Keys.Alt | Keys.F12, RequestFactoryReset);
            _keyboardRouter.RegisterShortcut(Keys.Control | Keys.Alt | Keys.F1, () => OnCommand(CommandQuickLoad));
            _keyboardRouter.RegisterShortcut(Keys.Control | Keys.Alt | Keys.F8, () => OnCommand(CommandTapePause));
        }

        private static void ClickShortcut(ToolStripMenuItem item)
        {
            if (item.Enabled) item.PerformClick();
        }

        private void RegisterMenuShortcuts(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                var menu = item as ToolStripMenuItem;
                if (menu == null) continue;
                if (menu.ShortcutKeys != Keys.None)
                    _keyboardRouter.RegisterShortcut(menu.ShortcutKeys, () => ClickShortcut(menu));
                RegisterMenuShortcuts(menu.DropDownItems);
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!Created)
            {
                return;
            }
            OnCommand(CommandVmWarmReset, false);
        }


        #endregion Form Event Handlers

        private void OpenQueuedFile(object sender, EventArgs args)
        {
            if (!_isFormShown || _openingExternalFile || !Enabled || CommandOpenUri == null ||
                (_keyboardMessages != null && _keyboardMessages.HasActiveMenu) ||
                (Form.ActiveForm != null && Form.ActiveForm != this)) return;
            string path;
            if (!PortableLaunch.TryDequeue(out path)) return;
            _openingExternalFile = true;
            try
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                var uri = new Uri(path);
                if (CanExecute(CommandOpenUri, uri)) OnCommand(CommandOpenUri, uri);
                else _resolver.Resolve<IUserMessage>().Warning("This file is not supported by the active machine:\n" + path);
            }
            finally { _openingExternalFile = false; }
        }


        #region Drag-n-Drop

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            try
            {
                if (!CanFocus)
                {
                    e.Effect = DragDropEffects.None;
                    return;
                }
                var ddw = new DragDataWrapper(e.Data);
                var allowOpen = false;
                if (ddw.IsFileDrop)
                {
                    var uri = new Uri(Path.GetFullPath(ddw.GetFilePath()));
                    allowOpen = CanExecute(CommandOpenUri, uri);
                }
                else if (ddw.IsLinkDrop)
                {
                    var uri = new Uri(ddw.GetLinkUri());
                    allowOpen = CanExecute(CommandOpenUri, uri);
                }
                e.Effect = allowOpen ? DragDropEffects.Link : DragDropEffects.None;
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            try
            {
                if (!CanFocus)
                {
                    return;
                }
                var ddw = new DragDataWrapper(e.Data);
                if (ddw.IsFileDrop)
                {
                    var uri = new Uri(Path.GetFullPath(ddw.GetFilePath()));
                    this.Activate();
                    this.BeginInvoke(new Action(() => OnCommand(CommandOpenUri, uri)));

                    //string fileName = ddw.GetFilePath();
                    //if (fileName != string.Empty)
                    //{
                    //    this.Activate();
                    //    this.BeginInvoke(new OpenFileHandler(OpenFile), fileName, true);
                    //}
                }
                else if (ddw.IsLinkDrop)
                {
                    var uri = new Uri(ddw.GetLinkUri());
                    this.Activate();
                    this.BeginInvoke(new Action(() => OnCommand(CommandOpenUri, uri)));

                    //string linkUrl = ddw.GetLinkUri();
                    //if (linkUrl != string.Empty)
                    //{
                    //    Uri fileUri = new Uri(linkUrl);
                    //    this.Activate();
                    //    this.BeginInvoke(new OpenUriHandler(OpenUri), fileUri);
                    //}
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        #endregion Drag-n-Drop


        #region Layout

        private bool _isToolBarEnabled;

        public bool IsToolBarEnabled
        {
            get { return _isToolBarEnabled; }
            set
            {
                _isToolBarEnabled = value;
                Relayout(false);
            }
        }

        private bool _isStatusBarEnabled;

        public bool IsStatusBarEnabled
        {
            get { return _isStatusBarEnabled; }
            set
            {
                _isStatusBarEnabled = value;
                Relayout(false);
            }
        }

        private bool _renderSizeInitialized;

        private Size _renderSize;

        public Size RenderSize
        {
            get { return _renderSize; }
            set
            {
                if (_renderSize == value && _renderSizeInitialized)
                {
                    return;
                }
                _renderSizeInitialized = true;
                if (value.Width < 0)
                    value = new Size(0, value.Height);
                if (value.Height < 0)
                    value = new Size(value.Width, 0);
                _renderSize = value;
                Relayout(false);
            }
        }

        private int? _renderScaleRatio;

        public int? RenderScaleRatio
        {
            get { return _renderScaleRatio; }
            set
            {
                menuViewSizeX1.Checked = value.HasValue && value.Value == 1;
                menuViewSizeX2.Checked = value.HasValue && value.Value == 2;
                menuViewSizeX3.Checked = value.HasValue && value.Value == 3;
                menuViewSizeX4.Checked = value.HasValue && value.Value == 4;
                _renderScaleRatio = value;
            }
        }

        private void Relayout(bool srcUserResizing)
        {
            if (!_renderSizeInitialized || _isFullScreenChanging)
            {
                return;
            }
            if (IsFullScreen)
            {
                var menuEnabled = _isToolBarPopupActive;
                var toolEnabled = IsToolBarEnabled && _isToolBarPopupActive;
                var statEnabled = IsStatusBarEnabled;

                sbrStrip.SizingGrip = false;
                mnuStrip.Visible = menuEnabled;
                tbrStrip.Visible = toolEnabled;
                sbrStrip.Visible = statEnabled;

                var sbarHeight = statEnabled ? sbrStrip.Height : 0;
                var size = new Size(ClientSize.Width, ClientSize.Height - sbarHeight);
                var pos = new Point(0, 0);
                if (renderVideo.Location != pos)
                {
                    renderVideo.Location = pos;
                }
                if (renderVideo.Size != size)
                {
                    renderVideo.Size = size;
                }
            }
            else
            {
                var menuEnabled = true;
                var toolEnabled = IsToolBarEnabled;
                var statEnabled = IsStatusBarEnabled;

                sbrStrip.SizingGrip = true;
                mnuStrip.Visible = menuEnabled;
                tbrStrip.Visible = toolEnabled;
                sbrStrip.Visible = statEnabled;

                var menuHeight = menuEnabled ? mnuStrip.Height : 0;
                var tbarHeight = toolEnabled ? tbrStrip.Height : 0;
                var sbarHeight = statEnabled ? sbrStrip.Height : 0;
                var shift = menuHeight + tbarHeight + sbarHeight;
                var notifyNeeded = false;
                if (srcUserResizing)
                {
                    var size = new Size(ClientSize.Width, ClientSize.Height - shift);
                    if (_renderSize != size && _isFormShown)
                    {
                        _renderSize = size;
                        notifyNeeded = true;
                    }
                }
                else
                {
                    var size = new Size(RenderSize.Width, RenderSize.Height + shift);
                    var available = Screen.FromControl(this).WorkingArea;
                    var frame = SizeFromClientSize(Size.Empty);
                    size = new Size(Math.Min(size.Width, Math.Max(256, available.Width - frame.Width)),
                        Math.Min(size.Height, Math.Max(192, available.Height - frame.Height)));
                    if (ClientSize != size)
                    {
                        ClientSize = size;
                    }
                }
                var pos = new Point(0, menuHeight+tbarHeight);
                if (renderVideo.Location != pos)
                {
                    renderVideo.Location = pos;
                }
                var visibleRenderSize = new Size(ClientSize.Width, Math.Max(0, ClientSize.Height - shift));
                if (renderVideo.Size != visibleRenderSize)
                {
                    renderVideo.Size = visibleRenderSize;
                }
                if (notifyNeeded)
                {
                    OnPropertyChanged("RenderSize");
                }
            }
        }

        private void ScanPopup()
        {
            if (!IsFullScreen)
            {
                _isToolBarPopupActive = false;
                return;
            }
            var pos = PointToClient(Cursor.Position);
            var menuHeight = mnuStrip.Height;
            var tbarHeight = IsToolBarEnabled ? tbrStrip.Height : 0;
            var sbarHeight = IsStatusBarEnabled ? sbrStrip.Height : 0;
            var toolHeight = menuHeight + tbarHeight;
            var isTopArea = pos.X >= 0 && pos.X < ClientSize.Width &&
                pos.Y >= 0 && pos.Y < toolHeight + 2;
            if (_isToolBarPopupActive == isTopArea)
            {
                return;
            }
            _isToolBarPopupActive = isTopArea;
            Relayout(true);
        }

        private bool _isFullScreen;

        public bool IsFullScreen
        {
            get { return _isFullScreen; }
            set
            {
                if (value == _isFullScreen)
                {
                    return;
                }
                _isFullScreen = value;
                if (_isFullScreen)
                {
                    _style = FormBorderStyle;
                    _location = Location;
                    //_size = ClientSize;

                    _isFullScreenChanging = true;
                    FormBorderStyle = FormBorderStyle.None;
                    var screen = Screen.FromControl(this);
                    Location = screen.Bounds.Location;
                    _isFullScreenChanging = false;
                    Size = screen.Bounds.Size;

                    //_host.StartInputCapture();

                    Focus();
                }
                else
                {
                    _isFullScreenChanging = true;
                    Location = _location;
                    FormBorderStyle = _style;
                    _isFullScreenChanging = false;
                    Relayout(false);
                    //ClientSize = _size;

                    _host.Uncapture();
                }
            }
        }

        private void renderVideo_MouseMove(object sender, MouseEventArgs e)
        {
            ScanPopup();
        }

        private void renderVideo_DoubleClick(object sender, EventArgs e)
        {
            var model = DataContext as IMainViewModel;
            if (!renderVideo.Focused || model == null || !model.CanCaptureMouse || _host == null)
            {
                return;
            }
            _host.Capture();
        }

        private void renderVideo_Resize(object sender, EventArgs e)
        {
            if (WindowState != FormWindowState.Maximized)
            {
                return;
            }
            WindowState = FormWindowState.Normal;
            OnCommand(CommandViewFullScreen, true);
        }

        private void UpdateTitle()
        {
            var tail = IsRunning ? "ZXMAK2" : "ZXMAK2 [paused]";
            Text = string.IsNullOrEmpty(_title) ?
                tail :
                string.Format("[{0}] - {1}", Title, tail);
        }

        #endregion Layout


        #region View Settings

        private SyncSource _selectedSyncSource;
        
        public SyncSource SelectedSyncSource
        {
            get { return _selectedSyncSource; }
            set
            {
                menuViewFrameSyncTime.Checked = value == SyncSource.Time;
                menuViewFrameSyncSound.Checked = value == SyncSource.Sound;
                menuViewFrameSyncVideo.Checked = value == SyncSource.Video;
                _selectedSyncSource = value;
            }
        }

        private ScaleMode _selectedScaleMode;
        
        public ScaleMode SelectedScaleMode
        {
            get { return _selectedScaleMode; }
            set
            {
                menuViewScaleModeStretch.Checked = value == ScaleMode.Stretch;
                menuViewScaleModeKeepProportion.Checked = value == ScaleMode.KeepProportion;
                menuViewScaleModeFixedPixelSize.Checked = value == ScaleMode.FixedPixelSize;
                menuViewScaleModeSquarePixelSize.Checked = value == ScaleMode.SquarePixelSize;
                renderVideo.ScaleMode = value;
                _selectedScaleMode = value;
            }
        }

        private VideoFilter _selectedVideoFilter;

        public VideoFilter SelectedVideoFilter
        {
            get { return _selectedVideoFilter; }
            set
            {
                menuViewVideoFilterNoFlick.Checked = value == VideoFilter.NoFlick;
                menuViewVideoFilterNone.Checked = value == VideoFilter.None;
                renderVideo.VideoFilter = value;
                _selectedVideoFilter = value;
            }
        }

        #endregion View Settings


        #region Menu Handlers

        private void LoadMachineMenu()
        {
            try
            {
                var machines = new MachinesConfig();
                machines.Load();
                var names = new List<string>(machines.GetNames());
                names.Sort(StringComparer.CurrentCultureIgnoreCase);
                foreach (var name in names)
                {
                    var item = new ToolStripMenuItem(name);
                    item.Tag = name;
                    item.Click += MachineMenuItem_OnClick;
                    tbrDropDownMachines.DropDownItems.Add(item);
                }
                tbrDropDownMachines.Enabled = tbrDropDownMachines.DropDownItems.Count > 0;
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                tbrDropDownMachines.Enabled = false;
            }
        }

        private void MachineMenuItem_OnClick(object sender, EventArgs e)
        {
            var item = sender as ToolStripMenuItem;
            var machineName = item == null ? null : item.Tag as string;
            if (string.IsNullOrEmpty(machineName) || !CanExecute(CommandMachineSwitch, machineName))
            {
                return;
            }
            if (ConfirmMachineSwitch(machineName))
            {
                OnCommand(CommandMachineSwitch, machineName);
            }
        }

        private bool ConfirmMachineSwitch(string machineName)
        {
            var dialog = new Form();
            try
            {
                dialog.Text = "Switch Machine";
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.ClientSize = new Size(340, 104);
                dialog.MaximizeBox = false;
                dialog.MinimizeBox = false;
                dialog.ShowInTaskbar = false;

                var prompt = new Label();
                prompt.AutoSize = true;
                prompt.Location = new Point(16, 18);
                prompt.Text = string.Format("Switch to \"{0}\"?", machineName);

                var buttonSwitch = new Button();
                buttonSwitch.DialogResult = DialogResult.OK;
                buttonSwitch.Location = new Point(168, 62);
                buttonSwitch.Size = new Size(75, 26);
                buttonSwitch.Text = "Switch";
                buttonSwitch.UseVisualStyleBackColor = true;

                var buttonCancel = new Button();
                buttonCancel.DialogResult = DialogResult.Cancel;
                buttonCancel.Location = new Point(249, 62);
                buttonCancel.Size = new Size(75, 26);
                buttonCancel.Text = "Cancel";
                buttonCancel.UseVisualStyleBackColor = true;

                dialog.Controls.Add(prompt);
                dialog.Controls.Add(buttonSwitch);
                dialog.Controls.Add(buttonCancel);
                dialog.AcceptButton = buttonSwitch;
                dialog.CancelButton = buttonCancel;
                return dialog.ShowDialog(this) == DialogResult.OK;
            }
            finally
            {
                dialog.Dispose();
            }
        }

        private void SortMenuTools()
        {
            var list = new List<ToolStripItem>();
            foreach (ToolStripItem item in menuTools.DropDownItems)
            {
                list.Add(item);
            }
            list.Sort(SortMenuToolsComparison);
            menuTools.DropDownItems.Clear();
            foreach (var item in list)
            {
                menuTools.DropDownItems.Add(item);
            }
        }

        private static int SortMenuToolsComparison(ToolStripItem x, ToolStripItem y)
        {
            if (x.Text == y.Text) return 0;
            if (string.Compare(x.Text, "Debugger", true) == 0) return -1;
            if (string.Compare(y.Text, "Debugger", true) == 0) return 1;
            return StringComparer.CurrentCultureIgnoreCase.Compare(x.Text, y.Text);
        }

        private void UpdateMediaToolbarStates()
        {
            var viewModel = DataContext as IMainViewModel;
            foreach (var mediaKind in _mediaButtons.Keys)
            {
                var state = GetAggregateMediaState(viewModel, mediaKind);
                MediaState? lastState;
                if (!_mediaMountedStates.TryGetValue(mediaKind, out lastState) ||
                    !lastState.HasValue || lastState.Value != state)
                {
                    _mediaMountedStates[mediaKind] = state;
                    SetMediaToolbarImage(mediaKind, state);
                }
                _mediaButtons[mediaKind].Enabled =
                    state != MediaState.Unavailable &&
                    _mediaButtons[mediaKind].DropDownItems.Count > 0;
            }
            UpdateFloppyMenuIndicators(viewModel);
            UpdateSecureDigitalMenuIndicators(viewModel);
            UpdateTapeToolbarState(viewModel);
            UpdateOpticalToolbarState(viewModel);
        }

        private static MediaState GetAggregateMediaState(
            IMainViewModel viewModel,
            MediaStatusKind mediaKind)
        {
            if (viewModel == null)
                return MediaState.Unavailable;
            var count = mediaKind == MediaStatusKind.Floppy ? 4 :
                mediaKind == MediaStatusKind.SecureDigital ? 2 : 0;
            if (count == 0)
                return viewModel.GetMediaState(mediaKind, -1);
            var available = false;
            for (var index = 0; index < count; index++)
            {
                var state = viewModel.GetMediaState(mediaKind, index);
                if (state == MediaState.Mounted)
                    return MediaState.Mounted;
                if (state == MediaState.Empty)
                    available = true;
            }
            return available ? MediaState.Empty : MediaState.Unavailable;
        }

        private void UpdateTapeToolbarState(IMainViewModel viewModel)
        {
            var state = viewModel == null
                ? MediaState.Unavailable
                : viewModel.GetMediaState(MediaStatusKind.Tape, -1);
            if (!_tapeState.HasValue || _tapeState.Value != state)
            {
                _tapeState = state;
                SetSplitButtonImage(_tapeButton, MediaStatusKind.Tape, state);
                ReplaceMenuIndicator(_tapeEjectMenuItem, state);
            }
            _tapeButton.Enabled = state != MediaState.Unavailable;
        }

        private void UpdateOpticalToolbarState(IMainViewModel viewModel)
        {
            var state = viewModel == null
                ? MediaState.Unavailable
                : viewModel.GetMediaState(MediaStatusKind.OpticalDisc, -1);
            if (!_opticalState.HasValue || _opticalState.Value != state)
            {
                _opticalState = state;
                SetSplitButtonImage(
                    _opticalButton,
                    MediaStatusKind.OpticalDisc,
                    state);
                ReplaceMenuIndicator(_opticalEjectMenuItem, state);
            }
            // A disconnected drive is shown gray, but the button remains usable
            // so that the user can connect or select a Windows optical drive.
            _opticalButton.Enabled = _connectOpticalCommand != null &&
                _connectOpticalCommand.CanExecute(this);
        }

        private void UpdateSecureDigitalMenuIndicators(
            IMainViewModel viewModel)
        {
            UpdateMediaMenuIndicators(
                _ejectSdMenuItems,
                _sdMountedStates,
                index => viewModel == null
                    ? MediaState.Unavailable
                    : viewModel.GetMediaState(
                        MediaStatusKind.SecureDigital,
                        index));
            var dirty = viewModel != null &&
                viewModel.HasPendingSdChanges;
            if (_ejectSdMenuItems[0] != null)
                _ejectSdMenuItems[0].Text = dirty ?
                    "Eject SD (unsaved changes)" : "Eject SD";
            if (_exportSdMenuItem != null)
                _exportSdMenuItem.Enabled =
                    _exportFolderSdCommand != null &&
                    _exportFolderSdCommand.CanExecute(this);
            if (_refreshSdMenuItem != null)
                _refreshSdMenuItem.Enabled = _refreshFolderSdCommand != null &&
                    _refreshFolderSdCommand.CanExecute(this);
            ToolStripDropDownButton button;
            if (_mediaButtons.TryGetValue(MediaStatusKind.SecureDigital,
                    out button))
                button.ToolTipText = dirty ?
                    "SD card has unsaved changes" : "SD card";
        }

        private void UpdateFloppyMenuIndicators(IMainViewModel viewModel)
        {
            for (int i = 0; i < _fddMountedStates.Length; i++)
            {
                var load = _loadFddMenuItems[i];
                var eject = _ejectFddMenuItems[i];
                if (load == null || eject == null) continue;
                var state = viewModel == null ? MediaState.Unavailable :
                    viewModel.GetMediaState(MediaStatusKind.Floppy, i);
                var previous = _fddMountedStates[i];
                if (previous == state) continue;
                _fddMountedStates[i] = state;
                ReplaceMenuIndicator(eject, state);
                bool guest = state == MediaState.GuestControlled;
                if (!guest && previous != MediaState.GuestControlled) continue;
                string suffix = guest ? " (VDOS)" : string.Empty;
                load.Text = "Load " + (char)('A' + i) + ":" + suffix;
                eject.Text = "Eject " + (char)('A' + i) + ":" + suffix;
                load.Enabled = !guest && _openFddCommands[i] != null && _openFddCommands[i].CanExecute(this);
                eject.Enabled = !guest && _ejectFddCommands[i] != null && _ejectFddCommands[i].CanExecute(this);
            }
        }

        private static void UpdateMediaMenuIndicators(
            ToolStripMenuItem[] menuItems,
            MediaState?[] mountedStates,
            Func<int, MediaState> getMountedState)
        {
            for (var index = 0; index < menuItems.Length; index++)
            {
                var item = menuItems[index];
                if (item == null)
                    continue;
                var state = getMountedState(index);
                if (mountedStates[index].HasValue &&
                    mountedStates[index].Value == state)
                    continue;
                mountedStates[index] = state;
                ReplaceMenuIndicator(item, state);
            }
        }

        private static void ReplaceMenuIndicator(
            ToolStripMenuItem item,
            MediaState state)
        {
            if (item == null)
                return;
            var oldImage = item.Image;
            item.Image = CreateMediaMenuIndicator(state);
            if (oldImage != null)
                oldImage.Dispose();
            item.ImageScaling = ToolStripItemImageScaling.None;
        }

        private static Bitmap CreateMediaMenuIndicator(MediaState state)
        {
            const int size = 10;
            var image = new Bitmap(size, size);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode =
                    System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(GetMediaStateColor(state)))
                {
                    graphics.FillEllipse(brush, 0, 0, size - 1, size - 1);
                }
            }
            return image;
        }

        private void RefreshMediaToolbarStates()
        {
            _mediaMountedStates.Clear();
            Array.Clear(_fddMountedStates, 0, _fddMountedStates.Length);
            Array.Clear(_sdMountedStates, 0, _sdMountedStates.Length);
            _tapeState = null;
            _opticalState = null;
            UpdateMediaToolbarStates();
        }

        private void RequestCmosReset()
        {
            var machine = DataContext as IMainViewModel;
            var query = _resolver.TryResolve<IUserQuery>();
            if (query == null || query.Show(
                    "Reset CMOS for " + (machine == null ? "the current machine" : machine.ActiveMachineName) + "?",
                    "Reset CMOS",
                    DlgButtonSet.YesNo,
                    DlgIcon.Warning) != DlgResult.Yes)
            {
                return;
            }
            var viewModel = DataContext as IMainViewModel;
            try
            {
                if (viewModel != null && viewModel.ResetCmosState())
                    RefreshMediaToolbarStates();
                else
                    _resolver.Resolve<IUserMessage>().Warning(
                        "The current machine has no resettable CMOS state.");
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                _resolver.Resolve<IUserMessage>().Error("Cannot reset CMOS!\n\n{0}", ex.Message);
            }
        }

        private void menuVmCmosReset_Click(object sender, EventArgs e)
        {
            RequestCmosReset();
        }

        private void menuVmFactoryReset_Click(object sender, EventArgs e)
        {
            RequestFactoryReset();
        }

        private void RequestFactoryReset()
        {
            var machine = DataContext as IMainViewModel;
            var query = _resolver.TryResolve<IUserQuery>();
            if (query == null || query.Show(
                    "Restore factory settings for " + (machine == null ? "the current machine" : machine.ActiveMachineName) +
                    "?\nThis resets the selected machine profile. Disk images and folders are kept.",
                    "Full reset",
                    DlgButtonSet.YesNo,
                    DlgIcon.Warning) != DlgResult.Yes)
            {
                return;
            }
            var viewModel = DataContext as IMainViewModel;
            if (viewModel == null || !viewModel.PrepareFactoryReset())
            {
                return;
            }
            RefreshMediaToolbarStates();
            PortablePaths.ReleaseInstance();
            Application.Restart();
            Close();
        }

        private void SetMediaToolbarImage(MediaStatusKind mediaKind, MediaState state)
        {
            ToolStripDropDownButton button;
            if (!_mediaButtons.TryGetValue(mediaKind, out button))
            {
                return;
            }
            var oldImage = button.Image;
            button.Image = CreateMediaToolbarImage(mediaKind, state);
            if (oldImage != null)
            {
                oldImage.Dispose();
            }
        }

        private static Bitmap CreateMediaToolbarImage(
            MediaStatusKind mediaKind,
            MediaState state)
        {
            var image = new Bitmap(MediaToolbarArtworkWidth, MediaToolbarArtworkHeight);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.Transparent);
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                var artwork = GetMediaArtwork(mediaKind);
                var destination = new Rectangle(
                    0,
                    0,
                    MediaToolbarArtworkWidth,
                    MediaToolbarArtworkHeight);
                if (state == MediaState.Unavailable)
                {
                    using (var attributes = new System.Drawing.Imaging.ImageAttributes())
                    {
                        attributes.SetColorMatrix(
                            new System.Drawing.Imaging.ColorMatrix(new[]
                            {
                                new[] { .30f, .30f, .30f, 0f, 0f },
                                new[] { .59f, .59f, .59f, 0f, 0f },
                                new[] { .11f, .11f, .11f, 0f, 0f },
                                new[] { 0f, 0f, 0f, 1f, 0f },
                                new[] { 0f, 0f, 0f, 0f, 1f },
                            }));
                        graphics.DrawImage(
                            artwork,
                            destination,
                            0,
                            0,
                            artwork.Width,
                            artwork.Height,
                            GraphicsUnit.Pixel,
                            attributes);
                    }
                }
                else
                {
                    graphics.DrawImage(artwork, destination);
                }

                var dotColor = GetMediaStateColor(state);
                var dotX = MediaToolbarArtworkWidth - MediaStatusDotDiameter - 1;
                var dotY = MediaToolbarArtworkHeight - MediaStatusDotDiameter - 1;
                graphics.FillEllipse(Brushes.WhiteSmoke,
                    dotX - 1, dotY - 1,
                    MediaStatusDotDiameter + 2,
                    MediaStatusDotDiameter + 2);
                using (var dotBrush = new SolidBrush(dotColor))
                {
                    graphics.FillEllipse(dotBrush,
                        dotX, dotY,
                        MediaStatusDotDiameter,
                        MediaStatusDotDiameter);
                }
            }
            return image;
        }

        private static Image GetMediaArtwork(MediaStatusKind mediaKind)
        {
            switch (mediaKind)
            {
                case MediaStatusKind.SecureDigital:
                    return global::ZXMAK2.Host.WinForms.Properties.Resources.EmuSdImage_104x72;
                case MediaStatusKind.HardDisk:
                    return global::ZXMAK2.Host.WinForms.Properties.Resources.EmuHddImage_104x72;
                case MediaStatusKind.Tape:
                    return global::ZXMAK2.Host.WinForms.Properties.Resources.EmuTapeImage_104x72;
                case MediaStatusKind.OpticalDisc:
                    return global::ZXMAK2.Host.WinForms.Properties.Resources.EmuCdImage_104x72;
                default:
                    return global::ZXMAK2.Host.WinForms.Properties.Resources.EmuFddImage_104x72;
            }
        }

        private static Color GetMediaStateColor(MediaState state)
        {
            switch (state)
            {
                case MediaState.Mounted:
                    return Color.FromArgb(35, 180, 70);
                case MediaState.Empty:
                    return Color.FromArgb(215, 55, 50);
                default:
                    return Color.FromArgb(135, 135, 135);
            }
        }

        private static void SetSplitButtonImage(
            ToolStripSplitButton button,
            MediaStatusKind mediaKind,
            MediaState state)
        {
            if (button == null)
                return;
            var oldImage = button.Image;
            button.Image = CreateMediaToolbarImage(mediaKind, state);
            if (oldImage != null)
                oldImage.Dispose();
        }

        private void QuickBootStateTimer_OnTick(object sender, EventArgs e)
        {
            UpdateRecordingState();
            UpdateQuickBootAvailability();
            UpdateMediaToolbarStates();
        }

        private void MenuTools_OnDropDownOpening(object sender, EventArgs e)
        {
            UpdateQuickBootAvailability();
            // Device reconfiguration clears Tools; restore the diagnostic entry
            // without adding a command that would pause/reconfigure the machine.
            if (!menuTools.DropDownItems.Contains(_menuAudioDiagnostics))
                menuTools.DropDownItems.Add(_menuAudioDiagnostics);
        }

        private void UpdateQuickBootAvailability()
        {
            var available = CommandQuickLoad != null &&
                CommandQuickLoad.CanExecute(null);
            if (_quickBootAvailable == available)
            {
                return;
            }
            _quickBootAvailable = available;
            if (CommandQuickLoad != null)
            {
                CommandQuickLoad.Update();
            }
            if (available)
            {
                if (!menuTools.DropDownItems.Contains(_menuToolsQuickBoot))
                {
                    menuTools.DropDownItems.Add(_menuToolsQuickBoot);
                    SortMenuTools();
                }
            }
            else
            {
                menuTools.DropDownItems.Remove(_menuToolsQuickBoot);
            }
        }

        #endregion Menu Handlers


        #region Bind Helpers

        private void BindCommand(ToolStripItem target, string path, object parameter = null)
        {
            target.Tag = parameter; // CommandParameter
            _binding.Bind(target, "Command", path);
            _binding.Bind(target, "Text", path + ".Text");
            _binding.Bind(target, "Checked", path + ".Checked");
            _binding.Bind(target, "Visible", path, arg => arg != null);
        }

        private void BindCommandLight(ToolStripItem target, string path, object parameter = null)
        {
            target.Tag = parameter; // CommandParameter
            _binding.Bind(target, "Command", path);
            _binding.Bind(target, "Visible", path, arg => arg != null);
        }

        private static bool CanExecute(ICommand command, object arg)
        {
            return command != null && command.CanExecute(arg);
        }

        private static void OnCommand(ICommand command, object arg = null)
        {
            if (command == null || !command.CanExecute(arg))
            {
                return;
            }
            command.Execute(arg);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged(string propertyName)
        {
            var handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        #endregion Bind Helpers
    }
}
