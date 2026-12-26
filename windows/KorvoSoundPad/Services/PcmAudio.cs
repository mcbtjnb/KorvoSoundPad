using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.ExceptionServices;

namespace KorvoSoundPad.Services;

public sealed record PcmSound(float[] Samples, TimeSpan Duration);

public static class PcmSoundLoader
{
    internal const int MaxDurationSeconds = 600;
    internal const long MaxInputBytes = 512L * 1024 * 1024;
    internal const long MaxCacheBytes = 512L * 1024 * 1024;
    internal const int MaxConcurrentDecodes = 2;

    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int MaxOutputSamples = SampleRate * Channels * MaxDurationSeconds;
    private const int InitialCapacitySamples = SampleRate;
    private const int ReadBufferSamples = SampleRate;
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromSeconds(30);
    private const int MaxNegativeCacheEntries = 128;

    private static readonly SemaphoreSlim DecodeSlots = new(MaxConcurrentDecodes, MaxConcurrentDecodes);
    private static readonly object CacheSync = new();
    private static readonly Dictionary<string, LinkedListNode<CacheItem>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<CacheItem> CacheLru = new();
    private static readonly Dictionary<string, NegativeCacheItem> NegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private static long cacheBytes;

    public static Task<PcmSound> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("音频文件不存在，请重新导入", fullPath);
        }
        ValidateInputSize(info.Length);

        var key = CreateCacheKey(fullPath, info);
        if (TryGetCached(key, out var cached))
        {
            return Task.FromResult(cached);
        }
        if (TryGetNegative(key, out var failure))
        {
            Rethrow(failure);
        }
        return LoadCoreAsync(fullPath, cancellationToken);
    }

    private static async Task<PcmSound> LoadCoreAsync(string fullPath, CancellationToken cancellationToken)
    {
        await DecodeSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                throw new FileNotFoundException("音频文件不存在，请重新导入", fullPath);
            }
            ValidateInputSize(info.Length);

            var key = CreateCacheKey(fullPath, info);
            if (TryGetCached(key, out var cached))
            {
                return cached;
            }
            if (TryGetNegative(key, out var failure))
            {
                Rethrow(failure);
            }

            var length = info.Length;
            var lastWriteTicks = info.LastWriteTimeUtc.Ticks;
            try
            {
                var sound = await Task.Run(() => Decode(fullPath, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                AddToCacheIfCurrent(key, sound, fullPath, length, lastWriteTicks);
                return sound;
            }
            catch (Exception exception) when (exception is not OperationCanceledException
                                              and not OutOfMemoryException)
            {
                AddNegativeCacheIfCurrent(key, exception, fullPath, length, lastWriteTicks);
                throw;
            }
        }
        finally
        {
            DecodeSlots.Release();
        }
    }

    private static PcmSound Decode(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        WaveStream reader = Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase)
            ? new VorbisWaveReader(path)
            : new AudioFileReader(path);
        MediaFoundationResampler? resampler = null;
        try
        {
            var openedInfo = new FileInfo(path);
            if (openedInfo.Exists)
            {
                ValidateInputSize(openedInfo.Length);
            }

            var totalSeconds = reader.TotalTime.TotalSeconds;
            if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds > MaxDurationSeconds)
            {
                throw new InvalidDataException("单个音频不能超过 10 分钟");
            }
            var waveFormat = reader.WaveFormat;
            if (waveFormat.SampleRate <= 0 || waveFormat.Channels <= 0 || waveFormat.Channels > 32)
            {
                throw new InvalidDataException("音频格式无效");
            }

            IWaveProvider source = reader is ISampleProvider sampleReader
                ? sampleReader.ToWaveProvider()
                : reader;
            var targetFormat = AudioEngine.CreateTargetFormat();
            resampler = new MediaFoundationResampler(source, targetFormat) { ResamplerQuality = 50 };
            var samples = resampler.ToSampleProvider();
            var data = new float[InitialCapacitySamples];
            var count = 0;
            var buffer = new float[ReadBufferSamples];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = samples.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }
                if ((long)count + read > MaxOutputSamples)
                {
                    throw new InvalidDataException("单个音频不能超过 10 分钟");
                }
                if (count + read > data.Length)
                {
                    var nextCapacity = (int)Math.Min(MaxOutputSamples,
                        Math.Max((long)data.Length * 2, (long)count + read));
                    Array.Resize(ref data, nextCapacity);
                }
                Array.Copy(buffer, 0, data, count, read);
                count += read;
            }
            if (count < 2)
            {
                throw new InvalidDataException("音频中没有可播放的采样");
            }
            if (data.Length != count)
            {
                Array.Resize(ref data, count);
            }
            return new PcmSound(data, TimeSpan.FromSeconds(count / 2.0 / SampleRate));
        }
        finally
        {
            resampler?.Dispose();
            reader.Dispose();
        }
    }

    private static void ValidateInputSize(long length)
    {
        if (length <= 0)
        {
            throw new InvalidDataException("音频文件为空");
        }
        if (length > MaxInputBytes)
        {
            throw new InvalidDataException($"音频文件不能超过 {MaxInputBytes / (1024 * 1024)} MB");
        }
    }

    private static string CreateCacheKey(string fullPath, FileInfo info) =>
        fullPath + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;

    private static bool TryGetCached(string key, out PcmSound sound)
    {
        lock (CacheSync)
        {
            if (Cache.TryGetValue(key, out var node))
            {
                CacheLru.Remove(node);
                CacheLru.AddFirst(node);
                sound = node.Value.Sound;
                return true;
            }
        }
        sound = null!;
        return false;
    }

    private static void AddToCacheIfCurrent(string key, PcmSound sound, string fullPath, long length, long lastWriteTicks)
    {
        var sizeBytes = (long)sound.Samples.Length * sizeof(float);
        if (sizeBytes <= 0 || sizeBytes > MaxCacheBytes || !IsFileCurrent(fullPath, length, lastWriteTicks))
        {
            return;
        }
        lock (CacheSync)
        {
            if (Cache.TryGetValue(key, out var existing))
            {
                CacheLru.Remove(existing);
                cacheBytes -= existing.Value.SizeBytes;
                Cache.Remove(key);
            }
            while (CacheLru.Last is { } last && cacheBytes + sizeBytes > MaxCacheBytes)
            {
                CacheLru.RemoveLast();
                Cache.Remove(last.Value.Key);
                cacheBytes -= last.Value.SizeBytes;
            }
            if (cacheBytes + sizeBytes > MaxCacheBytes)
            {
                return;
            }
            var item = new CacheItem(key, sound, sizeBytes);
            Cache[key] = CacheLru.AddFirst(item);
            cacheBytes += sizeBytes;
        }
    }

    private static bool TryGetNegative(string key, out Exception failure)
    {
        lock (CacheSync)
        {
            if (NegativeCache.TryGetValue(key, out var item))
            {
                if (item.ExpiresUtcTicks > DateTime.UtcNow.Ticks)
                {
                    failure = item.Error;
                    return true;
                }
                NegativeCache.Remove(key);
            }
        }
        failure = null!;
        return false;
    }

    private static void AddNegativeCacheIfCurrent(string key, Exception error, string fullPath, long length, long lastWriteTicks)
    {
        if (!IsFileCurrent(fullPath, length, lastWriteTicks))
        {
            return;
        }
        var nowTicks = DateTime.UtcNow.Ticks;
        lock (CacheSync)
        {
            List<string>? expiredKeys = null;
            foreach (var pair in NegativeCache)
            {
                if (pair.Value.ExpiresUtcTicks <= nowTicks)
                {
                    expiredKeys ??= new List<string>();
                    expiredKeys.Add(pair.Key);
                }
            }
            if (expiredKeys is not null)
            {
                foreach (var expiredKey in expiredKeys)
                {
                    NegativeCache.Remove(expiredKey);
                }
            }
            while (NegativeCache.Count >= MaxNegativeCacheEntries)
            {
                string? oldestKey = null;
                var oldestExpiry = long.MaxValue;
                foreach (var pair in NegativeCache)
                {
                    if (pair.Value.ExpiresUtcTicks < oldestExpiry)
                    {
                        oldestExpiry = pair.Value.ExpiresUtcTicks;
                        oldestKey = pair.Key;
                    }
                }
                if (oldestKey is null)
                {
                    break;
                }
                NegativeCache.Remove(oldestKey);
            }
            NegativeCache[key] = new NegativeCacheItem(error, nowTicks + NegativeCacheTtl.Ticks);
        }
    }

    private static bool IsFileCurrent(string fullPath, long length, long lastWriteTicks)
    {
        var info = new FileInfo(fullPath);
        return info.Exists && info.Length == length && info.LastWriteTimeUtc.Ticks == lastWriteTicks;
    }

    [DoesNotReturn]
    private static void Rethrow(Exception exception) => ExceptionDispatchInfo.Capture(exception).Throw();

    private sealed record CacheItem(string Key, PcmSound Sound, long SizeBytes);

    private sealed record NegativeCacheItem(Exception Error, long ExpiresUtcTicks);
}

public sealed class PcmSampleProvider : ISampleProvider
{
    private readonly float[] samples;
    private long position;
    private int completed;

    public PcmSampleProvider(PcmSound sound, bool loop)
    {
        samples = sound.Samples;
        Loop = loop;
    }

    public bool Loop { get; }
    public long Position
    {
        get => Interlocked.Read(ref position);
        set => Interlocked.Exchange(ref position, Math.Clamp(value, 0, samples.Length));
    }
    public event Action? Completed;
    public WaveFormat WaveFormat => AudioEngine.CreateTargetFormat();

    public int Read(float[] buffer, int offset, int count)
    {
        var written = 0;
        while (written < count)
        {
            if (position >= samples.Length)
            {
                if (!Loop)
                {
                    if (Interlocked.Exchange(ref completed, 1) == 0)
                    {
                        Completed?.Invoke();
                    }
                    break;
                }
                position = 0;
            }
            var available = samples.Length - (int)position;
            var toCopy = (int)Math.Min(count - written, available);
            Array.Copy(samples, position, buffer, offset + written, toCopy);
            position += toCopy;
            written += toCopy;
        }
        return written;
    }
}

public sealed class ChannelToStereoSampleProvider : ISampleProvider
{
    private readonly ISampleProvider source;
    private readonly int sourceChannels;

    public ChannelToStereoSampleProvider(ISampleProvider source)
    {
        this.source = source;
        sourceChannels = source.WaveFormat.Channels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        var frames = count / 2;
        var sourceBuffer = new float[frames * sourceChannels];
        var read = source.Read(sourceBuffer, 0, sourceBuffer.Length);
        var framesRead = read / sourceChannels;
        for (var frame = 0; frame < framesRead; frame++)
        {
            var index = frame * sourceChannels;
            var left = sourceChannels == 1 ? sourceBuffer[index] : sourceBuffer[index];
            var right = sourceChannels == 1 ? sourceBuffer[index] : sourceBuffer[index + 1];
            buffer[offset + frame * 2] = left;
            buffer[offset + frame * 2 + 1] = right;
        }
        return framesRead * 2;
    }
}

public sealed class MeteringSampleProvider : ISampleProvider
{
    private readonly ISampleProvider source;

    public MeteringSampleProvider(ISampleProvider source)
    {
        this.source = source;
    }

    public event Action<double>? PeakChanged;
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var peak = 0.0;
        for (var i = 0; i < read; i++)
        {
            peak = Math.Max(peak, Math.Abs(buffer[offset + i]));
        }
        PeakChanged?.Invoke(Math.Min(1.0, peak));
        return read;
    }
}
