using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.IO;

namespace KorvoSoundPad.Services;

public static class TestToneService
{
    public static void EnsureExists(string path)
    {
        if (File.Exists(path))
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tone = new TestToneSampleProvider();
        WaveFileWriter.CreateWaveFile16(path, tone);
    }

    private sealed class TestToneSampleProvider : ISampleProvider
    {
        private const int SampleRate = 48000;
        private const int Channels = 2;
        private readonly int totalFrames = SampleRate * 3 / 5;
        private int frame;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

        public int Read(float[] buffer, int offset, int count)
        {
            var framesToWrite = Math.Min(count / Channels, totalFrames - frame);
            for (var i = 0; i < framesToWrite; i++)
            {
                var position = (double)frame / SampleRate;
                var envelope = Math.Min(1.0, position / 0.015) * Math.Min(1.0, (0.6 - position) / 0.08);
                var frequency = position < 0.22 ? 660.0 : 880.0;
                var sample = (float)(Math.Sin(2 * Math.PI * frequency * position) * 0.28 * envelope);
                buffer[offset + i * 2] = sample;
                buffer[offset + i * 2 + 1] = sample;
                frame++;
            }
            return framesToWrite * Channels;
        }
    }
}
