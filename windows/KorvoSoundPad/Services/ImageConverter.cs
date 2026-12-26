using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KorvoSoundPad.Services;

public static class ImageConverter
{
    public const int Width = 48;
    public const int Height = 48;
    public const int MaxInputBytes = 32 * 1024 * 1024;
    public const int MaxSourceDimension = 16384;
    public const long MaxSourcePixels = 50_000_000L;
    public const int ThumbnailDecodeSize = 256;

    public static string ToRgb565Base64(string path, string backgroundHex)
    {
        var bitmap = LoadThumbnail(path);

        var scale = Math.Min((double)Width / bitmap.PixelWidth, (double)Height / bitmap.PixelHeight);
        var width = bitmap.PixelWidth * scale;
        var height = bitmap.PixelHeight * scale;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Width, Height));
            context.DrawImage(bitmap, new Rect((Width - width) / 2, (Height - height) / 2, width, height));
        }

        var rendered = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var converted = new FormatConvertedBitmap(rendered, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[Width * Height * 4];
        converted.CopyPixels(pixels, Width * 4, 0);

        var background = ParseColor(backgroundHex);
        var output = new byte[Width * Height * 2];
        for (var i = 0; i < Width * Height; i++)
        {
            var alpha = pixels[i * 4 + 3] / 255.0;
            var blue = (byte)Math.Round(pixels[i * 4] * alpha + (background & 0xFF) * (1 - alpha));
            var green = (byte)Math.Round(pixels[i * 4 + 1] * alpha + ((background >> 8) & 0xFF) * (1 - alpha));
            var red = (byte)Math.Round(pixels[i * 4 + 2] * alpha + ((background >> 16) & 0xFF) * (1 - alpha));
            var value = (ushort)(((red >> 3) << 11) | ((green >> 2) << 5) | (blue >> 3));
            output[i * 2] = (byte)value;
            output[i * 2 + 1] = (byte)(value >> 8);
        }
        return Convert.ToBase64String(output);
    }

    public static BitmapImage LoadThumbnail(string path, int decodePixelSize = ThumbnailDecodeSize)
    {
        var fullPath = Path.GetFullPath(path);
        try
        {
            using var stream = OpenBoundedStream(fullPath);
            return DecodeThumbnail(stream, decodePixelSize);
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception exception) when (exception is FormatException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            throw new NotSupportedException("图片格式无效或不受支持", exception);
        }
    }

    public static int ParseColor(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0x26364A;
        }
        value = value.Trim().TrimStart('#');
        if (value.Length == 6 && int.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return rgb;
        }
        return 0x26364A;
    }

    public static void ValidateImage(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("图片文件不存在", path);
        }
        using var stream = OpenBoundedStream(Path.GetFullPath(path));
        var bitmap = DecodeThumbnail(stream, ThumbnailDecodeSize);
        if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
        {
            throw new NotSupportedException("图片没有可解码的内容");
        }
    }

    private static FileStream OpenBoundedStream(string fullPath)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException)
        {
            throw new FileNotFoundException("图片文件不存在", fullPath);
        }
        if (stream.Length <= 0 || stream.Length > MaxInputBytes)
        {
            stream.Dispose();
            throw new NotSupportedException($"图片文件不能超过 {MaxInputBytes / (1024 * 1024)} MB");
        }
        return stream;
    }

    private static BitmapImage DecodeThumbnail(Stream stream, int decodePixelSize)
    {
        var boundedSize = Math.Clamp(decodePixelSize, 1, ThumbnailDecodeSize);
        var (sourceWidth, sourceHeight) = ValidateHeader(stream);
        stream.Position = 0;
        var longEdge = Math.Min(boundedSize, Math.Max(sourceWidth, sourceHeight));

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (sourceWidth >= sourceHeight)
        {
            bitmap.DecodePixelWidth = longEdge;
        }
        else
        {
            bitmap.DecodePixelHeight = longEdge;
        }
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();

        if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0 ||
            bitmap.PixelWidth > boundedSize || bitmap.PixelHeight > boundedSize)
        {
            throw new NotSupportedException("图片缩略图解码尺寸无效");
        }
        return bitmap;
    }

    private static (int Width, int Height) ValidateHeader(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        if (decoder.Frames.Count == 0)
        {
            throw new NotSupportedException("图片没有可用帧");
        }
        var frame = decoder.Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || width > MaxSourceDimension || height > MaxSourceDimension ||
            (long)width * height > MaxSourcePixels)
        {
            throw new NotSupportedException("图片尺寸过大或无效");
        }
        return (width, height);
    }
}
