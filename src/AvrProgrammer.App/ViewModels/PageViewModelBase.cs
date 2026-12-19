using System.ComponentModel;

namespace AvrProgrammer.App.ViewModels;

/// <summary>Базовый класс страниц: пробрасывает изменения общего состояния и занятости в команды.</summary>
public abstract class PageViewModelBase : ObservableObject
{
    protected PageViewModelBase(ProgrammerState state)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        State.PropertyChanged += StateOnPropertyChanged;
    }

    public ProgrammerState State { get; }

    private void StateOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProgrammerState.IsBusy))
            RaiseCommandStates();

        OnStatePropertyChanged(e.PropertyName);
    }

    protected virtual void OnStatePropertyChanged(string? propertyName)
    {
    }

    protected virtual void RaiseCommandStates()
    {
    }
}
