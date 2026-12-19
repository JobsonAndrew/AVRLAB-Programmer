using System.Collections.ObjectModel;
using System.Globalization;
using AvrProgrammer.App.Services;

namespace AvrProgrammer.App.ViewModels;

public sealed class PipelineStageViewModel : ObservableObject
{
    private string _hint = string.Empty;
    private bool _isActive;

    public PipelineStageViewModel(int number, string title)
    {
        Number = number;
        Title = title;
    }

    public int Number { get; }
    public string Title { get; }

    public string Hint
    {
        get => _hint;
        set => SetProperty(ref _hint, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

public sealed class DashboardViewModel : PageViewModelBase
{
    private readonly LogService _log;
    private readonly Action<string> _navigate;
    private string _recentLogText = string.Empty;

    public DashboardViewModel(ProgrammerState state, LogService log, AutomationViewModel automation, Action<string> navigate)
        : base(state)
    {
        _log = log;
        Automation = automation;
        _navigate = navigate;

        NavigateCommand = new RelayCommand<string>(key =>
        {
            if (!string.IsNullOrWhiteSpace(key))
                _navigate(key);
        });

        PipelineStages =
        [
            new PipelineStageViewModel(1, "Flash"),
            new PipelineStageViewModel(2, "Проверка"),
            new PipelineStageViewModel(3, "EEPROM"),
            new PipelineStageViewModel(4, "Fuses"),
            new PipelineStageViewModel(5, "Lock")
        ];

        _log.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LogService.TotalEntries))
                UpdateRecentLog();
        };
        State.Status.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HeroTitle));
            OnPropertyChanged(nameof(HeroSubtitle));
        };

        UpdatePipeline();
        UpdateRecentLog();
    }

    public AutomationViewModel Automation { get; }
    public RelayCommand<string> NavigateCommand { get; }
    public ObservableCollection<PipelineStageViewModel> PipelineStages { get; }

    public string FlashSizeText => FormatSize(State.SelectedMcu.FlashSize);
    public string EepromSizeText => FormatSize(State.SelectedMcu.EepromSize);
    public string SignatureText => FormatSignature(State.SelectedMcu.Signature);

    public string HeroTitle
    {
        get
        {
            if (State.IsBusy)
                return "Выполняется операция";
            return State.Status.Kind switch
            {
                StatusKind.Success => "Операция завершена успешно",
                StatusKind.Error => "Операция завершилась с ошибкой",
                StatusKind.Warning => "Есть замечания",
                StatusKind.Info => "Операция выполняется",
                _ => "Готово к работе"
            };
        }
    }

    public string HeroSubtitle
    {
        get
        {
            if (State.IsBusy)
                return string.IsNullOrWhiteSpace(State.BusyMessage) ? "Подождите…" : State.BusyMessage;
            if (State.Status.HasText)
                return State.Status.Text;
            return "Выберите микроконтроллер, укажите HEX-файл и запустите автоматизацию — " +
                   "остальные шаги AVRLAB Programmer выполнит сам.";
        }
    }

    public string RecentLogText
    {
        get => _recentLogText;
        private set
        {
            if (SetProperty(ref _recentLogText, value))
                OnPropertyChanged(nameof(HasRecentLog));
        }
    }

    public bool HasRecentLog => !string.IsNullOrWhiteSpace(RecentLogText);

    protected override void OnStatePropertyChanged(string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(ProgrammerState.SelectedMcu):
                OnPropertyChanged(nameof(FlashSizeText), nameof(EepromSizeText), nameof(SignatureText));
                break;
            case nameof(ProgrammerState.WriteFlash):
            case nameof(ProgrammerState.VerifyFlash):
            case nameof(ProgrammerState.WriteEeprom):
            case nameof(ProgrammerState.VerifyEeprom):
            case nameof(ProgrammerState.WriteFuses):
            case nameof(ProgrammerState.VerifyFuses):
            case nameof(ProgrammerState.WriteLock):
            case nameof(ProgrammerState.SerialEnabled):
                UpdatePipeline();
                break;
            case nameof(ProgrammerState.IsBusy):
                OnPropertyChanged(nameof(HeroTitle), nameof(HeroSubtitle));
                break;
        }
    }

    private void UpdatePipeline()
    {
        var hints = new (string Hint, bool Active)[]
        {
            (State.WriteFlash ? (State.SerialEnabled ? "с серийником" : "запись") : "выкл", State.WriteFlash),
            (State.VerifyFlash ? "сверка" : "выкл", State.VerifyFlash),
            (EepromHint(), State.WriteEeprom || State.VerifyEeprom),
            (FuseHint(), State.WriteFuses || State.VerifyFuses),
            (State.WriteLock ? "закрытие" : "выкл", State.WriteLock)
        };

        for (var i = 0; i < PipelineStages.Count; i++)
        {
            PipelineStages[i].Hint = hints[i].Hint;
            PipelineStages[i].IsActive = hints[i].Active;
        }
    }

    private string EepromHint() => (State.WriteEeprom, State.VerifyEeprom) switch
    {
        (true, true) => "запись + сверка",
        (true, false) => "запись",
        (false, true) => "сверка",
        _ => "выкл"
    };

    private string FuseHint() => (State.WriteFuses, State.VerifyFuses) switch
    {
        (true, true) => "запись + сверка",
        (true, false) => "запись",
        (false, true) => "сверка",
        _ => "выкл"
    };

    private void UpdateRecentLog()
    {
        var entries = _log.Entries.TakeLast(4).ToArray();
        RecentLogText = entries.Length == 0
            ? string.Empty
            : string.Join('\n', entries.Select(e => $"[{e.Timestamp:HH:mm:ss}] {e.Message}"));
    }

    private static string FormatSize(int bytes)
    {
        if (bytes >= 1024 * 1024)
            return (bytes / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.InvariantCulture) + " МБ";
        if (bytes >= 1024)
            return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " КБ";
        return bytes + " Б";
    }

    private static string FormatSignature(string signature)
    {
        if (string.IsNullOrWhiteSpace(signature))
            return "—";
        var clean = signature.Replace(" ", string.Empty);
        return clean.Length % 2 == 0
            ? string.Join(' ', Enumerable.Range(0, clean.Length / 2).Select(i => clean.Substring(i * 2, 2)))
            : signature;
    }
}
