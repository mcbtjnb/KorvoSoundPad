using CommunityToolkit.Mvvm.ComponentModel;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace KorvoSoundPad.Models;

public enum TriggerMode
{
    [Description("单击播放一次")]
    PlayOnce,
    [Description("按住播放，松开停止")]
    HoldToPlay,
    [Description("单击开始，再按停止")]
    Toggle,
    [Description("按住循环，松开停止")]
    HoldToLoop,
    [Description("单击循环，再按停止")]
    ToggleLoop
}

public enum RetriggerMode
{
    [Description("重新从头播放")]
    Restart,
    [Description("忽略本次触发")]
    Ignore,
    [Description("停止当前音频")]
    Stop,
    [Description("叠加播放")]
    Overlap
}

public partial class SoundKey : ObservableObject
{
    [ObservableProperty] private string id = Guid.NewGuid().ToString("N");
    [ObservableProperty] private string label = "未配置";
    [ObservableProperty] private string audioPath = "";
    [ObservableProperty] private string imagePath = "";
    [ObservableProperty] private string color = "#5F5D58";
    [ObservableProperty] private string textColor = "#FFFFFF";
    [ObservableProperty] private TriggerMode triggerMode = TriggerMode.PlayOnce;
    [ObservableProperty] private RetriggerMode retriggerMode = RetriggerMode.Restart;
    [ObservableProperty] private bool allowOverlapWithOthers = true;
    [ObservableProperty] private double volume = 0.8;
    [ObservableProperty] private int longPressMs;
    [ObservableProperty] private bool requireConfirmation;
    [ObservableProperty] private bool disabled = true;

    /// <summary>引擎报告的播放状态，只用于界面显示，不写进配置。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool isPlaying;

    /// <summary>在按键列表里是否被选中，只用于界面显示。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool isSelected;

    /// <summary>已按下一次、正在等 2 秒内的第二次确认，只用于界面显示。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool isAwaitingConfirmation;

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(AudioPath);

    /// <summary>没有音频或被禁用的按键，在界面上显示成未激活的样子。</summary>
    [JsonIgnore]
    public bool IsInactive => Disabled || !IsConfigured;

    partial void OnAudioPathChanged(string value) => NotifyState();

    partial void OnDisabledChanged(bool value) => NotifyState();

    /// <summary>换肤后让界面上所有跟着主题走的颜色重新取值。</summary>
    public void RefreshTheme() => OnPropertyChanged(nameof(IsInactive));

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsConfigured));
        OnPropertyChanged(nameof(IsInactive));
    }
}
