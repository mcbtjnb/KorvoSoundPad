using KorvoSoundPad.Services;
using KorvoSoundPad.ViewModels;
using System.Drawing;
using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;

namespace KorvoSoundPad;

public partial class App : System.Windows.Application
{
    private Mutex? singleInstance;
    private MainViewModel? viewModel;
    private MainWindow? mainWindow;
    private Forms.NotifyIcon? trayIcon;
    private Forms.ToolStripMenuItem? trayEngineStatusItem;
    private Forms.ToolStripMenuItem? trayShareStatusItem;
    private Forms.ToolStripMenuItem? trayStopEngineItem;
    private Forms.ToolStripMenuItem? trayStopShareItem;
    private bool exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            // 默认只允许开一个；带 --instance=名字 可以另开一个互不干扰的副本。
            var instance = e.Args.FirstOrDefault(argument => argument.StartsWith("--instance=", StringComparison.OrdinalIgnoreCase))?[10..];
            singleInstance = new Mutex(true, @"Local\KorvoSoundPad.SingleInstance" +
                (string.IsNullOrWhiteSpace(instance) ? "" : "." + instance), out var createdNew);
            if (!createdNew)
            {
                singleInstance.Dispose();
                singleInstance = null;
                Shutdown();
                return;
            }

            var configurationStore = new ConfigurationStore(instance);
            ThemeService.Apply(configurationStore.ReadThemePreference());

            viewModel = new MainViewModel(configurationStore);
            mainWindow = new MainWindow { DataContext = viewModel };
            MainWindow = mainWindow;
            mainWindow.Closing += OnMainWindowClosing;
            CreateTrayIcon();
            if (!e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase))
            {
                mainWindow.Show();
            }

            await viewModel.InitializeAsync();
        }
        catch (Exception exception)
        {
            MessageBox.Show($"程序初始化失败：{exception.Message}", "Korvo SoundPad",
                MessageBoxButton.OK, MessageBoxImage.Error);
            await ExitApplication();
        }
    }

    private void CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        trayEngineStatusItem = new Forms.ToolStripMenuItem { Enabled = false };
        trayShareStatusItem = new Forms.ToolStripMenuItem { Enabled = false };
        menu.Items.Add(trayEngineStatusItem);
        menu.Items.Add(trayShareStatusItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("显示主窗口", null, (_, _) => ShowMainWindow());
        menu.Items.Add("打开音频分享", null, (_, _) =>
        {
            ShowMainWindow();
            if (viewModel is not null) viewModel.SelectedTabIndex = MainViewModel.ShareTab;
        });
        menu.Items.Add("停止所有音效", null, async (_, _) =>
        {
            if (viewModel is not null) await viewModel.StopAllCommand.ExecuteAsync(null);
        });
        trayStopEngineItem = new Forms.ToolStripMenuItem("停止音频引擎", null,
            (_, _) => viewModel?.StopAudioEngine());
        trayStopShareItem = new Forms.ToolStripMenuItem("停止分享", null,
            (_, _) => viewModel?.StopSharingCommand.Execute(null));
        menu.Items.Add(trayStopEngineItem);
        menu.Items.Add(trayStopShareItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, async (_, _) => await ExitApplication());
        menu.Opening += (_, _) => UpdateTrayStatus();

        var executable = Environment.ProcessPath;
        trayIcon = new Forms.NotifyIcon
        {
            Text = "Korvo SoundPad",
            Icon = executable is not null ? System.Drawing.Icon.ExtractAssociatedIcon(executable) : SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        trayIcon.DoubleClick += (_, _) => ShowMainWindow();
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        UpdateTrayStatus();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsAudioRunning) or
            nameof(MainViewModel.IsApplicationSharing) or nameof(MainViewModel.ShareStatus))
        {
            UpdateTrayStatus();
        }
    }

    private void UpdateTrayStatus()
    {
        if (viewModel is null || trayIcon is null) return;
        var engineText = viewModel.IsAudioRunning ? "运行中" : "已停止";
        var activeShareCount = viewModel.ShareApplications.Count(item => item.IsSharing);
        var shareText = viewModel.IsApplicationSharing
            ? activeShareCount > 0 ? $"分享 {activeShareCount} 个应用" : "正在启动分享"
            : "未分享";
        trayIcon.Text = $"Korvo SoundPad｜引擎：{engineText}｜{shareText}";
        if (trayEngineStatusItem is not null) trayEngineStatusItem.Text = $"音频引擎：{engineText}";
        if (trayShareStatusItem is not null) trayShareStatusItem.Text = $"应用分享：{shareText}";
        if (trayStopEngineItem is not null) trayStopEngineItem.Enabled = viewModel.IsAudioRunning;
        if (trayStopShareItem is not null) trayStopShareItem.Enabled = viewModel.CanStopSharing;
    }

    private async void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (exiting) return;
        e.Cancel = true;
        if (viewModel?.CloseToTray == true)
        {
            mainWindow?.Hide();
        }
        else
        {
            await ExitApplication();
        }
    }

    public void ShowMainWindow()
    {
        if (mainWindow is null) return;
        mainWindow.Show();
        mainWindow.WindowState = WindowState.Normal;
        mainWindow.Activate();
    }

    private async Task ExitApplication()
    {
        if (exiting) return;
        exiting = true;
        if (trayIcon is not null) trayIcon.Visible = false;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
        try
        {
            if (viewModel is not null) await viewModel.ShutdownAsync();
        }
        catch (Exception exception)
        {
            viewModel?.Log.Error($"退出时保存或清理失败：{exception.Message}");
            MessageBox.Show($"配置可能未保存：{exception.Message}\n程序仍将正常退出。", "Korvo SoundPad",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            trayIcon?.Dispose();
            trayIcon = null;
            singleInstance?.Dispose();
            singleInstance = null;
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        trayIcon?.Dispose();
        singleInstance?.Dispose();
        base.OnExit(e);
    }
}
