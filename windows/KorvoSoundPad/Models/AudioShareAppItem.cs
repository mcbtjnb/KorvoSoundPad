using CommunityToolkit.Mvvm.ComponentModel;

namespace KorvoSoundPad.Models;

public sealed record AudioShareAppInfo(int ProcessId, string Name, string ProcessName, bool IsPlaying);

/// <summary>音频分享控制台里的一个应用；进程信息和勾选状态只用于界面。</summary>
public partial class AudioShareAppItem : ObservableObject
{
    private readonly Action? selectionChanged;

    public AudioShareAppItem(AudioShareAppInfo info, Action? selectionChanged = null)
    {
        ProcessId = info.ProcessId;
        Name = info.Name;
        ProcessName = info.ProcessName;
        IsPlaying = info.IsPlaying;
        this.selectionChanged = selectionChanged;
    }

    public int ProcessId { get; }
    public string Name { get; }
    public string ProcessName { get; }
    public bool IsPlaying { get; }
    public string Subtitle => $"{ProcessName} · PID {ProcessId}";
    public string StatusText => IsSharing ? "正在分享" : IsPlaying ? "正在播放" : "有音频会话";

    [ObservableProperty] private bool isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool isSharing;

    partial void OnIsSelectedChanged(bool value) => selectionChanged?.Invoke();
}
