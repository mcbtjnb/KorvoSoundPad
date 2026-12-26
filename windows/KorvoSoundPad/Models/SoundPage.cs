using CommunityToolkit.Mvvm.ComponentModel;

namespace KorvoSoundPad.Models;

public partial class SoundPage : ObservableObject
{
    public const int SlotCount = 15;

    [ObservableProperty] private string id = Guid.NewGuid().ToString("N");
    [ObservableProperty] private string name = "主页面";
    [ObservableProperty] private List<SoundKey> keys = [];

    public void EnsureSlots()
    {
        Keys ??= [];
        Keys.RemoveAll(key => key is null);
        while (Keys.Count < SlotCount)
        {
            Keys.Add(new SoundKey { Label = $"未配置 {Keys.Count + 1:00}" });
        }
        if (Keys.Count > SlotCount)
        {
            Keys = Keys.Take(SlotCount).ToList();
        }
    }
}
