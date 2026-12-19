using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AvrProgrammer.App.ViewModels;

namespace AvrProgrammer.App.Services;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
    Command,
    Output
}

public sealed record LogEntry(DateTime Timestamp, LogLevel Level, string Message);

/// <summary>Потокобезопасный журнал: собирает строки и публикует их в UI-потоке.</summary>
public sealed class LogService : ObservableObject
{
    private const int MaxEntries = 5000;

    private readonly Dispatcher _dispatcher;
    private readonly StringBuilder _text = new();
    private int _totalEntries;
    private string _logText = string.Empty;

    public LogService()
        : this(Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher)
    {
    }

    public LogService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public ObservableCollection<LogEntry> Entries { get; } = [];

    public string LogText
    {
        get => _logText;
        private set => SetProperty(ref _logText, value);
    }

    public int TotalEntries
    {
        get => _totalEntries;
        private set => SetProperty(ref _totalEntries, value);
    }

    public event EventHandler<LogEntry>? EntryAdded;

    public void Append(string message, LogLevel level = LogLevel.Info)
    {
        if (string.IsNullOrEmpty(message))
            return;

        var entry = new LogEntry(DateTime.Now, level, message);
        if (_dispatcher.CheckAccess())
            AppendCore(entry);
        else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            _dispatcher.Invoke(() => AppendCore(entry));
    }

    public void AppendCommand(string commandLine)
    {
        Append(commandLine, LogLevel.Command);
    }

    public void AppendOutput(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        foreach (var part in line.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (!string.IsNullOrWhiteSpace(part))
                Append(part.TrimEnd(), LogLevel.Output);
        }
    }

    public void Clear()
    {
        if (_dispatcher.CheckAccess())
            ClearCore();
        else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            _dispatcher.Invoke(ClearCore);
    }

    private void AppendCore(LogEntry entry)
    {
        Entries.Add(entry);
        while (Entries.Count > MaxEntries)
            Entries.RemoveAt(0);

        _text.Append(FormatPrefix(entry)).Append(entry.Message.Replace("\r\n", "\n").Replace('\n', ' ')).Append('\n');
        // Сначала уведомляем о новом количестве записей (по этому событию обновляется дашборд),
        // затем — о новом тексте журнала. Поле _totalEntries меняет только сеттер свойства.
        TotalEntries = _totalEntries + 1;
        LogText = _text.ToString();
        EntryAdded?.Invoke(this, entry);
    }

    private void ClearCore()
    {
        Entries.Clear();
        _text.Clear();
        LogText = string.Empty;
        TotalEntries = 0;
    }

    private static string FormatPrefix(LogEntry entry)
    {
        if (entry.Level == LogLevel.Output)
            return "    ";

        var prefix = $"[{entry.Timestamp:HH:mm:ss}] ";
        return entry.Level switch
        {
            LogLevel.Command => prefix + "› ",
            LogLevel.Success => prefix + "✔ ",
            LogLevel.Warning => prefix + "▲ ",
            LogLevel.Error => prefix + "✖ ",
            _ => prefix
        };
    }
}
