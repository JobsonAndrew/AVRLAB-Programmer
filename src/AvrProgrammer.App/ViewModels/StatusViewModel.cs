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
        if (kindChanged)
        {
            OnPropertyChanged(nameof(Glyph));
            OnPropertyChanged(nameof(Title));
        }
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
