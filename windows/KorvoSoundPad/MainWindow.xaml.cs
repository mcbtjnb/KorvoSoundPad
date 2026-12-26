using KorvoSoundPad.Models;
using KorvoSoundPad.Services;
using KorvoSoundPad.ViewModels;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Button = System.Windows.Controls.Button;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace KorvoSoundPad;

public partial class MainWindow : System.Windows.Window
{
    // Windows 11 的窗口边框默认是浅色的；告诉系统用哪种颜色画，标题栏才会和界面一致。
    private const int DwmwaUseImmersiveDarkMode = 20;
    private readonly Dictionary<Button, SoundKey> mousePresses = [];
    private readonly Dictionary<int, (Button Button, SoundKey Key)> touchPresses = [];

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
        ThemeService.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeService.Changed -= OnThemeChanged;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void OnSourceInitialized(object? sender, EventArgs e) => ApplyTitleBar(ThemeService.IsDark);

    private void OnThemeChanged(bool dark) => ApplyTitleBar(dark);

    private void OnKeyPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!TryGetPressKey(sender, out var button, out var key)) return;
        if (!mousePresses.TryAdd(button, key)) return;
        button.CaptureMouse();
        e.Handled = true;
        PressKey(key);
    }

    private void OnKeyPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button || !mousePresses.Remove(button, out var key)) return;
        if (button.IsMouseCaptured) button.ReleaseMouseCapture();
        e.Handled = true;
        ReleaseKey(key);
    }

    private void OnKeyLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is Button button && mousePresses.Remove(button, out var key))
        {
            ReleaseKey(key);
        }
    }

    private void OnKeyPreviewTouchDown(object sender, TouchEventArgs e)
    {
        if (!TryGetPressKey(sender, out var button, out var key)) return;
        if (!touchPresses.TryAdd(e.TouchDevice.Id, (button, key))) return;
        button.CaptureTouch(e.TouchDevice);
        e.Handled = true;
        PressKey(key);
    }

    private void OnKeyPreviewTouchUp(object sender, TouchEventArgs e)
    {
        if (!touchPresses.Remove(e.TouchDevice.Id, out var press)) return;
        press.Button.ReleaseTouchCapture(e.TouchDevice);
        e.Handled = true;
        ReleaseKey(press.Key);
    }

    private void OnKeyLostTouchCapture(object sender, TouchEventArgs e)
    {
        if (touchPresses.Remove(e.TouchDevice.Id, out var press))
        {
            ReleaseKey(press.Key);
        }
    }

    private bool TryGetPressKey(object sender, out Button button, out SoundKey key)
    {
        button = (Button)sender;
        var found = GetKey(button);
        key = found!;
        return found is not null && (found.TriggerMode is TriggerMode.HoldToPlay or TriggerMode.HoldToLoop ||
                                     found.LongPressMs > 0);
    }

    private SoundKey? GetKey(Button button) =>
        button.DataContext as SoundKey ?? (DataContext as MainViewModel)?.SelectedKey;

    private void PressKey(SoundKey key)
    {
        if (DataContext is MainViewModel viewModel) _ = viewModel.PressKeyCommand.ExecuteAsync(key);
    }

    private void ReleaseKey(SoundKey key)
    {
        if (DataContext is MainViewModel viewModel) _ = viewModel.ReleaseKeyCommand.ExecuteAsync(key);
    }

    private void ApplyTitleBar(bool dark)
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var value = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // 旧系统不支持这个属性，标题栏保持系统默认，不影响使用。
        }
    }
}
