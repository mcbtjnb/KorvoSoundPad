using KorvoSoundPad.Models;
using System.Collections.ObjectModel;
using System.Windows;

namespace KorvoSoundPad.Services;

public sealed class LogService
{
    public ObservableCollection<LogEntry> Entries { get; } = [];

    public event Action<string>? ErrorAdded;

    public void Info(string message) => Add("信息", message);
    public void Warn(string message) => Add("警告", message);

    public void Error(string message)
    {
        Add("错误", message);
        ErrorAdded?.Invoke(message);
    }

    public void Add(string level, string message)
    {
        void Append()
        {
            Entries.Add(new LogEntry(DateTime.Now, level, message));
            while (Entries.Count > 500)
            {
                Entries.RemoveAt(0);
            }
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Append();
        }
        else
        {
            dispatcher.BeginInvoke(Append);
        }
    }
}
