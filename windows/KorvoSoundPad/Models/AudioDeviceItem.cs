using NAudio.CoreAudioApi;

namespace KorvoSoundPad.Models;

public sealed record AudioDeviceItem(string Id, string Name, DataFlow Flow)
{
    public override string ToString() => Name;
}

public sealed record LogEntry(DateTime Time, string Level, string Message)
{
    public string Display => $"{Time:HH:mm:ss}  [{Level}]  {Message}";
}
