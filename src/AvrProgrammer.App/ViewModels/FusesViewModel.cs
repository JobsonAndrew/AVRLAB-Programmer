using System.Collections.ObjectModel;
using AvrProgrammer.App.Services;
using AvrProgrammer.Core.Automation;
using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Models;

namespace AvrProgrammer.App.ViewModels;

public sealed class FusesViewModel : PageViewModelBase
{
    private readonly AutomationService _automationService;
    private readonly AvrdudeDeviceService _deviceService;
    private readonly LogService _log;
    private readonly IDialogService _dialogs;

    private FusePreset? _selectedPreset;
    private FuseCardViewModel? _lockCard;

    public FusesViewModel(
        ProgrammerState state,
        AutomationService automationService,
        AvrdudeDeviceService deviceService,
        LogService log,
        IDialogService dialogs)
        : base(state)
    {
        _automationService = automationService;
        _deviceService = deviceService;
        _log = log;
        _dialogs = dialogs;

        ReadFusesCommand = new AsyncRelayCommand(ReadFusesAsync, () => State.IsNotBusy, OnCommandError);
        WriteFusesCommand = new AsyncRelayCommand(WriteFusesAsync, () => State.IsNotBusy, OnCommandError);
        VerifyFusesCommand = new AsyncRelayCommand(VerifyFusesAsync, () => State.IsNotBusy, OnCommandError);
        WriteLockCommand = new AsyncRelayCommand(WriteLockAsync, () => State.IsNotBusy, OnCommandError);
        VerifyLockCommand = new AsyncRelayCommand(VerifyLockAsync, () => State.IsNotBusy, OnCommandError);
        ApplyPresetCommand = new RelayCommand(ApplySelectedPreset, () => State.IsNotBusy && SelectedPreset is not null);
        ApplyLockPresetCommand = new RelayCommand<LockPreset>(ApplyLockPreset, _ => State.IsNotBusy);
        ResetTargetsCommand = new RelayCommand(ResetTargets, () => State.IsNotBusy);

        RebuildCards();
    }

    public ObservableCollection<FuseCardViewModel> FuseCards { get; } = [];

    /// <summary>Единая лента карточек: low/high/extended fuse, затем lock bits.</summary>
    public ObservableCollection<FuseCardViewModel> DisplayCards { get; } = [];

    public FuseCardViewModel? LockCard
    {
        get => _lockCard;
        private set
        {
            if (SetProperty(ref _lockCard, value))
                OnPropertyChanged(nameof(HasLock));
        }
    }

    public bool HasLock => LockCard is not null;

    public IReadOnlyList<FusePreset> Presets { get; private set; } = [];

    public IReadOnlyList<LockPreset> LockPresets { get; private set; } = [];

    /// <summary>Пресеты BLB0/BLB1 — защита секций от SPM/LPM, без изменения LB-защиты.</summary>
    public IReadOnlyList<LockPreset> BootLockPresets { get; private set; } = [];

    public bool HasBootLockPresets => BootLockPresets.Count > 0;

    public FusePreset? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (SetProperty(ref _selectedPreset, value))
                ApplyPresetCommand.RaiseCanExecuteChanged();
        }
    }

    public AsyncRelayCommand ReadFusesCommand { get; }
    public AsyncRelayCommand WriteFusesCommand { get; }
    public AsyncRelayCommand VerifyFusesCommand { get; }
    public AsyncRelayCommand WriteLockCommand { get; }
    public AsyncRelayCommand VerifyLockCommand { get; }
    public RelayCommand ApplyPresetCommand { get; }
    public RelayCommand<LockPreset> ApplyLockPresetCommand { get; }
    public RelayCommand ResetTargetsCommand { get; }

    protected override void RaiseCommandStates()
    {
        ReadFusesCommand.RaiseCanExecuteChanged();
        WriteFusesCommand.RaiseCanExecuteChanged();
        VerifyFusesCommand.RaiseCanExecuteChanged();
        WriteLockCommand.RaiseCanExecuteChanged();
        VerifyLockCommand.RaiseCanExecuteChanged();
        ApplyPresetCommand.RaiseCanExecuteChanged();
        ApplyLockPresetCommand.RaiseCanExecuteChanged();
        ResetTargetsCommand.RaiseCanExecuteChanged();
    }

    protected override void OnStatePropertyChanged(string? propertyName)
    {
        if (propertyName == nameof(ProgrammerState.SelectedMcu))
        {
            RebuildCards();
            RaiseCommandStates();
        }
    }

    private void RebuildCards()
    {
        foreach (var card in FuseCards)
            card.Dispose();
        FuseCards.Clear();
        DisplayCards.Clear();
        LockCard?.Dispose();

        foreach (var fuse in State.SelectedMcu.Fuses)
        {
            var card = new FuseCardViewModel(State, fuse);
            FuseCards.Add(card);
            DisplayCards.Add(card);
        }

        LockCard = State.SelectedMcu.Lock is { } lockProfile
            ? new FuseCardViewModel(State, lockProfile)
            : null;
        if (LockCard is not null)
            DisplayCards.Add(LockCard);

        Presets = State.SelectedMcu.FusePresets;
        var allLockPresets = State.SelectedMcu.Lock?.Presets ?? [];
        LockPresets = allLockPresets.Where(p => p.Level != LockProtectionLevel.PartialProtected).ToArray();
        BootLockPresets = allLockPresets.Where(p => p.Level == LockProtectionLevel.PartialProtected).ToArray();
        SelectedPreset = Presets.FirstOrDefault();

        OnPropertyChanged(nameof(Presets));
        OnPropertyChanged(nameof(LockPresets));
        OnPropertyChanged(nameof(BootLockPresets));
        OnPropertyChanged(nameof(HasBootLockPresets));
    }

    private void ApplySelectedPreset()
    {
        if (SelectedPreset is null)
            return;

        foreach (var pair in SelectedPreset.Values)
        {
            var fuse = State.SelectedMcu.FindFuse(pair.Key);
            if (fuse is not null && fuse is not LockProfile)
                State.SetFuseTargetValue(pair.Key, pair.Value);
        }

        var message = $"Применён пресет «{SelectedPreset.Name}»: {SelectedPreset.Summary}.";
        State.Status.Set(StatusKind.Info, message);
        _log.Append(message, LogLevel.Info);
    }

    private void ApplyLockPreset(LockPreset? preset)
    {
        if (preset is null)
            return;

        State.SetFuseTargetValue(AvrMemory.Lock, preset.Value);
        var message = $"Целевой режим защиты: {preset.Name} ({HexInput.ToHex(preset.Value)}).";
        State.Status.Set(StatusKind.Info, message);
        _log.Append(message, LogLevel.Info);
    }

    /// <summary>Выбирает пресет, совпадающий с текущими целевыми fuse-битами, или сбрасывает выбор.</summary>
    public void SyncPresetSelectionWithTargets()
    {
        SelectedPreset = Presets.FirstOrDefault(preset => preset.Values.All(pair =>
        {
            var fuse = State.SelectedMcu.FindFuse(pair.Key);
            return fuse is not null && fuse is not LockProfile &&
                   HexInput.TryParseByteLoose(State.GetFuseTargetHex(pair.Key), out var value) &&
                   value == pair.Value;
        }));
    }

    private void ResetTargets()
    {
        State.ResetFuseTargetsForCurrentMcu();
        SyncPresetSelectionWithTargets();
        var message = $"Fuse- и lock-байты сброшены к значениям по умолчанию для {State.SelectedMcu.DisplayName}.";
        State.Status.Set(StatusKind.Info, message);
        _log.Append(message, LogLevel.Info);
    }

    private async Task ReadFusesAsync()
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        State.BeginBusy("Чтение fuse- и lock-байтов…");
        State.Status.Set(StatusKind.Info, "Чтение fuse- и lock-байтов…");
        _log.Append($"Чтение fuse/lock из {State.SelectedMcu.DisplayName}…", LogLevel.Info);

        try
        {
            var result = await _deviceService.ReadFusesAsync(
                target, State.SelectedMcu,
                line => _log.AppendOutput(line),
                commandLine => _log.AppendCommand(commandLine));

            if (!result.Succeeded)
            {
                var message = result.Error ?? "Не удалось прочитать fuse/lock-байты.";
                State.Status.Set(result.Cancelled ? StatusKind.Warning : StatusKind.Error, message);
                _log.Append(message, result.Cancelled ? LogLevel.Warning : LogLevel.Error);
                return;
            }

            foreach (var pair in result.Values)
            {
                State.SetFuseReadValue(pair.Key, pair.Value);
                State.SetFuseTargetValue(pair.Key, pair.Value);
            }

            SyncPresetSelectionWithTargets();
            var summary = string.Join(", ", result.Values.Select(p => $"{p.Key}=0x{p.Value:X2}"));
            var success = $"Прочитано из МК: {summary}.";
            State.Status.Set(StatusKind.Success, success);
            _log.Append(success, LogLevel.Success);
        }
        catch (Exception ex)
        {
            var message = $"Ошибка чтения fuse/lock: {ex.Message}";
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
        }
        finally
        {
            State.EndBusy();
        }
    }

    private async Task WriteFusesAsync()
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        if (!State.TryGetFuseTargets(out var fuses, out error))
        {
            ShowError(error);
            return;
        }

        var request = new AutomationRequest
        {
            Target = target,
            Mcu = State.SelectedMcu,
            WriteFuses = true,
            VerifyFuses = true,
            FuseValues = fuses
        };

        await ExecuteAutomationAsync(request, "Запись fuse-битов…", "Fuse-биты записаны и проверены.",
            onSuccess: () =>
            {
                foreach (var pair in fuses)
                    State.SetFuseReadValue(pair.Key, pair.Value);
            });
    }

    private async Task VerifyFusesAsync()
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        if (!State.TryGetFuseTargets(out var fuses, out error))
        {
            ShowError(error);
            return;
        }

        var request = new AutomationRequest
        {
            Target = target,
            Mcu = State.SelectedMcu,
            VerifyFuses = true,
            FuseValues = fuses
        };

        await ExecuteAutomationAsync(request, "Проверка fuse-битов…", "Fuse-биты совпадают с целевыми значениями.",
            onSuccess: () =>
            {
                foreach (var pair in fuses)
                    State.SetFuseReadValue(pair.Key, pair.Value);
            });
    }

    private async Task WriteLockAsync()
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        var lockProfile = State.SelectedMcu.Lock;
        if (lockProfile is null)
        {
            ShowError($"У профиля {State.SelectedMcu.DisplayName} не описан lock-байт.");
            return;
        }

        if (!State.TryGetLockTarget(out var lockValue, out error))
        {
            ShowError(error);
            return;
        }

        var level = lockProfile.GetLevel(lockValue);
        if (level == LockProtectionLevel.Reserved)
        {
            ShowError("Недопустимая комбинация LB2=0, LB1=1. Выберите штатный режим защиты или значение 0xFF/0xFE/0xFC.");
            return;
        }

        var lockHex = HexInput.ToHex(lockValue);
        var (title, message, confirmText, danger) = level switch
        {
            LockProtectionLevel.ReadProtected => (
                "Закрыть прошивку?",
                $"Будет установлена полная защита (lock={lockHex}, LB2=0, LB1=0). Чтение flash/EEPROM и дальнейшая запись " +
                "станут недоступны. Снять защиту можно только стиранием чипа. Продолжить?",
                "Закрыть чип", true),
            LockProtectionLevel.WriteProtected => (
                "Запретить запись?",
                $"Будет установлен режим запрета записи (lock={lockHex}, LB2=1, LB1=0). Чтение останется доступным, " +
                "но дальнейшая запись flash/EEPROM и изменение fuse/lock будут недоступны. Продолжить?",
                "Запретить запись", true),
            LockProtectionLevel.PartialProtected => (
                "Установить защиту секций?",
                $"Будет установлена защита секций (lock={lockHex}: {lockProfile.DescribeState(lockValue)}). " +
                "SPM-запись и LPM-чтение между загрузчиком и приложением будут ограничены; LB-биты останутся " +
                "равными 1, то есть внешнее чтение/запись памяти не блокируется. Снять BLB-защиту можно только " +
                "стиранием чипа. Продолжить?",
                "Установить защиту", true),
            _ => (
                "Записать lock-биты?",
                $"Целевое значение lock={lockHex}: {lockProfile.DescribeState(lockValue)}. " +
                "Запись будет проверена сразу после установки.",
                "Записать", false)
        };

        // Для fuse-карточки важно проверить только допустимые биты: сервис сделает это ещё раз перед запуском.
        if (!_dialogs.Confirm(title, message, confirmText, danger))
            return;

        var request = new AutomationRequest
        {
            Target = target,
            Mcu = State.SelectedMcu,
            LockValueHex = lockHex,
            WriteLock = true,
            VerifyLock = true
        };

        var successMessage =
            $"Lock-биты записаны и проверены: {lockProfile.DescribeState(lockValue)} ({lockHex}).";

        await ExecuteAutomationAsync(request, "Запись lock-битов и проверка защиты…", successMessage,
            onSuccess: () => State.SetFuseReadValue(AvrMemory.Lock, lockValue));
    }

    private async Task VerifyLockAsync()
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            ShowError(error);
            return;
        }

        var lockProfile = State.SelectedMcu.Lock;
        if (lockProfile is null)
        {
            ShowError($"У профиля {State.SelectedMcu.DisplayName} не описан lock-байт.");
            return;
        }

        if (!State.TryGetLockTarget(out var lockValue, out error))
        {
            ShowError(error);
            return;
        }

        var lockHex = HexInput.ToHex(lockValue);
        var request = new AutomationRequest
        {
            Target = target,
            Mcu = State.SelectedMcu,
            LockValueHex = lockHex,
            VerifyLock = true
        };

        var successMessage = $"Lock-биты соответствуют целевому значению {lockHex}: {lockProfile.DescribeState(lockValue)}.";
        await ExecuteAutomationAsync(request, "Проверка lock-битов…", successMessage,
            onSuccess: () => State.SetFuseReadValue(AvrMemory.Lock, lockValue));
    }

    private async Task ExecuteAutomationAsync(
        AutomationRequest request, string busyMessage, string successMessage, Action? onSuccess = null)
    {
        State.BeginBusy(busyMessage);
        State.Status.Set(StatusKind.Info, busyMessage);
        _log.Append(busyMessage, LogLevel.Info);

        try
        {
            var result = await _automationService.RunAsync(request);
            WriteStepsToLog(result.Steps);

            if (result.Succeeded)
            {
                onSuccess?.Invoke();
                State.Status.Set(StatusKind.Success, successMessage);
                _log.Append(successMessage, LogLevel.Success);
            }
            else
            {
                var message = result.Error ?? "Операция завершилась с ошибкой.";
                State.Status.Set(result.Cancelled ? StatusKind.Warning : StatusKind.Error, message);
                _log.Append(message, result.Cancelled ? LogLevel.Warning : LogLevel.Error);
            }
        }
        catch (Exception ex)
        {
            var message = $"Ошибка операции с fuse/lock: {ex.Message}";
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
        }
        finally
        {
            State.EndBusy();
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
        var message = $"Ошибка операции с fuse/lock: {ex.Message}";
        State.Status.Set(StatusKind.Error, message);
        _log.Append(message, LogLevel.Error);
    }
}
