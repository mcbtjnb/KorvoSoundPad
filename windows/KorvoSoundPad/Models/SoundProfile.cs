using CommunityToolkit.Mvvm.ComponentModel;

namespace KorvoSoundPad.Models;

public partial class SoundProfile : ObservableObject
{
    [ObservableProperty] private string id = Guid.NewGuid().ToString("N");
    [ObservableProperty] private string name = "默认方案";
    [ObservableProperty] private List<SoundPage> pages = [new()];

    public void Normalize()
    {
        Pages ??= [new SoundPage()];
        Pages.RemoveAll(page => page is null);
        if (Pages.Count == 0)
        {
            Pages.Add(new SoundPage());
        }
        foreach (var page in Pages)
        {
            page.EnsureSlots();
        }
    }
}
