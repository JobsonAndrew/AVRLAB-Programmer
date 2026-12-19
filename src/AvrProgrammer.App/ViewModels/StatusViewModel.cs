namespace AvrProgrammer.App.ViewModels;

public enum StatusKind
{
    None,
    Info,
    Success,
    Warning,
    Error
}

/// <summary>Общий статус последней операции. Используется баннерами на страницах, в шапке и статус-баре.</summary>
public sealed class StatusViewModel : ObservableObject
{
    private StatusKind _kind = StatusKind.None;
    private string _text = string.Empty;
    private double _progressValue;
    private bool _progressVisible;
    private bool _progressIsEstimated;

    public StatusKind Kind
    {
        get => _kind;
        private set => SetProperty(ref _kind, value);
    }

    public string Text
    {
        get => _text;
        private set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
                OnPropertyChanged(nameof(HasText));
        }
    }

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public bool ProgressVisible
    {
        get => _progressVisible;
        private set => SetProperty(ref _progressVisible, value);
    }

    public bool ProgressIsEstimated
    {
        get => _progressIsEstimated;
        private set
        {
            if (SetProperty(ref _progressIsEstimated, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    public string ProgressText => ProgressVisible
        ? (ProgressIsEstimated ? $"≈ {ProgressValue:0}% · оценка" : $"{ProgressValue:0}%")
        : string.Empty;

    public string Glyph => Kind switch
    {
        StatusKind.Success => "\uE73E",
        StatusKind.Warning => "\uE7BA",
        StatusKind.Error => "\uE783",
        StatusKind.Info => "\uE946",
        _ => "\uE946"
    };

    public string Title => Kind switch
    {
        StatusKind.Success => "Готово",
        StatusKind.Warning => "Внимание",
        StatusKind.Error => "Ошибка",
        StatusKind.Info => "Информация",
        _ => string.Empty
    };

    public void Set(StatusKind kind, string text)
    {
        var kindChanged = SetProperty(ref _kind, kind, nameof(Kind));
        SetText(text);
        ClearProgress();
        if (kindChanged)
        {
            OnPropertyChanged(nameof(Glyph));
            OnPropertyChanged(nameof(Title));
        }
    }

    public void SetProgress(double value, bool isEstimated)
    {
        var changed = false;
        value = Math.Clamp(value, 0, 100);
        if (!_progressVisible)
        {
            _progressVisible = true;
            OnPropertyChanged(nameof(ProgressVisible));
            changed = true;
        }

        if (Math.Abs(_progressValue - value) > 0.001)
        {
            _progressValue = value;
            OnPropertyChanged(nameof(ProgressValue));
            changed = true;
        }

        if (_progressIsEstimated != isEstimated)
        {
            _progressIsEstimated = isEstimated;
            OnPropertyChanged(nameof(ProgressIsEstimated));
            changed = true;
        }

        if (changed)
            OnPropertyChanged(nameof(ProgressText));
    }

    public void ClearProgress()
    {
        if (!_progressVisible && _progressValue == 0)
            return;

        _progressVisible = false;
        _progressValue = 0;
        _progressIsEstimated = false;
        OnPropertyChanged(nameof(ProgressVisible), nameof(ProgressValue), nameof(ProgressIsEstimated), nameof(ProgressText));
    }

    public void SetText(string text)
    {
        if (SetProperty(ref _text, text ?? string.Empty, nameof(Text)))
            OnPropertyChanged(nameof(HasText));
    }

    public void Clear()
    {
        Set(StatusKind.None, string.Empty);
    }
}
