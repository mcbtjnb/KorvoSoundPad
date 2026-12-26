using Microsoft.Win32;
using System.Windows;

namespace KorvoSoundPad.Services;

/// <summary>
/// 换调色板。控件样式只有一套（Theme.xaml），颜色放在 Themes/Light.xaml 和 Themes/Dark.xaml 里。
/// 运行时把 Application 资源里的调色板字典整个换掉，所有用 DynamicResource 引用的地方就跟着变。
/// </summary>
public static class ThemeService
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    /// <summary>当前是不是深色。界面和标题栏都读这个值。</summary>
    public static bool IsDark { get; private set; } = true;

    /// <summary>主题实际换掉时触发，参数是“是不是深色”。</summary>
    public static event Action<bool>? Changed;

    public static string Normalize(string? preference) => preference switch
    {
        Light => Light,
        Dark => Dark,
        _ => System
    };

    public static void Apply(string? preference)
    {
        var dark = Normalize(preference) switch
        {
            Light => false,
            Dark => true,
            _ => SystemPrefersDark()
        };

        var application = Application.Current;
        if (application is null) return;

        var merged = application.Resources.MergedDictionaries;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute)
        };

        var index = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString;
            if (source is not null && source.Contains("themes/", StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        if (index >= 0)
        {
            merged[index] = palette;
        }
        else
        {
            merged.Insert(0, palette);
        }

        IsDark = dark;
        Changed?.Invoke(dark);
    }

    /// <summary>读 Windows 自己的“应用使用浅色模式”设置。读不到时按深色处理。</summary>
    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception exception) when (exception is global::System.IO.IOException or UnauthorizedAccessException
                                              or global::System.Security.SecurityException)
        {
            return true;
        }
    }
}
