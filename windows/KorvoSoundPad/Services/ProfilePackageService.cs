using KorvoSoundPad.Models;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace KorvoSoundPad.Services;

public static class ProfilePackageService
{
    private const int MaxProfileJsonBytes = 4 * 1024 * 1024;
    private const int MaxMediaEntries = 512;
    private const long MaxSingleMediaBytes = 128L * 1024 * 1024;
    private const long MaxTotalMediaBytes = 512L * 1024 * 1024;

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".flac", ".ogg", ".aac", ".m4a", ".wma", ".aif", ".aiff"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif"
    };

    public static Task ExportAsync(SoundProfile profile, string destinationPath) => Task.Run(() =>
    {
        var clone = JsonSerializer.Deserialize<SoundProfile>(
            JsonSerializer.Serialize(profile, ConfigurationStore.JsonOptions), ConfigurationStore.JsonOptions)
            ?? throw new InvalidDataException("无法序列化方案");
        clone.Normalize();
        using var stream = File.Create(destinationPath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in clone.Pages.SelectMany(page => page.Keys))
        {
            key.AudioPath = AddMedia(archive, key.AudioPath, usedNames);
            key.ImagePath = AddMedia(archive, key.ImagePath, usedNames);
        }
        var entry = archive.CreateEntry("profile.json");
        using var writer = new StreamWriter(entry.Open());
        writer.Write(JsonSerializer.Serialize(clone, ConfigurationStore.JsonOptions));
    });

    public static Task<SoundProfile> ImportAsync(string packagePath, string mediaDirectory) => Task.Run(async () =>
    {
        using var stream = File.OpenRead(packagePath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        var entriesByPath = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            if (!entriesByPath.TryAdd(normalized, entry))
            {
                throw new InvalidDataException("方案包包含重复路径");
            }
        }

        var profileEntry = entriesByPath.TryGetValue("profile.json", out var rootProfileEntry)
            ? rootProfileEntry
            : throw new InvalidDataException("方案包缺少 profile.json");
        var profileJson = ReadProfileJson(profileEntry);
        var profile = JsonSerializer.Deserialize<SoundProfile>(profileJson, ConfigurationStore.JsonOptions)
            ?? throw new InvalidDataException("方案包内容无效");
        profile.Normalize();

        var mediaEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var fullName = entry.FullName.Replace('\\', '/');
            if (fullName.StartsWith("media/", StringComparison.OrdinalIgnoreCase) && entry.Name.Length > 0)
            {
                mediaEntries[fullName] = entry;
            }
        }
        if (mediaEntries.Count > MaxMediaEntries)
        {
            throw new InvalidDataException("方案包媒体文件数量过多");
        }

        var audioPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var imagePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in profile.Pages.SelectMany(page => page.Keys))
        {
            if (!string.IsNullOrWhiteSpace(key.AudioPath)) audioPaths.Add(key.AudioPath);
            if (!string.IsNullOrWhiteSpace(key.ImagePath)) imagePaths.Add(key.ImagePath);
        }

        var referenced = new List<(string Path, ZipArchiveEntry Entry, string Extension, bool NeedsAudio, bool NeedsImage)>();
        var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in audioPaths.Concat(imagePaths))
        {
            var key = NormalizeMediaPath(path);
            if (key is null || !mediaEntries.TryGetValue(key, out var entry) || !referencedPaths.Add(key))
            {
                continue;
            }
            var extension = Path.GetExtension(entry.Name).ToLowerInvariant();
            var needsAudio = audioPaths.Contains(path);
            var needsImage = imagePaths.Contains(path);
            if ((needsAudio && !AudioExtensions.Contains(extension)) ||
                (needsImage && !ImageExtensions.Contains(extension)))
            {
                throw new InvalidDataException("方案包包含不支持的媒体类型");
            }
            referenced.Add((key, entry, extension, needsAudio, needsImage));
        }

        Directory.CreateDirectory(mediaDirectory);
        var stagingDirectory = Path.Combine(mediaDirectory, ".import-" + Guid.NewGuid().ToString("N"));
        var mediaMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var committedFiles = new List<string>();
        try
        {
            Directory.CreateDirectory(stagingDirectory);
            long totalBytes = 0;
            var stagedFiles = new List<(string StagedPath, string DestinationPath, string MapKey, bool NeedsAudio, bool NeedsImage)>();
            foreach (var item in referenced)
            {
                var stagedPath = Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N") + item.Extension);
                totalBytes = ExtractEntry(item.Entry, stagedPath, totalBytes);
                var destinationPath = Path.Combine(mediaDirectory, Guid.NewGuid().ToString("N") + item.Extension);
                stagedFiles.Add((stagedPath, destinationPath, item.Path, item.NeedsAudio, item.NeedsImage));
            }

            foreach (var staged in stagedFiles)
            {
                if (staged.NeedsAudio)
                {
                    await PcmSoundLoader.LoadAsync(staged.StagedPath);
                }
                if (staged.NeedsImage)
                {
                    ImageConverter.ValidateImage(staged.StagedPath);
                }
            }

            foreach (var staged in stagedFiles)
            {
                File.Move(staged.StagedPath, staged.DestinationPath, false);
                committedFiles.Add(staged.DestinationPath);
                mediaMap[staged.MapKey] = staged.DestinationPath;
            }

            profile.Id = Guid.NewGuid().ToString("N");
            foreach (var page in profile.Pages)
            {
                page.Id = Guid.NewGuid().ToString("N");
                foreach (var key in page.Keys)
                {
                    key.Id = Guid.NewGuid().ToString("N");
                    key.AudioPath = MapMedia(mediaMap, key.AudioPath);
                    key.ImagePath = MapMedia(mediaMap, key.ImagePath);
                }
            }
            return profile;
        }
        catch
        {
            foreach (var committed in committedFiles)
            {
                TryDeleteFile(committed);
            }
            TryDeleteDirectory(stagingDirectory);
            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
        }
    });

    private static string ReadProfileJson(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxProfileJsonBytes)
        {
            throw new InvalidDataException("方案配置过大");
        }
        using var input = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > MaxProfileJsonBytes)
            {
                throw new InvalidDataException("方案配置过大");
            }
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        using var reader = new StreamReader(buffer);
        return reader.ReadToEnd();
    }

    private static long ExtractEntry(ZipArchiveEntry entry, string destination, long currentTotal)
    {
        if (entry.Length > MaxSingleMediaBytes)
        {
            throw new InvalidDataException("方案包中的媒体文件过大");
        }
        if (entry.Length > MaxTotalMediaBytes - currentTotal)
        {
            throw new InvalidDataException("方案包媒体总大小超限");
        }

        using var input = entry.Open();
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long written = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (written + read > MaxSingleMediaBytes || currentTotal + written + read > MaxTotalMediaBytes)
            {
                throw new InvalidDataException("方案包媒体解压大小超限");
            }
            output.Write(buffer, 0, read);
            written += read;
        }
        return currentTotal + written;
    }

    private static string? NormalizeMediaPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (!normalized.StartsWith("media/", StringComparison.OrdinalIgnoreCase) ||
            normalized.IndexOf("..", StringComparison.Ordinal) >= 0)
        {
            return null;
        }
        return normalized;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string AddMedia(ZipArchive archive, string sourcePath, HashSet<string> usedNames)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return "";
        }
        string name;
        do
        {
            name = "media/" + Guid.NewGuid().ToString("N") + Path.GetExtension(sourcePath).ToLowerInvariant();
        } while (!usedNames.Add(name));
        archive.CreateEntryFromFile(sourcePath, name, CompressionLevel.Optimal);
        return name;
    }

    private static string MapMedia(IReadOnlyDictionary<string, string> mediaMap, string path) =>
        mediaMap.TryGetValue(NormalizeMediaPath(path ?? "") ?? "", out var mapped) ? mapped : "";
}
