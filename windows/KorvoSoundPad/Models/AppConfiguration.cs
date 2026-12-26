using KorvoSoundPad.Services;

namespace KorvoSoundPad.Models;

public sealed class AudioSettings
{
    public string MicrophoneDeviceId { get; set; } = "";
    public string VirtualDeviceId { get; set; } = "";
    public string MonitorDeviceId { get; set; } = "";
    public double MicrophoneVolume { get; set; } = 1.0;
    public double EffectsVolume { get; set; } = 0.9;
    public double MonitorVolume { get; set; } = 0.8;
    /// <summary>应用音频分享混入虚拟麦克风时的独立音量。</summary>
    public double ShareVolume { get; set; } = 0.8;
    public bool MicrophoneMuted { get; set; }
    public bool MonitorMicrophone { get; set; }
    public bool MonitorEffects { get; set; } = true;
}

public sealed class AppConfiguration
{
    public int Version { get; set; } = 1;
    public List<SoundProfile> Profiles { get; set; } = [new()];
    public string ActiveProfileId { get; set; } = "";
    public AudioSettings Audio { get; set; } = new();
    public string SerialPortName { get; set; } = "";
    /// <summary>开发板是可选的：关闭时程序不去搜索串口。</summary>
    public bool BoardEnabled { get; set; }
    public bool StartWithWindows { get; set; }
    public bool CloseToTray { get; set; } = true;
    public int MaxPolyphony { get; set; } = 4;
    public bool Locked { get; set; }
    /// <summary>帮助页是否已经自动打开过。</summary>
    public bool HelpSeen { get; set; }
    /// <summary>外观：system（跟随系统）、light、dark。</summary>
    public string Theme { get; set; } = "system";

    public void Normalize()
    {
        Profiles ??= [new SoundProfile()];
        Profiles.RemoveAll(profile => profile is null);
        if (Profiles.Count == 0)
        {
            Profiles.Add(new SoundProfile());
        }
        foreach (var profile in Profiles)
        {
            profile.Normalize();
        }
        if (Profiles.All(profile => profile.Id != ActiveProfileId))
        {
            ActiveProfileId = Profiles[0].Id;
        }
        Audio ??= new AudioSettings();
        MaxPolyphony = Math.Clamp(MaxPolyphony, 1, 16);
        Theme = ThemeService.Normalize(Theme);
    }
}
