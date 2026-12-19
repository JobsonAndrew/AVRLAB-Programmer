using System.IO;
using System.Text;
using System.Windows;
using AvrProgrammer.App.Services;

namespace AvrProgrammer.App.ViewModels;

public sealed class LogViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;

    public LogViewModel(LogService log, IDialogService dialogs)
    {
        Log = log;
        _dialogs = dialogs;

        ClearCommand = new RelayCommand(Clear, () => Log.TotalEntries > 0);
        CopyCommand = new RelayCommand(Copy, () => Log.TotalEntries > 0);
        SaveCommand = new RelayCommand(Save, () => Log.TotalEntries > 0);

        Log.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LogService.TotalEntries))
            {
                ClearCommand.RaiseCanExecuteChanged();
                CopyCommand.RaiseCanExecuteChanged();
                SaveCommand.RaiseCanExecuteChanged();
            }
        };
    }

    public LogService Log { get; }

    public RelayCommand ClearCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand SaveCommand { get; }

    private void Clear()
    {
        if (!_dialogs.Confirm("Очистить журнал?", "Все записи журнала будут удалены. Команды и вывод AVRDUDE сохранить не получится.", "Очистить"))
            return;

        Log.Clear();
    }

    private void Copy()
    {
        try
        {
            Clipboard.SetText(Log.LogText);
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Не удалось скопировать журнал", ex.Message, isError: true);
        }
    }

    private void Save()
    {
        var path = _dialogs.SaveFile(
            "Сохранить журнал",
            "Текстовый файл (*.log;*.txt)|*.log;*.txt|Все файлы (*.*)|*.*",
            $"avrprogrammer-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            File.WriteAllText(path, Log.LogText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowMessage("Не удалось сохранить журнал", ex.Message, isError: true);
        }
    }
}
