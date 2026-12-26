using System.ComponentModel;
using System.Windows.Input;

namespace KorvoSoundPad.Models;

public enum HelpStepState
{
    Pending,
    Done,
    Unknown
}

/// <summary>帮助页里的一步：标题、说明、当前检测到的状态和一个动作按钮。</summary>
public sealed class HelpStep : INotifyPropertyChanged
{
    private HelpStepState state;
    private string stateText = "";

    public HelpStep(string title, string detail, string actionText, ICommand action)
    {
        Title = title;
        Detail = detail;
        ActionText = actionText;
        Action = action;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }
    public string Detail { get; }
    public string ActionText { get; }
    public ICommand Action { get; }

    public string StateText
    {
        get => stateText;
        private set
        {
            if (stateText == value) return;
            stateText = value;
            Raise(nameof(StateText));
        }
    }

    public bool IsDone => state == HelpStepState.Done;
    public bool IsPending => state == HelpStepState.Pending;
    public bool IsUnknown => state == HelpStepState.Unknown;

    public void Set(HelpStepState newState, string text)
    {
        state = newState;
        StateText = text;
        Raise(nameof(IsDone));
        Raise(nameof(IsPending));
        Raise(nameof(IsUnknown));
    }

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
