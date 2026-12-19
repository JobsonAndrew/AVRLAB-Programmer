using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AvrProgrammer.App.Services;
using AvrProgrammer.Core.Automation;
using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Hex;

namespace AvrProgrammer.App.ViewModels;

public enum FileInfoKind
{
    Empty,
    Valid,
    Error
}

public sealed class FlashViewModel : PageViewModelBase
{
    private const string HexFilter = "Intel HEX (*.hex;*.ihex)|*.hex;*.ihex|Все файлы (*.*)|*.*";

    private readonly AutomationService _automationService;
    private readonly IAvrdudeRunner _runner;
    private readonly LogService _log;
    private readonly IDialogService _dialogs;

    private string _flashFileSummary = "Файл прошивки не выбран.";
    private FileInfoKind _flashFileKind = FileInfoKind.Empty;
    private string _eepromFileSummary = "Файл EEPROM не выбран.";
    private FileInfoKind _eepromFileKind = FileInfoKind.Empty;

    public FlashViewModel(
        ProgrammerState state,
        AutomationService automationService,
        IAvrdudeRunner runner,
        LogService log,
        IDialogService dialogs)
        : base(state)
    {
        _automationService = automationService;
        _runner = runner;
        _log = log;
        _dialogs = dialogs;

        BrowseFlashCommand = new RelayCommand(BrowseFlash, () => State.IsNotBusy);
        BrowseEepromCommand = new RelayCommand(BrowseEeprom, () => State.IsNotBusy);
        WriteFlashCommand = new AsyncRelayCommand(() => RunFlashAsync(write: true, verify: false),
            () => State.IsNotBusy, OnCommandError);
        WriteVerifyFlashCommand = new AsyncRelayCommand(() => RunFlashAsync(write: true, verify: true),
            () => State.IsNotBusy, OnCommandError);
        VerifyFlashCommand = new AsyncRelayCommand(() => RunFlashAsync(write: false, verify: true),
            () => State.IsNotBusy, OnCommandError);
        ReadFlashCommand = new AsyncRelayCommand(ReadFlashAsync, () => State.IsNotBusy, OnCommandError);
        WriteEepromCommand = new AsyncRelayCommand(() => RunEepromAsync(write: true, verify: false),
            () => State.IsNotBusy, OnCommandError);
        WriteVerifyEepromCommand = new AsyncRelayCommand(() => RunEepromAsync(write: true, verify: true),
            () => State.IsNotBusy, OnCommandError);
        VerifyEepromCommand = new AsyncRelayCommand(() => RunEepromAsync(write: false, verify: true),
            () => State.IsNotBusy, OnCommandError);
        ReadEepromCommand = new AsyncRelayCommand(ReadEepromAsync, () => State.IsNotBusy, OnCommandError);
        EraseChipCommand = new AsyncRelayCommand(EraseChipAsync, () => State.IsNotBusy, OnCommandError);

        RefreshFlashInfo();
        RefreshEepromInfo();
    }

    public RelayCommand BrowseFlashCommand { get; }
    public RelayCommand BrowseEepromCommand { get; }
    public AsyncRelayCommand WriteFlashCommand { get; }
    public AsyncRelayCommand WriteVerifyFlashCommand { get; }
    public AsyncRelayCommand VerifyFlashCommand { get; }
    public AsyncRelayCommand ReadFlashCommand { get; }
    public AsyncRelayCommand WriteEepromCommand { get; }
    public AsyncRelayCommand WriteVerifyEepromCommand { get; }
    public AsyncRelayCommand VerifyEepromCommand { get; }
    public AsyncRelayCommand ReadEepromCommand { get; }
    public AsyncRelayCommand EraseChipCommand { get; }

    public string FlashFileSummary
    {
        get => _flashFileSummary;
        private set => SetProperty(ref _flashFileSummary, value);
    }

    public FileInfoKind FlashFileKind
    {
        get => _flashFileKind;
        private set => SetProperty(ref _flashFileKind, value);
    }

    public string EepromFileSummary
    {
        get => _eepromFileSummary;
        private set => SetProperty(ref _eepromFileSummary, value);
    }

    public FileInfoKind EepromFileKind
    {
        get => _eepromFileKind;
        private set => SetProperty(ref _eepromFileKind, value);
    }

    protected override void RaiseCommandStates()
    {
        BrowseFlashCommand.RaiseCanExecuteChanged();
        BrowseEepromCommand.RaiseCanExecuteChanged();
        WriteFlashCommand.RaiseCanExecuteChanged();
        WriteVerifyFlashCommand.RaiseCanExecuteChanged();
        VerifyFlashCommand.RaiseCanExecuteChanged();
        ReadFlashCommand.RaiseCanExecuteChanged();
        WriteEepromCommand.RaiseCanExecuteChanged();
        WriteVerifyEepromCommand.RaiseCanExecuteChanged();
        VerifyEepromCommand.RaiseCanExecuteChanged();
        ReadEepromCommand.RaiseCanExecuteChanged();
        EraseChipCommand.RaiseCanExecuteChanged();
    }

    protected override void OnStatePropertyChanged(string? propertyName)
    {
        if (propertyName == nameof(ProgrammerState.FlashFile))
            RefreshFlashInfo();
        else if (propertyName == nameof(ProgrammerState.EepromFile))
            RefreshEepromInfo();
        else if (propertyName == nameof(ProgrammerState.SelectedMcu))
        {
            RefreshFlashInfo();
            RefreshEepromInfo();
        }
    }

    private void BrowseFlash()
    {
        var path = _dialogs.OpenFile("Выберите прошивку (Intel HEX)", HexFilter, State.FlashFile);
        if (!string.IsNullOrWhiteSpace(path))
        {
            State.FlashFile = path;
            _log.Append($"Выбран файл прошивки: {path}", LogLevel.Info);
        }
    }

    private void BrowseEeprom()
    {
        var path = _dialogs.OpenFile("Выберите файл EEPROM (Intel HEX)", HexFilter, State.EepromFile);
        if (!string.IsNullOrWhiteSpace(path))
        {
            State.EepromFile = path;
            _log.Append($"Выбран файл EEPROM: {path}", LogLevel.Info);
        }
    }

    private void RefreshFlashInfo() => UpdateFileInfo(
        State.FlashFile, "Файл прошивки не выбран.",
        (text, kind) => { FlashFileSummary = text; FlashFileKind = kind; },
        validateCapacity: true);

    private void RefreshEepromInfo() => UpdateFileInfo(
        State.EepromFile, "Файл EEPROM не выбран.",
        (text, kind) => { EepromFileSummary = text; EepromFileKind = kind; },
        validateCapacity: false);

    private void UpdateFileInfo(
        string path, string emptyText, Action<string, FileInfoKind> apply, bool validateCapacity)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            apply(emptyText, FileInfoKind.Empty);
            return;
        }

        if (!File.Exists(path))
        {
            apply("Файл не найден.", FileInfoKind.Error);
            return;
        }

        try
        {
            var hex = IntelHexFile.Load(path);
            var bits = new StringBuilder();
            bits.Append(hex.ByteCount.ToString("N0")).Append(" байт");
            bits.Append("  ·  0x").Append(hex.MinAddress.ToString("X4")).Append("–0x")
                .Append((hex.MaxAddressExclusive - 1).ToString("X4"));

            if (validateCapacity && hex.MaxAddressExclusive > State.SelectedMcu.FlashSize)
            {
                apply(bits.Append($"  ·  выходит за flash {State.SelectedMcu.DisplayName} ({State.SelectedMcu.FlashSize:N0} байт)").ToString(),
                    FileInfoKind.Error);
                return;
            }

            apply(bits.ToString(), FileInfoKind.Valid);
        }
        catch (IntelHexException ex)
        {
            apply(ex.Message, FileInfoKind.Error);
        }
    }

    private async Task RunFlashAsync(bool write, bool verify)
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        var request = new AutomationRequest
        {
            Target = target,
            Mcu = State.SelectedMcu,
            FlashFile = State.FlashFile,
            WriteFlash = write,
            VerifyFlash = verify
        };

        var busy = write
            ? (verify ? "Запись и проверка flash…" : "Запись flash…")
            : "Проверка flash…";
        var success = write
            ? (verify ? "Flash записан и проверен." : "Flash записан (без проверки).")
            : "Flash проверен — содержимое совпадает.";

        await ExecuteAutomationAsync(request, busy, success, failurePrefix: write ? "Ошибка записи flash" : "Ошибка проверки flash");
    }

    private async Task RunEepromAsync(bool write, bool verify)
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        var request = new AutomationRequest
        {
            Target = target,
            Mcu = State.SelectedMcu,
            EepromFile = State.EepromFile,
            WriteEeprom = write,
            VerifyEeprom = verify
        };

        var busy = write ? "Запись EEPROM…" : "Проверка EEPROM…";
        var success = write
            ? (verify ? "EEPROM записан и проверен." : "EEPROM записан.")
            : "EEPROM проверен — содержимое совпадает.";

        await ExecuteAutomationAsync(request, busy, success, failurePrefix: write ? "Ошибка записи EEPROM" : "Ошибка проверки EEPROM");
    }

    private async Task ExecuteAutomationAsync(
        AutomationRequest request, string busyMessage, string successMessage, string failurePrefix)
    {
        State.BeginBusy(busyMessage);
        State.Status.Set(StatusKind.Info, busyMessage);
        _log.Append(busyMessage, LogLevel.Info);

        var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        var progress = new DispatcherProgress<AutomationProgress>(dispatcher, HandleAutomationProgress);

        try
        {
            var result = await _automationService.RunAsync(request, progress);
            WriteStepsToLog(result.Steps);

            if (result.Succeeded)
            {
                State.Status.Set(StatusKind.Success, successMessage);
                _log.Append(successMessage, LogLevel.Success);
            }
            else
            {
                var message = $"{failurePrefix}: {result.Error ?? "неизвестная ошибка."}";
                var kind = result.Cancelled ? StatusKind.Warning : StatusKind.Error;
                State.Status.Set(kind, message);
                _log.Append(message, result.Cancelled ? LogLevel.Warning : LogLevel.Error);
            }
        }
        catch (Exception ex)
        {
            var message = $"{failurePrefix}: {ex.Message}";
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
        }
        finally
        {
            State.EndBusy();
        }
    }

    private void HandleAutomationProgress(AutomationProgress progress)
    {
        switch (progress.Kind)
        {
            case AutomationProgressKind.StepStarted:
                State.Status.Set(StatusKind.Info, progress.StepTitle + "…");
                break;
            case AutomationProgressKind.OperationProgress when progress.ProgressPercent is { } percent:
                State.Status.SetProgress(percent, progress.ProgressIsEstimated);
                break;
        }
    }

    private void WriteStepsToLog(IReadOnlyList<AutomationStepResult> steps)
    {
        foreach (var step in steps)
        {
            _log.AppendCommand(step.CommandLine);
            foreach (var line in SplitLines(step.Output))
                _log.AppendOutput(line);
            if (!step.Succeeded && !string.IsNullOrWhiteSpace(step.Error))
                _log.Append(step.Error, LogLevel.Error);
        }
    }

    private async Task ReadFlashAsync()
    {
        var defaultName = $"flash_{State.SelectedMcu.Id}_{DateTime.Now:yyyyMMdd_HHmmss}.hex";
        var path = _dialogs.SaveFile("Куда сохранить дамп flash?", HexFilter, defaultName, State.FlashFile);
        if (string.IsNullOrWhiteSpace(path))
            return;

        await ReadMemoryAsync("flash", path, "Чтение flash", "Flash прочитан");
    }

    private async Task ReadEepromAsync()
    {
        var defaultName = $"eeprom_{State.SelectedMcu.Id}_{DateTime.Now:yyyyMMdd_HHmmss}.hex";
        var path = _dialogs.SaveFile("Куда сохранить дамп EEPROM?", HexFilter, defaultName, State.EepromFile);
        if (string.IsNullOrWhiteSpace(path))
            return;

        await ReadMemoryAsync("eeprom", path, "Чтение EEPROM", "EEPROM прочитан");
    }

    private async Task ReadMemoryAsync(string memory, string path, string busyMessage, string successPrefix)
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        State.BeginBusy(busyMessage + "…");
        State.Status.Set(StatusKind.Info, busyMessage + "…");
        _log.Append(busyMessage + "…", LogLevel.Info);

        try
        {
            var memoryName = string.Equals(memory, "eeprom", StringComparison.OrdinalIgnoreCase) ? "EEPROM" : "flash";
            var invocation = target.CreateInvocation(
                [AvrdudeOperation.Read(memory, path, "i")],
                progressTitle: "Чтение " + memoryName);
            _log.AppendCommand(invocation.CommandLine);

            var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            var progress = new DispatcherProgress<AvrdudeProgress>(
                dispatcher,
                value => State.Status.SetProgress(value.Percent, value.IsEstimated));

            var result = await _runner.RunAsync(
                invocation,
                line => _log.AppendOutput(line),
                onProgress: progress.Report);

            if (result.Succeeded && File.Exists(path))
            {
                var message = $"{successPrefix}: {path}";
                State.Status.Set(StatusKind.Success, message);
                _log.Append(message, LogLevel.Success);
            }
            else
            {
                var message = result.Succeeded
                    ? $"{busyMessage}: AVRDUDE завершился успешно, но файл «{path}» не создан."
                    : $"{busyMessage}: {result.Error ?? "операция завершилась с ошибкой."}";
                State.Status.Set(result.Cancelled ? StatusKind.Warning : StatusKind.Error, message);
                _log.Append(message, result.Cancelled ? LogLevel.Warning : LogLevel.Error);
            }
        }
        catch (Exception ex)
        {
            var message = $"{busyMessage}: {ex.Message}";
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
        }
        finally
        {
            State.EndBusy();
        }
    }

    private async Task EraseChipAsync()
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        if (!_dialogs.Confirm(
                "Стереть микроконтроллер?",
                "Будут очищены flash и EEPROM. Fuse- и lock-биты не изменятся. " +
                "Если включена защита от записи, стирание может быть недоступно.",
                "Стереть", danger: true))
        {
            return;
        }

        State.BeginBusy("Стирание микроконтроллера…");
        State.Status.Set(StatusKind.Info, "Стирание микроконтроллера…");
        _log.Append("Стирание микроконтроллера (chip erase)…", LogLevel.Info);

        try
        {
            var invocation = target.CreateInvocation([], erase: true);
            _log.AppendCommand(invocation.CommandLine);
            var result = await _runner.RunAsync(invocation, line => _log.AppendOutput(line));

            if (result.Succeeded)
            {
                State.Status.Set(StatusKind.Success, "Микроконтроллер стёрт.");
                _log.Append("Микроконтроллер стёрт.", LogLevel.Success);
            }
            else
            {
                var message = $"Ошибка стирания: {result.Error ?? "операция завершилась с ошибкой."}";
                State.Status.Set(result.Cancelled ? StatusKind.Warning : StatusKind.Error, message);
                _log.Append(message, result.Cancelled ? LogLevel.Warning : LogLevel.Error);
            }
        }
        catch (Exception ex)
        {
            var message = $"Ошибка стирания: {ex.Message}";
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
        }
        finally
        {
            State.EndBusy();
        }
    }

    private void ShowError(string message)
    {
        State.Status.Set(StatusKind.Error, message);
        _log.Append(message, LogLevel.Error);
    }

    private static IEnumerable<string> SplitLines(string output) =>
        output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0);

    private void OnCommandError(Exception ex)
    {
        State.EndBusy();
        var message = $"Ошибка операции с памятью: {ex.Message}";
        State.Status.Set(StatusKind.Error, message);
        _log.Append(message, LogLevel.Error);
    }
}
