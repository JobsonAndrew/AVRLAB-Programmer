namespace AvrProgrammer.App.ViewModels;

public enum AutomationStepState
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled
}

public sealed class AutomationStepViewModel : ObservableObject
{
    private string _title;
    private AutomationStepState _state = AutomationStepState.Pending;
    private TimeSpan? _duration;
    private string? _error;

    public AutomationStepViewModel(int number, string title)
    {
        Number = number;
        _title = title;
    }

    public int Number { get; }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public AutomationStepState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(DetailText));
                OnPropertyChanged(nameof(DurationText));
                OnPropertyChanged(nameof(IsTerminal));
            }
        }
    }

    public TimeSpan? Duration
    {
        get => _duration;
        private set
        {
            if (SetProperty(ref _duration, value))
                OnPropertyChanged(nameof(DurationText));
        }
    }

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
                OnPropertyChanged(nameof(DetailText));
        }
    }

    public bool IsTerminal => State is AutomationStepState.Succeeded or AutomationStepState.Failed or AutomationStepState.Cancelled;

    public string DetailText => State switch
    {
        AutomationStepState.Pending => "Ожидает",
        AutomationStepState.Running => "Выполняется…",
        AutomationStepState.Succeeded => "Готово",
        AutomationStepState.Cancelled => "Отменено",
        _ => string.IsNullOrWhiteSpace(Error) ? "Ошибка" : Error!
    };

    public string DurationText => Duration is { } d ? $"{d.TotalSeconds:0.0} с" : string.Empty;

    public void MarkRunning(string? title = null)
    {
        if (!string.IsNullOrWhiteSpace(title))
            Title = title;
        Error = null;
        Duration = null;
        State = AutomationStepState.Running;
    }

    public void MarkCompleted(bool succeeded, bool cancelled, TimeSpan duration, string? error)
    {
        Duration = duration;
        Error = error;
        State = cancelled ? AutomationStepState.Cancelled : succeeded ? AutomationStepState.Succeeded : AutomationStepState.Failed;
    }
}
