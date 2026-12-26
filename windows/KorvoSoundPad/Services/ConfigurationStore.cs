using KorvoSoundPad.Models;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KorvoSoundPad.Services;

public sealed class ConfigurationStore
{
    private const int MaxConfigurationBytes = 4 * 1024 * 1024;
    private const int BufferSize = 81920;
    private readonly SemaphoreSlim saveLock = new(1, 1);

    public ConfigurationStore(string? instanceName = null)
    {
        DataDirectory = ResolveDataDirectory(instanceName);
        MediaDirectory = Path.Combine(DataDirectory, "Media");
        TestTonePath = Path.Combine(MediaDirectory, "test-tone.wav");
    }

    public string DataDirectory { get; }
    public string MediaDirectory { get; }
    public string TestTonePath { get; }

    /// <summary>默认放在当前用户的 AppData 里；设置 KORVOSOUNDPAD_DATA_DIR 可以换一个目录（便携使用、试用）。</summary>
    private static string ResolveDataDirectory(string? instanceName)
    {
        var overridePath = Environment.GetEnvironmentVariable("KORVOSOUNDPAD_DATA_DIR");
        var baseDirectory = string.IsNullOrWhiteSpace(overridePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KorvoSoundPad")
            : overridePath;
        if (string.IsNullOrWhiteSpace(instanceName)) return baseDirectory;

        var invalidChars = Path.GetInvalidFileNameChars();
        var safeName = new string(instanceName.Trim()
            .Select(character => Array.IndexOf(invalidChars, character) >= 0 ? '_' : character).ToArray())
            .TrimEnd('.', ' ');
        if (safeName.Length == 0) safeName = "instance";
        if (safeName.Length > 40) safeName = safeName[..40];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(instanceName)))[..16];
        return Path.Combine(baseDirectory, "Instances", $"{safeName}-{hash}");
    }

    private string ConfigurationPath => Path.Combine(DataDirectory, "configuration.json");

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<AppConfiguration> LoadAsync()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(MediaDirectory);
        try
        {
            if (File.Exists(ConfigurationPath))
            {
                var json = await ReadConfigurationTextAsync(ConfigurationPath);
                var loaded = JsonSerializer.Deserialize<AppConfiguration>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    MigrateBoardSetting(json, loaded);
                    return loaded;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            var backup = ConfigurationPath + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try
            {
                if (File.Exists(ConfigurationPath))
                {
                    File.Copy(ConfigurationPath, backup);
                }
            }
            catch (IOException)
            {
            }
        }

        var configuration = CreateDefault();
        await SaveAsync(configuration);
        return configuration;
    }

    public async Task SaveAsync(AppConfiguration configuration)
    {
        await saveLock.WaitAsync();
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(DataDirectory);
            temporary = Path.Combine(DataDirectory, $".configuration.{Guid.NewGuid():N}.tmp");
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, configuration, JsonOptions);
                await stream.FlushAsync();
            }
            File.Move(temporary, ConfigurationPath, true);
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
            saveLock.Release();
        }
    }

    public async Task<string> ImportMediaAsync(string sourcePath)
    {
        Directory.CreateDirectory(MediaDirectory);
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        var destination = Path.Combine(MediaDirectory, Guid.NewGuid().ToString("N") + extension);
        try
        {
            await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true))
            await using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            {
                if (source.CanSeek && source.Length > PcmSoundLoader.MaxInputBytes)
                {
                    throw new InvalidDataException($"导入文件不能超过 {PcmSoundLoader.MaxInputBytes / (1024 * 1024)} MB");
                }
                var buffer = new byte[BufferSize];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    if (read > PcmSoundLoader.MaxInputBytes - total)
                    {
                        throw new InvalidDataException($"导入文件不能超过 {PcmSoundLoader.MaxInputBytes / (1024 * 1024)} MB");
                    }
                    await target.WriteAsync(buffer, 0, read);
                    total += read;
                }
                await target.FlushAsync();
            }
            return destination;
        }
        catch
        {
            try
            {
                File.Delete(destination);
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    private static async Task<string> ReadConfigurationTextAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        if (stream.CanSeek && stream.Length > MaxConfigurationBytes)
        {
            throw new InvalidDataException("配置文件不能超过 4 MB");
        }
        using var memory = new MemoryStream();
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > MaxConfigurationBytes)
            {
                throw new InvalidDataException("配置文件不能超过 4 MB");
            }
            memory.Write(buffer, 0, read);
        }
        memory.Position = 0;
        using var reader = new StreamReader(memory);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 旧配置没有 BoardEnabled，开发板是默认自动连接的。升级后保留这个选择，
    /// 否则一直在用开发板的人升级后会突然连不上；新安装的默认不搜索。
    /// </summary>
    private static void MigrateBoardSetting(string json, AppConfiguration configuration)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (TryGetPropertyIgnoreCase(root, "BoardEnabled", out _)) return;
            if (TryGetPropertyIgnoreCase(root, "AutoConnect", out var autoConnect) && autoConnect.ValueKind == JsonValueKind.True)
            {
                configuration.BoardEnabled = true;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private AppConfiguration CreateDefault()
    {
        var configuration = new AppConfiguration();
        configuration.Normalize();
        var first = configuration.Profiles[0].Pages[0].Keys[0];
        first.Label = "A 测试音";
        first.AudioPath = TestTonePath;
        first.Disabled = false;
        first.Color = "#5F5D58";
        first.TextColor = "#FFFFFF";
        return configuration;
    }

    /// <summary>窗口出现之前先同步读一次外观偏好，免得开窗时闪一下别的颜色。</summary>
    public string ReadThemePreference()
    {
        try
        {
            if (!File.Exists(ConfigurationPath)) return ThemeService.System;
            using var document = JsonDocument.Parse(ReadConfigurationTextAsync(ConfigurationPath).GetAwaiter().GetResult());
            return TryGetPropertyIgnoreCase(document.RootElement, "Theme", out var theme) && theme.ValueKind == JsonValueKind.String
                ? ThemeService.Normalize(theme.GetString())
                : ThemeService.System;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            return ThemeService.System;
        }
    }
}
