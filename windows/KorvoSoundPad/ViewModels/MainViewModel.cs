using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KorvoSoundPad.Models;
using KorvoSoundPad.Services;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace KorvoSoundPad.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public const int ShareTab = 0;
    public const int ConsoleTab = 1;
    public const int KeysTab = 2;
    public const int DevicesTab = 3;
    public const int HelpTab = 4;
    public const int SettingsTab = 5;
    public const int LogTab = 6;
    public const int AboutTab = 7;

    private readonly ConfigurationStore store;
    private readonly LogService log = new();
    private readonly AudioEngine audioEngine;
    private readonly SerialLinkService serialLink;
    private readonly object pageSyncGate = new();
    private readonly Dictionary<string, CancellationTokenSource> windowsPresses = [];
    private readonly HashSet<string> windowsHoldKeys = [];
    private readonly HashSet<string> boardPressedKeys = [];
    private CancellationTokenSource? saveCancellation;
    private CancellationTokenSource? pageSyncCancellation;
    private CancellationTokenSource? shareStartCancellation;
    private bool pageSyncQueued;
    private bool pageSyncRunning;
    private bool shuttingDown;

    [ObservableProperty] private AppConfiguration configuration = new();
    [ObservableProperty] private SoundProfile activeProfile = new();
    [ObservableProperty] private SoundPage activePage = new();
    [ObservableProperty] private SoundKey? selectedKey;
    [ObservableProperty] private int activePageIndex;
    [ObservableProperty] private string connectionStatus = "未连接开发板";
    [ObservableProperty] private string audioStatus = "音频引擎未启动";
    [ObservableProperty] private bool isAudioRunning;
    [ObservableProperty] private int activeSoundCount;
    [ObservableProperty] private double outputLevel;
    [ObservableProperty] private double microphoneLevel;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private int selectedTabIndex = ConsoleTab;
    [ObservableProperty] private bool hasVirtualCable;
    [ObservableProperty] private bool isApplicationSharing;
    private bool sharingStartInProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string errorMessage = "";

    public MainViewModel(ConfigurationStore? configurationStore = null)
    {
        store = configurationStore ?? new ConfigurationStore();
        audioEngine = new AudioEngine(log);
        serialLink = new SerialLinkService(log);
        audioEngine.StateChanged += () => RunOnUi(UpdateEngineState);
        audioEngine.PlaybackChanged += () => RunOnUi(() => ActiveSoundCount = audioEngine.ActiveSoundCount);
        audioEngine.KeyStateChanged += (id, active, confirmation) => RunOnUi(async () =>
        {
            SetKeyState(id, active, confirmation);
            await serialLink.SendKeyState(id, active, confirmation);
        });
        audioEngine.OutputLevelChanged += level => RunOnUi(() => OutputLevel = level);
        audioEngine.MicrophoneLevelChanged += level => RunOnUi(() => MicrophoneLevel = level);
        audioEngine.ApplicationShareChanged += () => RunOnUi(SyncApplicationShareState);
        log.ErrorAdded += message => RunOnUi(() => ErrorMessage = message);
        serialLink.ConnectionChanged += () => RunOnUi(async () =>
        {
            OnPropertyChanged(nameof(SerialConnected));
            UpdateConnectionStatus();
            if (serialLink.IsConnected)
            {
                RequestPageSync();
            }
            else
            {
                await StopAllAsync();
            }
        });
        serialLink.ReadyReceived += () => RunOnUi(RequestPageSync);
        serialLink.KeyEventReceived += (id, eventName) => RunOnUi(async () =>
        {
            var key = Profiles.SelectMany(profile => profile.Pages)
                .SelectMany(page => page.Keys).FirstOrDefault(item => item.Id == id);
            if (eventName.Equals("up", StringComparison.OrdinalIgnoreCase))
            {
                var wasPressed = boardPressedKeys.Remove(id);
                var isActive = key is not null &&
                               (key.IsPlaying || key.IsAwaitingConfirmation ||
                                audioEngine.GetActiveKeyIds().Contains(id));
                if (!wasPressed && !isActive && !audioEngine.GetActiveKeyIds().Contains(id))
                {
                    return;
                }
                if (key is not null)
                {
                    await audioEngine.HandleKeyEventAsync(key, eventName);
                }
                else
                {
                    await audioEngine.StopKeyAsync(id);
                }
                return;
            }
            if (key is not null)
            {
                if (eventName.Equals("down", StringComparison.OrdinalIgnoreCase) ||
                    eventName.Equals("armed", StringComparison.OrdinalIgnoreCase))
                {
                    boardPressedKeys.Add(id);
                }
                await audioEngine.HandleKeyEventAsync(key, eventName);
            }
        });
        serialLink.PageRequested += page => RunOnUi(() =>
        {
            if (page < 0 || page >= ActiveProfile.Pages.Count) return;
            SetPage(page);
            RequestPageSync();
        });
        serialLink.StopAllRequested += () => RunOnUi(StopAllAsync);
        ThemeService.Changed += _ => RunOnUi(RefreshKeyTheme);
        serialLink.LockChanged += locked => RunOnUi(async () =>
        {
            Configuration.Locked = locked;
            audioEngine.Locked = locked;
            if (locked)
            {
                CancelAllWindowsPresses();
                await audioEngine.StopAllAsync();
            }
            OnPropertyChanged(nameof(Locked));
            ScheduleSave();
            await serialLink.SendState(audioEngine.IsRunning, audioEngine.ActiveSoundCount, locked);
        });

        HelpSteps =
        [
            new HelpStep("装好虚拟声卡",
                "装一个虚拟声卡，Windows 里会多出一对设备：程序把声音送到 CABLE Input，游戏从 CABLE Output 读。",
                "下载 VB-CABLE", new RelayCommand(OpenVirtualCableDownload)),
            new HelpStep("让程序把声音送到虚拟声卡",
                "在“设备”页把“游戏用虚拟麦克风”选成 CABLE Input，再点“应用设备并重启音频”。",
                "去设备页", new RelayCommand(() => SelectedTabIndex = DevicesTab)),
            new HelpStep("启动音频引擎",
                "引擎会把真实麦克风和音效混在一起，持续送到虚拟声卡。引擎停了，游戏里就听不到你的声音。",
                "启动音频引擎", new RelayCommand(() => _ = StartAudioAsync())),
            new HelpStep("在游戏里选录音设备",
                "在 Minecraft Simple Voice Chat 的语音设置里，把录音设备选成 CABLE Output，不要选 CABLE Input。",
                "打开 Windows 声音设置", new RelayCommand(OpenSoundSettings)),
            new HelpStep("试一下",
                "回到音效控制台点 A 测试音。自己能听到，说明本地监听正常；再让队友确认游戏里能听到音效。",
                "去音效控制台", new RelayCommand(() => SelectedTabIndex = ConsoleTab))
        ];
    }

    public ObservableCollection<SoundProfile> Profiles { get; } = [];
    public ObservableCollection<SoundKey> CurrentKeys { get; } = [];
    public ObservableCollection<AudioShareAppItem> ShareApplications { get; } = [];
    public ObservableCollection<AudioDeviceItem> MicrophoneDevices { get; } = [];
    public ObservableCollection<AudioDeviceItem> VirtualDevices { get; } = [];
    public ObservableCollection<AudioDeviceItem> MonitorDevices { get; } = [];
    public ObservableCollection<string> SerialPorts { get; } = [];
    public ObservableCollection<HelpStep> HelpSteps { get; }
    public LogService Log => log;
    public IEnumerable<TriggerMode> TriggerModes { get; } = Enum.GetValues<TriggerMode>();
    public IEnumerable<RetriggerMode> RetriggerModes { get; } = Enum.GetValues<RetriggerMode>();
    public string PageDisplay => $"{ActivePageIndex + 1} / {ActiveProfile.Pages.Count}";
    public string AppVersion => $"版本 {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "未知"}";
    public string AudioButtonText => IsAudioRunning ? "停止音频引擎" : "启动音频引擎";
    public bool SerialConnected => serialLink.IsConnected;
    public bool ShowEngineNotice => !IsAudioRunning;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool CanStartSharing => !IsApplicationSharing && IsAudioRunning &&
                                   ShareApplications.Any(item => item.IsSelected);
    public bool CanStopSharing => IsApplicationSharing;
    public bool CanEditShareSelection => !IsApplicationSharing;
    public bool HasNoShareApplications => ShareApplications.Count == 0;

    public string ShareStatus
    {
        get
        {
            if (!IsAudioRunning) return "请先启动音频引擎";
            if (IsApplicationSharing)
            {
                var active = ShareApplications.Count(item => item.IsSharing);
                return active > 0 ? $"正在分享 {active} 个应用" : "正在启动分享";
            }
            return ShareApplications.Count == 0
                ? "没有检测到可分享的应用"
                : $"已检测到 {ShareApplications.Count} 个应用，请勾选后开始分享";
        }
    }

    public IEnumerable<ThemeOption> ThemeOptions { get; } =
    [
        new ThemeOption(ThemeService.System, "跟随系统"),
        new ThemeOption(ThemeService.Light, "浅色"),
        new ThemeOption(ThemeService.Dark, "深色")
    ];

    /// <summary>外观。改完立刻换调色板并保存。</summary>
    public ThemeOption SelectedTheme
    {
        get => ThemeOptions.First(option => option.Value == ThemeService.Normalize(Configuration.Theme));
        set
        {
            if (value is null) return;
            var normalized = ThemeService.Normalize(value.Value);
            if (Configuration.Theme == normalized) return;
            Configuration.Theme = normalized;
            ThemeService.Apply(normalized);
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool MicrophoneMuted
    {
        get => Configuration.Audio.MicrophoneMuted;
        set => SetAudioSetting(value, () => Configuration.Audio.MicrophoneMuted = value);
    }

    public bool MonitorMicrophone
    {
        get => Configuration.Audio.MonitorMicrophone;
        set => SetAudioSetting(value, () => Configuration.Audio.MonitorMicrophone = value);
    }

    public bool MonitorEffects
    {
        get => Configuration.Audio.MonitorEffects;
        set => SetAudioSetting(value, () => Configuration.Audio.MonitorEffects = value);
    }

    public double MicrophoneVolume
    {
        get => Configuration.Audio.MicrophoneVolume;
        set => SetAudioSetting(Math.Clamp(value, 0, 1), () => Configuration.Audio.MicrophoneVolume = value);
    }

    public double EffectsVolume
    {
        get => Configuration.Audio.EffectsVolume;
        set => SetAudioSetting(Math.Clamp(value, 0, 1), () => Configuration.Audio.EffectsVolume = value);
    }

    public double ShareVolume
    {
        get => Configuration.Audio.ShareVolume;
        set => SetAudioSetting(Math.Clamp(value, 0, 1), () => Configuration.Audio.ShareVolume = value);
    }

    public double MonitorVolume
    {
        get => Configuration.Audio.MonitorVolume;
        set => SetAudioSetting(Math.Clamp(value, 0, 1), () => Configuration.Audio.MonitorVolume = value);
    }

    public string MicrophoneDeviceId
    {
        get => Configuration.Audio.MicrophoneDeviceId;
        set => SetAudioSetting(value ?? "", () => Configuration.Audio.MicrophoneDeviceId = value ?? "", false);
    }

    public string VirtualDeviceId
    {
        get => Configuration.Audio.VirtualDeviceId;
        set
        {
            SetAudioSetting(value ?? "", () => Configuration.Audio.VirtualDeviceId = value ?? "", false);
            UpdateHelp();
        }
    }

    public string MonitorDeviceId
    {
        get => Configuration.Audio.MonitorDeviceId;
        set => SetAudioSetting(value ?? "", () => Configuration.Audio.MonitorDeviceId = value ?? "", false);
    }

    public string SerialPortName
    {
        get => string.IsNullOrWhiteSpace(Configuration.SerialPortName) ? "自动搜索" : Configuration.SerialPortName;
        set
        {
            var normalized = value == "自动搜索" ? "" : value ?? "";
            if (Configuration.SerialPortName == normalized) return;
            Configuration.SerialPortName = normalized;
            serialLink.SelectedPort = Configuration.SerialPortName;
            serialLink.Reconnect();
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    /// <summary>开发板是可选的。关掉后程序不再搜索串口，界面里也不再显示连接状态。</summary>
    public bool BoardEnabled
    {
        get => Configuration.BoardEnabled;
        set
        {
            if (Configuration.BoardEnabled == value) return;
            Configuration.BoardEnabled = value;
            serialLink.Enabled = value;
            if (!value) serialLink.Reconnect();
            OnPropertyChanged();
            OnPropertyChanged(nameof(BoardDisabled));
            UpdateConnectionStatus();
            ScheduleSave();
        }
    }

    public bool BoardDisabled => !Configuration.BoardEnabled;

    public bool StartWithWindows
    {
        get => Configuration.StartWithWindows;
        set
        {
            if (Configuration.StartWithWindows == value) return;
            try
            {
                StartupService.SetEnabled(value);
                Configuration.StartWithWindows = value;
                OnPropertyChanged();
                ScheduleSave();
            }
            catch (Exception exception)
            {
                log.Error($"开机启动设置失败：{exception.Message}");
            }
        }
    }

    public bool CloseToTray
    {
        get => Configuration.CloseToTray;
        set
        {
            if (Configuration.CloseToTray == value) return;
            Configuration.CloseToTray = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public int MaxPolyphony
    {
        get => Configuration.MaxPolyphony;
        set
        {
            var normalized = Math.Clamp(value, 1, 16);
            if (Configuration.MaxPolyphony == normalized) return;
            Configuration.MaxPolyphony = normalized;
            audioEngine.MaxPolyphony = normalized;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool Locked
    {
        get => Configuration.Locked;
        set
        {
            if (Configuration.Locked == value) return;
            Configuration.Locked = value;
            audioEngine.Locked = value;
            if (value) _ = StopAllAsync();
            OnPropertyChanged();
            _ = serialLink.SendLock(value);
            _ = serialLink.SendState(audioEngine.IsRunning, audioEngine.ActiveSoundCount, value);
            ScheduleSave();
        }
    }

    public async Task InitializeAsync()
    {
        TestToneService.EnsureExists(store.TestTonePath);
        Configuration = await store.LoadAsync();
        ThemeService.Apply(Configuration.Theme);
        audioEngine.Locked = Configuration.Locked;
        audioEngine.MaxPolyphony = Configuration.MaxPolyphony;
        serialLink.SelectedPort = Configuration.SerialPortName;
        serialLink.Enabled = Configuration.BoardEnabled;
        AttachConfiguration();
        Profiles.Clear();
        foreach (var profile in Configuration.Profiles)
        {
            Profiles.Add(profile);
        }
        ActiveProfile = Configuration.Profiles.First(profile => profile.Id == Configuration.ActiveProfileId);
        SetPage(0);
        RefreshDevices();
        RefreshSerialPorts();
        RefreshAudioProperties();
        UpdateConnectionStatus();
        serialLink.Start();
        if (!string.IsNullOrWhiteSpace(Configuration.Audio.VirtualDeviceId))
        {
            await StartAudioAsync();
        }
        else
        {
            AudioStatus = "还没选虚拟声卡";
            log.Warn("未检测到虚拟声卡。音效功能会在选择 CABLE Input 后可用");
        }

        if (!Configuration.HelpSeen)
        {
            // 第一次打开直接停在帮助页，用户看完再自己关掉。
            SelectedTabIndex = HelpTab;
            Configuration.HelpSeen = true;
            ScheduleSave();
        }
    }

    private void AttachConfiguration()
    {
        foreach (var profile in Configuration.Profiles)
        {
            AttachProfile(profile);
        }
    }

    private void AttachProfile(SoundProfile profile)
    {
        profile.PropertyChanged += OnModelChanged;
        foreach (var page in profile.Pages)
        {
            AttachPage(page);
        }
    }

    private void AttachPage(SoundPage page)
    {
        page.PropertyChanged += OnModelChanged;
        foreach (var key in page.Keys)
        {
            key.PropertyChanged += OnModelChanged;
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (sender is SoundKey && eventArgs.PropertyName is nameof(SoundKey.IsPlaying) or
            nameof(SoundKey.IsAwaitingConfirmation) or nameof(SoundKey.IsSelected))
        {
            return;
        }
        if (sender is SoundKey key &&
            ((eventArgs.PropertyName == nameof(SoundKey.Disabled) && key.Disabled) ||
             (eventArgs.PropertyName == nameof(SoundKey.AudioPath) && string.IsNullOrWhiteSpace(key.AudioPath))))
        {
            _ = audioEngine.StopKeyAsync(key.Id);
        }
        ScheduleSave();
        SchedulePageSync();
    }

    partial void OnActiveProfileChanged(SoundProfile value)
    {
        if (value is null || !Configuration.Profiles.Contains(value)) return;
        Configuration.ActiveProfileId = value.Id;
        SetPage(0);
        ScheduleSave();
        SchedulePageSync();
    }

    partial void OnSelectedKeyChanged(SoundKey? value)
    {
        foreach (var key in CurrentKeys)
        {
            key.IsSelected = ReferenceEquals(key, value);
        }
    }

    private void SetPage(int index)
    {
        if (ActiveProfile.Pages.Count == 0) return;
        ActivePageIndex = Math.Clamp(index, 0, ActiveProfile.Pages.Count - 1);
        ActivePage = ActiveProfile.Pages[ActivePageIndex];
        ActivePage.EnsureSlots();
        CurrentKeys.Clear();
        foreach (var key in ActivePage.Keys)
        {
            CurrentKeys.Add(key);
        }
        SelectedKey = CurrentKeys[0];
        OnPropertyChanged(nameof(PageDisplay));
    }

    private void SetKeyState(string keyId, bool playing, bool awaitingConfirmation)
    {
        foreach (var key in Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Keys))
        {
            if (key.Id != keyId) continue;
            key.IsPlaying = playing;
            key.IsAwaitingConfirmation = awaitingConfirmation;
        }
    }

    [RelayCommand]
    private void PreviousPage()
    {
        SetPage(ActivePageIndex - 1);
        SchedulePageSync();
    }

    [RelayCommand]
    private void NextPage()
    {
        SetPage(ActivePageIndex + 1);
        SchedulePageSync();
    }

    [RelayCommand]
    private void AddPage()
    {
        var page = new SoundPage { Name = $"页面 {ActiveProfile.Pages.Count + 1}" };
        page.EnsureSlots();
        ActiveProfile.Pages.Add(page);
        AttachPage(page);
        SetPage(ActiveProfile.Pages.Count - 1);
        ScheduleSave();
        SchedulePageSync();
    }

    [RelayCommand]
    private void DeletePage()
    {
        if (ActiveProfile.Pages.Count <= 1) return;
        if (MessageBox.Show("确定删除当前页面及其按钮配置吗？", "删除页面",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        ActiveProfile.Pages.Remove(ActivePage);
        SetPage(Math.Min(ActivePageIndex, ActiveProfile.Pages.Count - 1));
        ScheduleSave();
        SchedulePageSync();
    }

    [RelayCommand]
    private void AddProfile()
    {
        var profile = new SoundProfile { Name = $"方案 {Profiles.Count + 1}" };
        profile.Normalize();
        AttachProfile(profile);
        Configuration.Profiles.Add(profile);
        Profiles.Add(profile);
        ActiveProfile = profile;
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (Profiles.Count <= 1) return;
        if (MessageBox.Show("确定删除当前方案吗？", "删除方案",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Configuration.Profiles.Remove(ActiveProfile);
        Profiles.Remove(ActiveProfile);
        ActiveProfile = Profiles[0];
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        RefreshDeviceCollection(MicrophoneDevices, DataFlow.Capture, true);
        RefreshDeviceCollection(VirtualDevices, DataFlow.Render, false);
        RefreshDeviceCollection(MonitorDevices, DataFlow.Render, true);
        HasVirtualCable = AudioDeviceService.HasVirtualCable();
        if (string.IsNullOrWhiteSpace(Configuration.Audio.VirtualDeviceId))
        {
            Configuration.Audio.VirtualDeviceId = AudioDeviceService.FindPreferredVirtualOutput();
            OnPropertyChanged(nameof(VirtualDeviceId));
        }
        UpdateHelp();
    }

    private static void RefreshDeviceCollection(ObservableCollection<AudioDeviceItem> collection,
        DataFlow flow, bool includeDefault)
    {
        collection.Clear();
        if (includeDefault) collection.Add(new AudioDeviceItem("", "系统默认设备", flow));
        foreach (var device in AudioDeviceService.GetDevices(flow)) collection.Add(device);
    }

    [RelayCommand]
    private void RefreshSerialPorts()
    {
        SerialPorts.Clear();
        SerialPorts.Add("自动搜索");
        foreach (var name in SerialLinkService.GetPortNames()) SerialPorts.Add(name);
        OnPropertyChanged(nameof(SerialPortName));
    }

    [RelayCommand]
    private void ReconnectSerial()
    {
        if (!BoardEnabled) BoardEnabled = true;
        serialLink.Reconnect();
    }

    [RelayCommand]
    private void ShowHelp() => SelectedTabIndex = HelpTab;

    [RelayCommand]
    private void ShowErrorLog() => SelectedTabIndex = LogTab;

    [RelayCommand]
    private void DismissError() => ErrorMessage = "";

    [RelayCommand]
    private async Task RefreshShareApplicationsAsync()
    {
        if (IsApplicationSharing) return;
        try
        {
            var selected = ShareApplications
                .Where(item => item.IsSelected)
                .Select(item => item.ProcessId)
                .ToHashSet();
            var apps = await Task.Run(AudioDeviceService.GetAudioApplications);
            ShareApplications.Clear();
            foreach (var app in apps)
            {
                var item = new AudioShareAppItem(app, OnShareSelectionChanged)
                {
                    IsSelected = selected.Contains(app.ProcessId)
                };
                ShareApplications.Add(item);
            }
            UpdateShareCommandState();
        }
        catch (Exception exception)
        {
            log.Error($"读取音频应用列表失败：{exception.Message}");
        }
    }

    [RelayCommand]
    private async Task StartSharingAsync()
    {
        if (IsApplicationSharing || !IsAudioRunning) return;
        var selected = ShareApplications.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0) return;

        var cancellation = new CancellationTokenSource();
        shareStartCancellation = cancellation;
        sharingStartInProgress = true;
        IsApplicationSharing = true;
        UpdateShareCommandState();
        try
        {
            foreach (var app in selected)
            {
                if (cancellation.IsCancellationRequested) break;
                try
                {
                    await audioEngine.StartApplicationShareAsync(app.ProcessId, app.Name);
                    if (!cancellation.IsCancellationRequested && audioEngine.IsApplicationSharing(app.ProcessId))
                    {
                        app.IsSharing = true;
                    }
                }
                catch (Exception exception)
                {
                    if (!cancellation.IsCancellationRequested)
                    {
                        log.Error($"无法分享“{app.Name}”的音频：{exception.Message}");
                    }
                }
            }
        }
        finally
        {
            if (ReferenceEquals(shareStartCancellation, cancellation))
            {
                shareStartCancellation = null;
                sharingStartInProgress = false;
            }
            cancellation.Dispose();
            SyncApplicationShareState();
        }
    }

    [RelayCommand]
    private void StopSharing()
    {
        shareStartCancellation?.Cancel();
        audioEngine.StopAllApplicationShares();
        SyncApplicationShareState();
    }

    private void OnShareSelectionChanged() => UpdateShareCommandState();

    private void SyncApplicationShareState()
    {
        var active = audioEngine.GetApplicationShareProcessIds().ToHashSet();
        foreach (var app in ShareApplications)
        {
            app.IsSharing = active.Contains(app.ProcessId);
        }
        IsApplicationSharing = active.Count > 0 || sharingStartInProgress;
        UpdateShareCommandState();
    }

    private void UpdateShareCommandState()
    {
        OnPropertyChanged(nameof(CanStartSharing));
        OnPropertyChanged(nameof(CanStopSharing));
        OnPropertyChanged(nameof(CanEditShareSelection));
        OnPropertyChanged(nameof(HasNoShareApplications));
        OnPropertyChanged(nameof(ShareStatus));
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == ShareTab && !IsApplicationSharing)
        {
            _ = RefreshShareApplicationsAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleAudioAsync()
    {
        if (IsBusy) return;
        if (IsAudioRunning)
        {
            StopAudioEngine();
        }
        else
        {
            await StartAudioAsync();
        }
    }

    /// <summary>供托盘菜单等外部入口直接停止引擎（不会误触发启动）。</summary>
    public void StopAudioEngine()
    {
        CancelAllWindowsPresses();
        audioEngine.Stop();
        UpdateEngineState();
    }

    [RelayCommand]
    private async Task ApplyAudioDevicesAsync()
    {
        if (IsBusy) return;
        CancelAllWindowsPresses();
        audioEngine.Stop();
        await StartAudioAsync();
        ScheduleSave();
    }

    private async Task StartAudioAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            AudioStatus = "正在启动音频引擎";
            await Task.Run(() => audioEngine.Start(Configuration.Audio));
            UpdateEngineState();
        }
        catch (Exception exception)
        {
            AudioStatus = "音频启动失败，请检查设备选择";
            log.Error($"音频启动失败：{exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateEngineState()
    {
        IsAudioRunning = audioEngine.IsRunning;
        ActiveSoundCount = audioEngine.ActiveSoundCount;
        AudioStatus = IsAudioRunning ? "虚拟麦克风运行中" : "音频引擎未启动";
        OnPropertyChanged(nameof(AudioButtonText));
        OnPropertyChanged(nameof(ShowEngineNotice));
        if (!IsAudioRunning)
        {
            shareStartCancellation?.Cancel();
            CancelAllWindowsPresses();
            SyncApplicationShareState();
        }
        else
        {
            UpdateShareCommandState();
        }
        _ = serialLink.SendState(IsAudioRunning, ActiveSoundCount, Locked);
        UpdateHelp();
    }

    private void UpdateConnectionStatus()
    {
        if (!Configuration.BoardEnabled)
        {
            ConnectionStatus = "未连接开发板";
        }
        else if (serialLink.IsConnected)
        {
            ConnectionStatus = $"已连接 {serialLink.CurrentPortName}";
        }
        else
        {
            ConnectionStatus = "正在搜索开发板";
        }
    }

    /// <summary>把当前检测到的状态写回帮助页的每一步。</summary>
    private void UpdateHelp()
    {
        if (HelpSteps.Count < 5) return;
        HelpSteps[0].Set(HasVirtualCable ? HelpStepState.Done : HelpStepState.Pending,
            HasVirtualCable ? "已检测到 CABLE Input" : "还没有检测到虚拟声卡");

        var selected = VirtualDevices.FirstOrDefault(device => device.Id == Configuration.Audio.VirtualDeviceId);
        var chosen = !string.IsNullOrWhiteSpace(Configuration.Audio.VirtualDeviceId) && selected is not null;
        HelpSteps[1].Set(chosen ? HelpStepState.Done : HelpStepState.Pending,
            chosen ? $"已选择 {selected!.Name}" : "还没有选择虚拟声卡");

        HelpSteps[2].Set(IsAudioRunning ? HelpStepState.Done : HelpStepState.Pending,
            IsAudioRunning ? "音频引擎运行中" : "音频引擎没有运行");

        HelpSteps[3].Set(HelpStepState.Unknown, "程序看不到游戏里的设置");
        HelpSteps[4].Set(HelpStepState.Unknown, "等你试完");
    }

    [RelayCommand]
    private async Task StopAllAsync()
    {
        CancelAllWindowsPresses();
        await audioEngine.StopAllAsync();
        ActiveSoundCount = audioEngine.ActiveSoundCount;
        await serialLink.SendState(audioEngine.IsRunning, audioEngine.ActiveSoundCount, Locked);
    }

    [RelayCommand]
    private async Task StopSelectedKeyAsync()
    {
        if (SelectedKey is null) return;
        CancelWindowsPress(SelectedKey.Id);
        windowsHoldKeys.Remove(SelectedKey.Id);
        await audioEngine.StopKeyAsync(SelectedKey.Id);
    }

    [RelayCommand]
    private async Task TestKeyAsync(SoundKey? key)
    {
        key ??= SelectedKey;
        if (key is not null) await audioEngine.TriggerFromWindowsAsync(key);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PressKeyAsync(SoundKey? key)
    {
        if (key is null) return;
        CancelWindowsPress(key.Id);
        var hold = key.TriggerMode is TriggerMode.HoldToPlay or TriggerMode.HoldToLoop;
        if (hold) windowsHoldKeys.Add(key.Id);
        if (key.LongPressMs <= 0)
        {
            if (hold)
            {
                await audioEngine.HandleKeyEventAsync(key, "down");
            }
            return;
        }

        var cancellation = new CancellationTokenSource();
        windowsPresses[key.Id] = cancellation;
        try
        {
            await Task.Delay(key.LongPressMs, cancellation.Token);
            await audioEngine.HandleKeyEventAsync(key, "armed");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (windowsPresses.TryGetValue(key.Id, out var current) && ReferenceEquals(current, cancellation))
            {
                windowsPresses.Remove(key.Id);
            }
            cancellation.Dispose();
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ReleaseKeyAsync(SoundKey? key)
    {
        if (key is null) return;
        CancelWindowsPress(key.Id);
        if (windowsHoldKeys.Remove(key.Id))
        {
            await audioEngine.StopKeyAsync(key.Id);
        }
    }

    private void CancelWindowsPress(string keyId)
    {
        if (windowsPresses.Remove(keyId, out var cancellation))
        {
            cancellation.Cancel();
        }
    }

    private void CancelAllWindowsPresses()
    {
        var cancellations = windowsPresses.Values.ToArray();
        windowsPresses.Clear();
        windowsHoldKeys.Clear();
        boardPressedKeys.Clear();
        foreach (var cancellation in cancellations)
        {
            cancellation.Cancel();
        }
    }

    [RelayCommand]
    private void SelectKey(SoundKey key) => SelectedKey = key;

    [RelayCommand]
    private async Task ImportAudioAsync()
    {
        if (SelectedKey is null) return;
        var dialog = new OpenFileDialog
        {
            Title = "导入音频",
            Filter = "常用音频|*.wav;*.mp3;*.flac;*.ogg;*.aac;*.m4a;*.wma;*.aif;*.aiff|所有文件|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        IsBusy = true;
        string? imported = null;
        try
        {
            imported = await store.ImportMediaAsync(dialog.FileName);
            var sound = await PcmSoundLoader.LoadAsync(imported);
            SelectedKey.AudioPath = imported;
            SelectedKey.Disabled = false;
            if (SelectedKey.Label.StartsWith("未配置", StringComparison.Ordinal))
            {
                SelectedKey.Label = Path.GetFileNameWithoutExtension(dialog.FileName);
            }
            log.Info($"已导入音频：{SelectedKey.Label}（{sound.Duration.TotalSeconds:0.0} 秒）");
        }
        catch (Exception exception)
        {
            if (imported is not null) File.Delete(imported);
            log.Error($"音频导入失败：{exception.Message}");
            MessageBox.Show(exception.Message, "无法导入音频", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearAudioAsync()
    {
        if (SelectedKey is null) return;
        await audioEngine.StopKeyAsync(SelectedKey.Id);
        SelectedKey.AudioPath = "";
        SelectedKey.Disabled = true;
    }

    [RelayCommand]
    private async Task ImportImageAsync()
    {
        if (SelectedKey is null) return;
        var dialog = new OpenFileDialog
        {
            Title = "导入按钮图片",
            Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            ImageConverter.ValidateImage(dialog.FileName);
            SelectedKey.ImagePath = await store.ImportMediaAsync(dialog.FileName);
        }
        catch (Exception exception)
        {
            log.Error($"图片导入失败：{exception.Message}");
            MessageBox.Show(exception.Message, "无法导入图片", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void ClearImage()
    {
        if (SelectedKey is not null) SelectedKey.ImagePath = "";
    }

    [RelayCommand]
    private async Task ExportProfileAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出方案包",
            Filter = "Korvo 方案包|*.kspack",
            FileName = ActiveProfile.Name + ".kspack"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await ProfilePackageService.ExportAsync(ActiveProfile, dialog.FileName);
            log.Info($"方案已导出：{dialog.FileName}");
        }
        catch (Exception exception)
        {
            log.Error($"方案导出失败：{exception.Message}");
        }
    }

    [RelayCommand]
    private async Task ImportProfileAsync()
    {
        var dialog = new OpenFileDialog { Title = "导入方案包", Filter = "Korvo 方案包|*.kspack" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var profile = await ProfilePackageService.ImportAsync(dialog.FileName, store.MediaDirectory);
            AttachProfile(profile);
            Configuration.Profiles.Add(profile);
            Profiles.Add(profile);
            ActiveProfile = profile;
            log.Info($"方案已导入：{profile.Name}");
        }
        catch (Exception exception)
        {
            log.Error($"方案导入失败：{exception.Message}");
            MessageBox.Show(exception.Message, "无法导入方案", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void OpenSoundSettings() => OpenExternal("ms-settings:sound");

    [RelayCommand]
    private void OpenVirtualCableDownload() => OpenExternal("https://vb-audio.com/Cable/");

    [RelayCommand]
    private void OpenDataDirectory()
    {
        Directory.CreateDirectory(store.DataDirectory);
        OpenExternal(store.DataDirectory);
    }

    private void OpenExternal(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            log.Warn($"无法打开目标：{exception.Message}");
        }
    }

    private void SetAudioSetting<T>(T value, Action apply, bool updateEngine = true,
        [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        apply();
        OnPropertyChanged(propertyName);
        if (updateEngine) audioEngine.UpdateSettings(Configuration.Audio);
        ScheduleSave();
    }

    private void RefreshAudioProperties()
    {
        OnPropertyChanged(nameof(MicrophoneMuted));
        OnPropertyChanged(nameof(MonitorMicrophone));
        OnPropertyChanged(nameof(MonitorEffects));
        OnPropertyChanged(nameof(MicrophoneVolume));
        OnPropertyChanged(nameof(EffectsVolume));
        OnPropertyChanged(nameof(ShareVolume));
        OnPropertyChanged(nameof(MonitorVolume));
        OnPropertyChanged(nameof(MicrophoneDeviceId));
        OnPropertyChanged(nameof(VirtualDeviceId));
        OnPropertyChanged(nameof(MonitorDeviceId));
        OnPropertyChanged(nameof(MaxPolyphony));
        OnPropertyChanged(nameof(BoardEnabled));
        OnPropertyChanged(nameof(BoardDisabled));
        OnPropertyChanged(nameof(StartWithWindows));
        OnPropertyChanged(nameof(CloseToTray));
        OnPropertyChanged(nameof(Locked));
        OnPropertyChanged(nameof(SelectedTheme));
    }

    /// <summary>换肤后让所有按键重新取一次主题里的“未激活”颜色。</summary>
    private void RefreshKeyTheme()
    {
        foreach (var profile in Configuration.Profiles)
        {
            foreach (var page in profile.Pages)
            {
                foreach (var key in page.Keys)
                {
                    key.RefreshTheme();
                }
            }
        }
    }

    private void ScheduleSave()
    {
        saveCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        saveCancellation = cancellation;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, cancellation.Token);
                await store.SaveAsync(Configuration);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                log.Error($"配置保存失败：{exception.Message}");
            }
        });
    }

    private void SchedulePageSync()
    {
        pageSyncCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        pageSyncCancellation = cancellation;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, cancellation.Token);
                RunOnUi(RequestPageSync);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                log.Warn($"界面同步失败：{exception.Message}");
            }
        });
    }

    /// <summary>合并页面同步请求：执行期间到来的多次请求只补一次最新同步，不积压过期页面。</summary>
    private void RequestPageSync()
    {
        lock (pageSyncGate)
        {
            if (shuttingDown) return;
            pageSyncQueued = true;
            if (pageSyncRunning) return;
            pageSyncRunning = true;
        }
        _ = RunPageSyncQueueAsync();
    }

    private async Task RunPageSyncQueueAsync()
    {
        try
        {
            while (true)
            {
                lock (pageSyncGate)
                {
                    if (!pageSyncQueued || shuttingDown)
                    {
                        pageSyncRunning = false;
                        return;
                    }
                    pageSyncQueued = false;
                }
                await SyncPageCoreAsync();
            }
        }
        catch (Exception exception)
        {
            lock (pageSyncGate)
            {
                pageSyncRunning = false;
            }
            log.Warn($"界面同步失败：{exception.Message}");
        }
    }

    private async Task SyncPageCoreAsync()
    {
        if (!serialLink.IsConnected || shuttingDown) return;
        try
        {
            var profile = ActiveProfile;
            var pageIndex = ActivePageIndex;
            await serialLink.SendPage(profile, pageIndex);
            foreach (var keyId in audioEngine.GetActiveKeyIds())
            {
                await serialLink.SendKeyState(keyId, true, false);
            }
            await serialLink.SendState(audioEngine.IsRunning, audioEngine.ActiveSoundCount, Locked);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
        {
            log.Warn($"配置同步中断：{exception.Message}");
        }
    }

    private void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private void RunOnUi(Func<Task> action)
    {
        async Task Invoke()
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                log.Error(exception.Message);
            }
        }
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) _ = Invoke();
        else dispatcher.BeginInvoke(async () => await Invoke());
    }

    public async Task ShutdownAsync()
    {
        lock (pageSyncGate)
        {
            shuttingDown = true;
            pageSyncQueued = false;
        }
        saveCancellation?.Cancel();
        pageSyncCancellation?.Cancel();
        shareStartCancellation?.Cancel();
        CancelAllWindowsPresses();
        audioEngine.Stop();
        serialLink.Dispose();
        await store.SaveAsync(Configuration);
    }
}
