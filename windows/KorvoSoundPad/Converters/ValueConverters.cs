using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KorvoSoundPad.Converters;

public sealed class EnumDescriptionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Enum enumValue)
        {
            return value?.ToString() ?? "";
        }
        return enumValue.GetType().GetField(enumValue.ToString())?.GetCustomAttribute<DescriptionAttribute>()?.Description
            ?? enumValue.ToString();
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class HexColorConverter : IValueConverter
{
    public static readonly Color Fallback = Color.FromRgb(0x77, 0x74, 0x6E);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new SolidColorBrush(Parse(value?.ToString()));

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public static Color Parse(string? value)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(value) ? "#77746E" : value);
        }
        catch (FormatException)
        {
            return Fallback;
        }
    }
}

/// <summary>
/// 按键底色：没配置音频的按键用当前主题的中性底，已配置的用用户颜色。
/// values[0] 是颜色文本，values[1] 是 IsInactive。
/// 未激活的颜色从主题资源里取，所以换肤后要重新转换一次（见 SoundKey.RefreshTheme）。
/// </summary>
public sealed class KeyBrushConverter : IMultiValueConverter
{
    private static readonly SolidColorBrush FallbackInactive = new(Color.FromRgb(0xF0, 0xEF, 0xEC));
    private static readonly SolidColorBrush FallbackInactiveText = new(Color.FromRgb(0x77, 0x74, 0x6E));

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var text = parameter is "text";
        var inactive = values.Length > 1 && values[1] is true;
        if (inactive)
        {
            return ThemeBrush(text ? "KeyInactiveInkBrush" : "KeyInactiveBrush",
                text ? FallbackInactiveText : FallbackInactive);
        }
        return new SolidColorBrush(HexColorConverter.Parse(values[0]?.ToString()));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static System.Windows.Media.Brush ThemeBrush(string key, System.Windows.Media.Brush fallback) =>
        Application.Current?.TryFindResource(key) as System.Windows.Media.Brush ?? fallback;
}

/// <summary>布尔值转可见性。parameter 传 invert 时反向。</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ^ parameter is "invert" ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Visible ^ parameter is "invert";
}

/// <summary>把图片路径转成受限尺寸的缩略图；文件不存在或解码失败时返回 null。</summary>
public sealed class ImagePathConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var path = value as string;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        try
        {
            return ImageConverter.LoadThumbnail(path);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or NotSupportedException
            or ArgumentException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>路径在界面上只显示文件名，完整路径放在提示里。</summary>
public sealed class FileNameConverter : IValueConverter{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var path = value as string;
        if (string.IsNullOrWhiteSpace(path))
        {
            return "还没有导入";
        }
        var name = Path.GetFileName(path);
        return File.Exists(path) ? name : name + "（文件不存在）";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>图片路径有值时才显示图片。</summary>
public sealed class FileVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// 滑块左侧已滑过部分的宽度。拇指宽 14，中心落在 7 + 比例 × (总宽 − 14)，
/// 填充从轨道最左端开始，一直填到拇指中心，这样两端不会露出空轨。
/// values 依次为 Value、Minimum、Maximum、ActualWidth。
/// </summary>
public sealed class SliderFillConverter : IMultiValueConverter
{
    private const double ThumbWidth = 14;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 4 || values[0] is not double value || values[1] is not double minimum ||
            values[2] is not double maximum || values[3] is not double width)
        {
            return 0d;
        }
        var range = maximum - minimum;
        var ratio = range <= 0 ? 0 : Math.Clamp((value - minimum) / range, 0, 1);
        return Math.Max(0, ThumbWidth / 2 + ratio * (width - ThumbWidth));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
