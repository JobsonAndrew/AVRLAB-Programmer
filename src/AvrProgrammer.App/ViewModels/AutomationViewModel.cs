using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using AvrProgrammer.App.Services;
using AvrProgrammer.Core.Automation;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.App.ViewModels;

public sealed class AutomationViewModel : PageViewModelBase
{
    private const string HexFilter = "Intel HEX (*.hex;*.ihex)|*.hex;*.ihex|Все файлы (*.*)|*.*";
    private const string ProfileFilter = "Профиль автоматизации AVRLAB Programmer (*.json)|*.json|Все файлы (*.*)|*.*";

    private readonly AutomationService _automationService;
    private readonly LogService _log;
    private readonly IDialogService _dialogs;
    private readonly Action<string> _navigate;
    private readonly Action? _requestSave;
    private readonly Action? _onProfileLoaded;

    private CancellationTokenSource? _cts;
    private bool _isRunActive;
    private double _currentStepProgress;
    private bool _currentStepProgressVisible;
    private bool _currentStepProgressEstimated;
    private ulong _currentSerialValue;
    private int _completedInBatch;
    private bool _serialExhausted;
    private string? _lastProfilePath;

    public AutomationViewModel(
        ProgrammerState state,
        AutomationService automationService,
        LogService log,
        IDialogService dialogs,
        AppSettings settings,
        Action<string> navigate,
        Action? requestSave = null,
        Action? onProfileLoaded = null)
        : base(state)
    {
        _automationService = automationService;
        _log = log;
        _dialogs = dialogs;
        _navigate = navigate;
        _requestSave = requestSave;
        _onProfileLoaded = onProfileLoaded;

        RunCommand = new AsyncRelayCommand(RunAsync, () => State.IsNotBusy, OnCommandError);
        CancelCommand = new RelayCommand(CancelRun, () => _isRunActive && _cts is { IsCancellationRequested: false });
        BrowseFlashCommand = new RelayCommand(BrowseFlash, () => State.IsNotBusy);
        BrowseEepromCommand = new RelayCommand(BrowseEeprom, () => State.IsNotBusy);
        BrowseOutputDirectoryCommand = new RelayCommand(BrowseOutputDirectory, () => State.IsNotBusy);
        ResetSerialProgressCommand = new RelayCommand(ResetSerialProgress, () => State.IsNotBusy);
        SaveProfileCommand = new RelayCommand(SaveProfileWithDialog, () => State.IsNotBusy);
        LoadProfileCommand = new RelayCommand(LoadProfileWithDialog, () => State.IsNotBusy);
        OpenFusesCommand = new RelayCommand(() => _navigate("fuses"));
        OpenFlashCommand = new RelayCommand(() => _navigate("flash"));

        RestoreBatchProgress(settings);
    }

    public ObservableCollection<AutomationStepViewModel> Steps { get; } = [];

    public AsyncRelayCommand RunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand BrowseFlashCommand { get; }
    public RelayCommand BrowseEepromCommand { get; }
    public RelayCommand BrowseOutputDirectoryCommand { get; }
    public RelayCommand ResetSerialProgressCommand { get; }
    public RelayCommand SaveProfileCommand { get; }
    public RelayCommand LoadProfileCommand { get; }
    public RelayCommand OpenFusesCommand { get; }
    public RelayCommand OpenFlashCommand { get; }

    public string ProfileDisplayText =>
        _lastProfilePath is null
            ? "Профиль ещё не сохранялся"
            : $"Последний профиль: {Path.GetFileName(_lastProfilePath)}";

    public string ProfileToolTip =>
        _lastProfilePath ?? "Сохраните настройки задания в JSON-файл, чтобы загрузить их позже.";

    public bool IsRunActive
    {
        get => _isRunActive;
        private set => SetProperty(ref _isRunActive, value);
    }

    public bool HasSteps => Steps.Count > 0;
    public int StepsTotal => Steps.Count;

    public double ProgressValue
    {
        get
        {
            if (Steps.Count == 0)
                return 0;

            var completed = Steps.Count(s => s.IsTerminal);
            var running = Steps.FirstOrDefault(s => s.State == AutomationStepState.Running);
            var partial = running is not null && _currentStepProgressVisible
                ? Math.Clamp(_currentStepProgress, 0, 100) / 100.0
                : 0;
            return Math.Clamp((completed + partial) * 100.0 / Steps.Count, 0, 100);
        }
    }

    public string ProgressText
    {
        get
        {
            if (Steps.Count == 0)
                return "Готово к запуску";

            var running = Steps.FirstOrDefault(s => s.State == AutomationStepState.Running);
            if (running is not null)
            {
                if (!_currentStepProgressVisible)
                    return $"Шаг {running.Number} из {Steps.Count}";

                var estimated = _currentStepProgressEstimated ? " (оценка)" : string.Empty;
                return $"Шаг {running.Number} из {Steps.Count} · {_currentStepProgress:0}%{estimated}";
            }

            if (Steps.Any(s => s.State == AutomationStepState.Failed))
                return "Остановлено на ошибке";
            if (Steps.Any(s => s.State == AutomationStepState.Cancelled))
                return "Отменено";

            var done = Steps.Count(s => s.IsTerminal);
            return done == Steps.Count ? "Все шаги выполнены" : $"Выполнено {done} из {Steps.Count}";
        }
    }

    public string FlashFileDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(State.FlashFile))
                return "Файл не выбран";
            try
            {
                return Path.GetFileName(State.FlashFile);
            }
            catch (ArgumentException)
            {
                return State.FlashFile;
            }
        }
    }

    public string EepromFileDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(State.EepromFile))
                return "Файл не выбран";
            try
            {
                return Path.GetFileName(State.EepromFile);
            }
            catch (ArgumentException)
            {
                return State.EepromFile;
            }
        }
    }

    public string FuseSummaryText
    {
        get
        {
            var parts = State.SelectedMcu.Fuses
                .Select(f => $"{f.Key}={NormalizeHex(State.GetFuseTargetHex(f.Key))}")
                .ToList();
            parts.Add($"lock={NormalizeHex(State.LockTargetHex)}");
            return string.Join("  ·  ", parts);
        }
    }

    public string LockSummaryText
    {
        get
        {
            var lockProfile = State.SelectedMcu.Lock;
            if (lockProfile is null)
                return "Lock-байт не описан для выбранного МК.";

            if (!State.TryGetLockTarget(out var lockValue, out _))
                return "Некорректное значение lock — проверьте его на странице «Фьюзы».";

            return $"{HexInput.ToHex(lockValue)} · {lockProfile.DescribeState(lockValue)}";
        }
    }

    // -------------------------------------------------------- серийные номера

    public ulong CurrentSerialValue => _currentSerialValue;
    public int DevicesDoneInBatch => _completedInBatch;

    public string SerialProgressText
    {
        get
        {
            if (!State.SerialEnabled)
                return string.Empty;

            if (_serialExhausted)
                return $"Достигнут максимум {State.SerialMaxValueText}. Сбросьте прогресс или измените длину/начальный номер.";

            if (_currentSerialValue > State.SerialMaxValue)
                return "Текущий номер вне допустимого диапазона. Сбросьте прогресс.";

            if (_completedInBatch >= State.SerialCount)
                return $"Партия завершена: {Math.Min(_completedInBatch, State.SerialCount)} из {State.SerialCount}. " +
                       $"Следующий запуск начнёт новую партию с номера {FormatSerialValue(_currentSerialValue)}.";

            return $"Устройство {_completedInBatch + 1} из {State.SerialCount}  ·  серийный номер {FormatSerialValue(_currentSerialValue)}";
        }
    }

    public string SerialPreviewText
    {
        get
        {
            if (!State.SerialEnabled)
                return string.Empty;
            if (State.SerialLength is < 1 or > 8 || _currentSerialValue > State.SerialMaxValue)
                return string.Empty;

            var bytes = SerialNumberCodec.Encode(_currentSerialValue, State.SerialLength, State.SerialOrder);
            return $"Байты в прошивке: {SerialNumberCodec.FormatBytes(bytes)}";
        }
    }

    public string SerialNextNumberText => FormatSerialValue(_currentSerialValue);

    // ------------------------------------------------------- профиль автоматизации

    /// <summary>Сохраняет текущие настройки задания в JSON-файл. Прогресс партии в профиль не входит.</summary>
    public bool SaveProfile(string path)
    {
        try
        {
            if (!TryBuildProfile(path, out var profile, out var error) || profile is null)
            {
                FailProfile("Не удалось сохранить профиль автоматизации", error);
                return false;
            }

            AutomationProfileSerializer.Save(profile, path);
            var fullPath = Path.GetFullPath(path);
            _lastProfilePath = fullPath;
            OnPropertyChanged(nameof(ProfileDisplayText), nameof(ProfileToolTip));

            var message = $"Профиль автоматизации сохранён: {fullPath}";
            State.Status.Set(StatusKind.Success, message);
            _log.Append(message, LogLevel.Success);
            return true;
        }
        catch (AutomationProfileException ex)
        {
            FailProfile("Не удалось сохранить профиль автоматизации", ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            FailProfile("Не удалось сохранить профиль автоматизации", ex.Message);
            return false;
        }
    }

    /// <summary>Загружает профиль автоматизации в текущее состояние. Прогресс партии сбрасывается к начальному номеру.</summary>
    public bool LoadProfile(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var profile = AutomationProfileSerializer.Load(fullPath);
            AutomationProfileValidator.Validate(profile, McuDatabase.Default);

            var target = profile.Target;
            var mcu = McuDatabase.Default.GetRequired(target.McuId);
            var profileDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty;

            // Сначала разбираем значения, чтобы ошибка не оставила состояние применённым наполовину.
            var fuses = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var fuse in mcu.Fuses)
            {
                var raw = profile.Fuses
                    .FirstOrDefault(pair => string.Equals(pair.Key, fuse.Key, StringComparison.OrdinalIgnoreCase)).Value;
                if (!HexInput.TryParseByteLoose(raw, out var fuseValue))
                    throw new AutomationProfileException($"{fuse.Title}: некорректное значение «{raw}».");
                fuses[fuse.Key] = fuseValue;
            }

            if (!HexInput.TryParseByteLoose(profile.LockHex, out var lockValue))
                throw new AutomationProfileException($"Lock bits: некорректное значение «{profile.LockHex}».");

            var programmerId = target.ProgrammerId.Trim();
            var programmer = State.Programmers.FirstOrDefault(p =>
                                string.Equals(p.Id, programmerId, StringComparison.OrdinalIgnoreCase))
                            ?? new ProgrammerOption(programmerId, $"{programmerId} (вручную)");
            if (!State.Programmers.Contains(programmer))
                State.Programmers.Add(programmer);

            var baud = string.IsNullOrWhiteSpace(target.Baud)
                ? ProgrammerState.AutoBaudLabel
                : target.Baud.Trim();
            var baudOption = State.BaudRates.FirstOrDefault(b =>
                                 string.Equals(b, baud, StringComparison.OrdinalIgnoreCase))
                             ?? baud;
            if (!State.BaudRates.Contains(baudOption))
                State.BaudRates.Add(baudOption);

            // Цель.
            State.SelectedMcu = mcu;
            State.SelectedProgrammer = programmer;
            State.Port = target.Port?.Trim() ?? string.Empty;
            State.SelectedBaud = baudOption;
            State.BitClockText = target.BitClock?.Trim() ?? string.Empty;

            // Файлы и fuse/lock.
            State.FlashFile = ResolveStoredPath(profile.FlashFile, profileDirectory, string.Empty);
            State.EepromFile = ResolveStoredPath(profile.EepromFile, profileDirectory, string.Empty);

            foreach (var pair in fuses)
                State.SetFuseTargetValue(pair.Key, pair.Value);
            State.SetFuseTargetValue(AvrMemory.Lock, lockValue);
            State.ClearFuseReadValues();

            // Операции.
            var operations = profile.Operations;
            State.WriteFlash = operations.WriteFlash;
            State.VerifyFlash = operations.VerifyFlash;
            State.WriteEeprom = operations.WriteEeprom;
            State.VerifyEeprom = operations.VerifyEeprom;
            State.WriteFuses = operations.WriteFuses;
            State.VerifyFuses = operations.VerifyFuses;
            State.WriteLock = operations.WriteLock;

            // Серийные номера.
            var serial = profile.Serial;
            State.SerialEnabled = serial.Enabled;
            State.SerialAddress = serial.Address.Trim();
            State.SerialLength = serial.Length;
            State.SerialOrderIndex = serial.Order == SerialByteOrder.BigEndian ? 1 : 0;
            State.SerialStart = serial.Start.Trim();
            State.SerialStep = serial.Step.Trim();
            State.SerialCount = serial.Count;
            State.SerialOutputDirectory = string.IsNullOrWhiteSpace(serial.OutputDirectory)
                ? AppPaths.DefaultSerialOutputDirectory
                : ResolveStoredPath(serial.OutputDirectory, profileDirectory, AppPaths.DefaultSerialOutputDirectory);

            // Результаты прошлого запуска к новому заданию не относятся.
            Steps.Clear();
            RaiseProgressProperties();
            SetBatchProgressToStart();
            _onProfileLoaded?.Invoke();

            _lastProfilePath = fullPath;
            OnPropertyChanged(nameof(ProfileDisplayText), nameof(ProfileToolTip));

            var message = $"Профиль автоматизации загружен: {fullPath}";
            State.Status.Set(StatusKind.Success, message);
            _log.Append(message, LogLevel.Success);
            _requestSave?.Invoke();
            return true;
        }
        catch (AutomationProfileException ex)
        {
            FailProfile("Не удалось загрузить профиль автоматизации", ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            FailProfile("Не удалось загрузить профиль автоматизации", ex.Message);
            return false;
        }
    }

    private void SaveProfileWithDialog()
    {
        // Проверяем настройки до выбора файла, чтобы не открывать диалог для заведомо неполного задания.
        var probePath = Path.Combine(Path.GetTempPath(), "avrprogrammer-profile-probe.json");
        if (!TryBuildProfile(probePath, out _, out var error))
        {
            FailProfile("Не удалось сохранить профиль автоматизации", error);
            return;
        }

        var defaultName = _lastProfilePath is not null
            ? Path.GetFileName(_lastProfilePath)
            : $"automation-{State.SelectedMcu.Id}.json";
        var path = _dialogs.SaveFile(
            "Сохранить профиль автоматизации",
            ProfileFilter,
            defaultName,
            _lastProfilePath ?? State.FlashFile);
        if (string.IsNullOrWhiteSpace(path))
            return;

        SaveProfile(path);
    }

    private void LoadProfileWithDialog()
    {
        var path = _dialogs.OpenFile(
            "Загрузить профиль автоматизации",
            ProfileFilter,
            _lastProfilePath ?? State.FlashFile);
        if (string.IsNullOrWhiteSpace(path))
            return;

        var fileName = Path.GetFileName(path);
        if (!_dialogs.Confirm(
                "Загрузить профиль автоматизации?",
                $"Текущие настройки цели, файлов, fuse/lock-битов, операций и серийных номеров будут заменены профилем «{fileName}». " +
                "Прогресс партии начнётся заново с начального номера из профиля. Продолжить?",
                "Загрузить"))
        {
            return;
        }

        LoadProfile(path);
    }

    private bool TryBuildProfile(string profilePath, out AutomationProfile? profile, out string error)
    {
        profile = null;
        error = string.Empty;

        if (!State.TryGetFuseTargets(out var fuseValues, out error))
            return false;
        if (!State.TryGetLockTarget(out var lockValue, out error))
            return false;
        if (!State.TryCreateBatchSerialSettings(out var serial, out error))
            return false;

        var operations = new AutomationProfileOperations
        {
            WriteFlash = State.WriteFlash,
            VerifyFlash = State.VerifyFlash,
            WriteEeprom = State.WriteEeprom,
            VerifyEeprom = State.VerifyEeprom,
            WriteFuses = State.WriteFuses,
            VerifyFuses = State.VerifyFuses,
            WriteLock = State.WriteLock
        };

        if (!HasAnyOperation(operations))
        {
            error = "Не выбрано ни одной операции для автоматизации.";
            return false;
        }

        if (State.SerialEnabled && !operations.WriteFlash && !operations.VerifyFlash)
        {
            error = "Для автоподстановки серийного номера нужна запись или проверка flash.";
            return false;
        }

        string fullProfilePath;
        string profileDirectory;
        try
        {
            fullProfilePath = Path.GetFullPath(profilePath);
            profileDirectory = Path.GetDirectoryName(fullProfilePath) ?? string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Некорректный путь к файлу профиля: {profilePath}";
            return false;
        }

        var candidate = AutomationProfile.Create();
        candidate.Name = Path.GetFileNameWithoutExtension(fullProfilePath);
        candidate.Target = new AutomationProfileTarget
        {
            McuId = State.SelectedMcu.Id,
            ProgrammerId = State.SelectedProgrammer.Id,
            Port = ToNullable(State.Port),
            Baud = string.Equals(State.SelectedBaud, ProgrammerState.AutoBaudLabel, StringComparison.OrdinalIgnoreCase)
                ? null
                : ToNullable(State.SelectedBaud),
            BitClock = ToNullable(State.BitClockText)
        };
        candidate.FlashFile = ToStoredPath(State.FlashFile, profileDirectory);
        candidate.EepromFile = ToStoredPath(State.EepromFile, profileDirectory);

        candidate.Fuses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fuse in State.SelectedMcu.Fuses)
            candidate.Fuses[fuse.Key] = HexInput.ToHex(fuseValues[fuse.Key]);
        candidate.LockHex = HexInput.ToHex(lockValue);
        candidate.Operations = operations;
        candidate.Serial = new AutomationProfileSerial
        {
            Enabled = State.SerialEnabled,
            Address = HexInput.FormatAddress(serial.Address),
            Length = serial.ByteLength,
            Order = serial.Order,
            Start = State.SerialStart.Trim(),
            Step = State.SerialStep.Trim(),
            Count = serial.Count,
            OutputDirectory = ToStoredPath(State.SerialOutputDirectory, profileDirectory)
        };

        try
        {
            AutomationProfileValidator.Validate(candidate, McuDatabase.Default);
        }
        catch (AutomationProfileException ex)
        {
            error = ex.Message;
            return false;
        }

        profile = candidate;
        return true;
    }

    private static bool HasAnyOperation(AutomationProfileOperations operations) =>
        operations.WriteFlash || operations.VerifyFlash ||
        operations.WriteEeprom || operations.VerifyEeprom ||
        operations.WriteFuses || operations.VerifyFuses || operations.WriteLock;

    private static string? ToNullable(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Если файл/папка лежит рядом с профилем (на том же диске), сохраняем относительный путь.</summary>
    private static string? ToStoredPath(string? value, string profileDirectory)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        try
        {
            var fullPath = Path.GetFullPath(value.Trim());
            if (string.IsNullOrWhiteSpace(profileDirectory))
                return fullPath;

            var relative = Path.GetRelativePath(profileDirectory, fullPath);
            return Path.IsPathRooted(relative) ? fullPath : relative;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return value.Trim();
        }
    }

    private static string ResolveStoredPath(string? storedPath, string profileDirectory, string fallback)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
            return fallback;

        try
        {
            return Path.IsPathRooted(storedPath)
                ? Path.GetFullPath(storedPath)
                : Path.GetFullPath(Path.Combine(profileDirectory, storedPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return storedPath;
        }
    }

    private void SetBatchProgressToStart()
    {
        var start = HexInput.TryParseUInt64(State.SerialStart, out var parsed) && parsed <= State.SerialMaxValue
            ? parsed
            : 0UL;
        _currentSerialValue = start;
        _completedInBatch = 0;
        _serialExhausted = false;
        RaiseSerialProperties();
    }

    private void FailProfile(string title, string error)
    {
        var message = $"{title}: {error}";
        State.Status.Set(StatusKind.Error, message);
        _log.Append(message, LogLevel.Error);
    }

    // ------------------------------------------------------------------ команды

    protected override void RaiseCommandStates()
    {
        RunCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        BrowseFlashCommand.RaiseCanExecuteChanged();
        BrowseEepromCommand.RaiseCanExecuteChanged();
        BrowseOutputDirectoryCommand.RaiseCanExecuteChanged();
        ResetSerialProgressCommand.RaiseCanExecuteChanged();
        SaveProfileCommand.RaiseCanExecuteChanged();
        LoadProfileCommand.RaiseCanExecuteChanged();
    }

    protected override void OnStatePropertyChanged(string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(ProgrammerState.SerialStart):
                OnSerialStartChanged();
                break;
            case nameof(ProgrammerState.SerialLength):
                OnSerialLengthChanged();
                break;
            case nameof(ProgrammerState.SerialOrderIndex):
            case nameof(ProgrammerState.SerialCount):
            case nameof(ProgrammerState.SerialEnabled):
                RaiseSerialProperties();
                break;
            case nameof(ProgrammerState.LowTargetHex):
            case nameof(ProgrammerState.HighTargetHex):
            case nameof(ProgrammerState.ExtTargetHex):
            case nameof(ProgrammerState.LockTargetHex):
            case nameof(ProgrammerState.SelectedMcu):
                OnPropertyChanged(nameof(FuseSummaryText), nameof(LockSummaryText));
                break;
            case nameof(ProgrammerState.FlashFile):
                OnPropertyChanged(nameof(FlashFileDisplay));
                break;
            case nameof(ProgrammerState.EepromFile):
                OnPropertyChanged(nameof(EepromFileDisplay));
                break;
        }
    }

    private void RestoreBatchProgress(AppSettings settings)
    {
        var max = State.SerialMaxValue;
        var start = HexInput.TryParseUInt64(State.SerialStart, out var parsedStart) && parsedStart <= max
            ? parsedStart
            : 0UL;

        _currentSerialValue = settings.BatchSerialValue is { } saved && saved <= max ? saved : start;
        _completedInBatch = Math.Clamp(settings.BatchDevicesDone, 0, State.SerialCount);
    }

    private void OnSerialStartChanged()
    {
        if (_isRunActive)
            return;
        if (!HexInput.TryParseUInt64(State.SerialStart, out var start) || start > State.SerialMaxValue)
            return;

        _currentSerialValue = start;
        _completedInBatch = 0;
        _serialExhausted = false;
        RaiseSerialProperties();
        _requestSave?.Invoke();
    }

    private void OnSerialLengthChanged()
    {
        if (_isRunActive)
            return;

        if (_currentSerialValue > State.SerialMaxValue)
        {
            _currentSerialValue = HexInput.TryParseUInt64(State.SerialStart, out var start) && start <= State.SerialMaxValue
                ? start
                : 0UL;
            _completedInBatch = 0;
            _serialExhausted = false;
            _requestSave?.Invoke();
        }

        RaiseSerialProperties();
    }

    private void RaiseSerialProperties()
    {
        OnPropertyChanged(nameof(SerialProgressText), nameof(SerialPreviewText),
            nameof(SerialNextNumberText), nameof(CurrentSerialValue), nameof(DevicesDoneInBatch));
    }

    private string FormatSerialValue(ulong value) =>
        "0x" + value.ToString($"X{Math.Clamp(State.SerialLength, 1, 8) * 2}");

    private static string NormalizeHex(string raw) =>
        HexInput.TryParseByteLoose(raw, out var value) ? HexInput.ToHex(value) : string.IsNullOrWhiteSpace(raw) ? "—" : raw;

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

    private void BrowseOutputDirectory()
    {
        var directory = _dialogs.PickFolder("Папка для сгенерированных HEX", State.SerialOutputDirectory);
        if (string.IsNullOrWhiteSpace(directory))
            return;

        State.SerialOutputDirectory = directory;
        _log.Append($"Папка для HEX с серийными номерами: {directory}", LogLevel.Info);
        _requestSave?.Invoke();
    }

    private void ResetSerialProgress()
    {
        if (_isRunActive)
            return;

        if (!HexInput.TryParseUInt64(State.SerialStart, out var start) || start > State.SerialMaxValue)
        {
            FailPreflight(
                $"Некорректный начальный номер «{State.SerialStart}». Он должен быть числом или hex с 0x и помещаться в {State.SerialLength} байт.");
            return;
        }

        _currentSerialValue = start;
        _completedInBatch = 0;
        _serialExhausted = false;
        RaiseSerialProperties();
        _requestSave?.Invoke();

        var message = $"Прогресс партии сброшен: следующий номер {FormatSerialValue(start)}.";
        State.Status.Set(StatusKind.Info, message);
        _log.Append(message, LogLevel.Info);
    }

    private void CancelRun()
    {
        if (!_isRunActive || _cts is null || _cts.IsCancellationRequested)
            return;

        _log.Append("Запрошена отмена автоматизации…", LogLevel.Warning);
        State.Status.Set(StatusKind.Warning, "Отмена автоматизации…");
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Операция уже завершилась.
        }

        CancelCommand.RaiseCanExecuteChanged();
    }

    // ------------------------------------------------------------------ запуск

    private async Task RunAsync()
    {
        if (State.IsBusy)
            return;

        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            FailPreflight(error);
            return;
        }

        var hasFlash = State.WriteFlash || State.VerifyFlash;
        var hasEeprom = State.WriteEeprom || State.VerifyEeprom;
        var hasFuses = State.WriteFuses || State.VerifyFuses;
        var hasLock = State.WriteLock;

        if (!hasFlash && State.SerialEnabled)
        {
            FailPreflight("Включена автоподстановка серийного номера, но не выбраны запись или проверка flash.");
            return;
        }

        if (!hasFlash && !hasEeprom && !hasFuses && !hasLock)
        {
            FailPreflight("Не выбрано ни одной операции для автоматизации.");
            return;
        }

        SerialNumberSettings? batchSettings = null;
        SerialNumberSettings? serialRunSettings = null;
        if (State.SerialEnabled)
        {
            if (_serialExhausted)
            {
                FailPreflight(
                    $"Достигнут максимум {State.SerialMaxValueText}. Нажмите «Сбросить прогресс» или измените длину/начальный номер.");
                return;
            }

            if (!State.TryCreateBatchSerialSettings(out batchSettings, out error))
            {
                FailPreflight(error);
                return;
            }

            if (!State.TryCreateSerialRunSettings(_currentSerialValue, out serialRunSettings, out error))
            {
                FailPreflight(error);
                return;
            }
        }

        var fuseValues = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        if (hasFuses && !State.TryGetFuseTargets(out fuseValues, out error))
        {
            FailPreflight(error);
            return;
        }

        string? lockHex = null;
        if (hasLock)
        {
            if (!State.TryGetLockTarget(out var lockValue, out error))
            {
                FailPreflight(error);
                return;
            }

            lockHex = HexInput.ToHex(lockValue);
        }

        var request = new AutomationRequest
        {
            Target = target,
            Mcu = State.SelectedMcu,
            FlashFile = State.FlashFile,
            WriteFlash = State.WriteFlash,
            VerifyFlash = State.VerifyFlash,
            EepromFile = State.EepromFile,
            WriteEeprom = State.WriteEeprom,
            VerifyEeprom = State.VerifyEeprom,
            WriteFuses = State.WriteFuses,
            VerifyFuses = State.VerifyFuses,
            FuseValues = fuseValues,
            LockValueHex = lockHex,
            WriteLock = State.WriteLock,
            VerifyLock = State.WriteLock,
            SerialNumbers = serialRunSettings,
            SerialValue = serialRunSettings is null ? null : _currentSerialValue,
            SerialOutputDirectory = State.SerialOutputDirectory
        };

        IReadOnlyList<string> titles;
        try
        {
            titles = _automationService.GetStepTitles(request);
        }
        catch (AutomationException ex)
        {
            FailPreflight(ex.Message);
            return;
        }
        catch (Exception ex)
        {
            FailPreflight($"Ошибка подготовки автоматизации: {ex.Message}");
            return;
        }

        if (State.SerialEnabled && batchSettings is not null && _completedInBatch >= batchSettings.Count)
        {
            _completedInBatch = 0;
            _serialExhausted = false;
            RaiseSerialProperties();
        }

        PrepareSteps(titles);

        _log.Append(
            $"Запуск автоматизации: {State.SelectedMcu.DisplayName} / {State.SelectedProgrammer.DisplayName}.", LogLevel.Info);
        if (State.SerialEnabled)
        {
            _log.Append(
                $"Серийный номер {FormatSerialValue(_currentSerialValue)}: устройство {_completedInBatch + 1} из {batchSettings!.Count}.",
                LogLevel.Info);
        }

        _isRunActive = true;
        OnPropertyChanged(nameof(IsRunActive));
        CancelCommand.RaiseCanExecuteChanged();
        State.BeginBusy("Автоматизация: выполнение…");
        State.Status.Set(StatusKind.Info, "Автоматизация запущена…");

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var cts = _cts;
        var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        var progress = new DispatcherProgress<AutomationProgress>(dispatcher, HandleProgress);

        try
        {
            AutomationResult result;
            try
            {
                result = await _automationService.RunAsync(request, progress, cts.Token);
            }
            catch (OperationCanceledException)
            {
                result = new AutomationResult { Succeeded = false, Cancelled = true, Error = "Операция отменена." };
            }
            catch (Exception ex)
            {
                MarkRunningStepFailed(ex.Message);
                result = new AutomationResult { Succeeded = false, Error = $"Непредвиденная ошибка: {ex.Message}" };
            }

            ProcessResult(result, batchSettings);
        }
        catch (Exception ex)
        {
            var message = $"Ошибка автоматизации: {ex.Message}";
            MarkRunningStepFailed(message);
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
        }
        finally
        {
            _isRunActive = false;
            OnPropertyChanged(nameof(IsRunActive));
            CancelCommand.RaiseCanExecuteChanged();
            _cts?.Dispose();
            _cts = null;
            State.EndBusy();
            RaiseProgressProperties();
            _requestSave?.Invoke();
        }
    }

    private void ProcessResult(AutomationResult result, SerialNumberSettings? batchSettings)
    {
        if (result.Succeeded)
        {
            if (State.SerialEnabled && batchSettings is not null)
            {
                if (_completedInBatch < batchSettings.Count)
                    _completedInBatch++;

                if (batchSettings.Step > batchSettings.MaxValue - _currentSerialValue)
                {
                    _serialExhausted = true;
                }
                else
                {
                    _currentSerialValue += batchSettings.Step;
                }
            }

            State.RecordDeviceProgrammed();

            var message = "Автоматизация завершена успешно.";
            if (result.LockValueVerifiedHex is { } verifiedLock)
            {
                var lockState = State.SelectedMcu.Lock is { } lockProfile &&
                                HexInput.TryParseByteLoose(verifiedLock, out var verifiedLockValue)
                    ? lockProfile.DescribeState(verifiedLockValue)
                    : null;
                message += string.IsNullOrWhiteSpace(lockState)
                    ? $" Lock-биты записаны и проверены: lock={verifiedLock}."
                    : $" Защита записана и проверена: {lockState} (lock={verifiedLock}).";
            }
            if (State.SerialEnabled)
            {
                message += _serialExhausted
                    ? $" Достигнут максимум {State.SerialMaxValueText}."
                    : $" Следующий номер: {FormatSerialValue(_currentSerialValue)}.";
            }

            if (result.FlashFileUsed is not null && result.SerialValueUsed is not null)
                _log.Append($"Сгенерированная прошивка: {result.FlashFileUsed}", LogLevel.Info);

            RaiseSerialProperties();
            State.Status.Set(StatusKind.Success, message);
            _log.Append(message, LogLevel.Success);
        }
        else if (result.Cancelled)
        {
            MarkRunningStepCancelled();
            State.Status.Set(StatusKind.Warning, "Автоматизация отменена. Серийный номер не изменён.");
            _log.Append("Автоматизация отменена. Серийный номер не изменён.", LogLevel.Warning);
            RaiseSerialProperties();
        }
        else
        {
            if (result.Steps.Count > 0)
                State.RecordFailure();

            MarkRunningStepFailed(null);
            var message = $"Автоматизация остановлена: {result.Error ?? "неизвестная ошибка."}";
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
            RaiseSerialProperties();
        }

        RaiseProgressProperties();
    }

    private void PrepareSteps(IReadOnlyList<string> titles)
    {
        Steps.Clear();
        for (var i = 0; i < titles.Count; i++)
            Steps.Add(new AutomationStepViewModel(i + 1, titles[i]));
        RaiseProgressProperties();
    }

    private void HandleProgress(AutomationProgress progress)
    {
        switch (progress.Kind)
        {
            case AutomationProgressKind.StepStarted:
            {
                var step = Steps.FirstOrDefault(s => s.Number == progress.StepNumber);
                if (step is null)
                {
                    step = new AutomationStepViewModel(progress.StepNumber, progress.StepTitle);
                    Steps.Add(step);
                }

                step.MarkRunning(progress.StepTitle);
                _currentStepProgress = 0;
                _currentStepProgressVisible = false;
                _currentStepProgressEstimated = false;
                State.Status.Set(StatusKind.Info, progress.StepTitle + "…");
                State.UpdateBusyMessage(
                    $"Автоматизация: шаг {progress.StepNumber} из {progress.TotalSteps} — {progress.StepTitle}");
                _log.Append($"Шаг {progress.StepNumber} из {progress.TotalSteps}: {progress.StepTitle}", LogLevel.Info);
                if (!string.IsNullOrWhiteSpace(progress.CommandLine))
                    _log.AppendCommand(progress.CommandLine);
                RaiseProgressProperties();
                break;
            }
            case AutomationProgressKind.Output:
                _log.AppendOutput(progress.Message ?? string.Empty);
                break;
            case AutomationProgressKind.OperationProgress:
                _currentStepProgress = Math.Clamp(progress.ProgressPercent ?? 0, 0, 100);
                _currentStepProgressVisible = true;
                _currentStepProgressEstimated = progress.ProgressIsEstimated;
                State.Status.SetProgress(_currentStepProgress, _currentStepProgressEstimated);
                RaiseProgressProperties();
                break;
            case AutomationProgressKind.StepCompleted:
            {
                var step = Steps.FirstOrDefault(s => s.Number == progress.StepNumber);
                if (step is null)
                {
                    step = new AutomationStepViewModel(progress.StepNumber, progress.StepTitle);
                    Steps.Add(step);
                }

                var succeeded = progress.Succeeded == true;
                var cancelled = progress.Cancelled == true;
                step.MarkCompleted(succeeded, cancelled, progress.Duration ?? TimeSpan.Zero, progress.Message);
                _currentStepProgress = 0;
                _currentStepProgressVisible = false;
                _currentStepProgressEstimated = false;
                State.Status.ClearProgress();

                if (cancelled)
                {
                    _log.Append($"Шаг {progress.StepNumber} из {progress.TotalSteps}: {progress.StepTitle} — отменено.",
                        LogLevel.Warning);
                }
                else if (succeeded)
                {
                    _log.Append($"Шаг {progress.StepNumber} из {progress.TotalSteps}: {progress.StepTitle} — успешно.",
                        LogLevel.Success);
                }
                else
                {
                    _log.Append(
                        $"Шаг {progress.StepNumber} из {progress.TotalSteps}: {progress.StepTitle} — ошибка: {progress.Message ?? "см. журнал"}.",
                        LogLevel.Error);
                }

                RaiseProgressProperties();
                break;
            }
        }
    }

    private void MarkRunningStepFailed(string? message)
    {
        foreach (var step in Steps.Where(s => s.State == AutomationStepState.Running))
            step.MarkCompleted(false, false, TimeSpan.Zero, message);
        RaiseProgressProperties();
    }

    private void MarkRunningStepCancelled()
    {
        foreach (var step in Steps.Where(s => s.State == AutomationStepState.Running))
            step.MarkCompleted(false, true, TimeSpan.Zero, null);
        RaiseProgressProperties();
    }

    private void RaiseProgressProperties()
    {
        OnPropertyChanged(nameof(HasSteps), nameof(StepsTotal), nameof(ProgressValue), nameof(ProgressText));
    }

    private void FailPreflight(string message)
    {
        State.Status.Set(StatusKind.Error, message);
        _log.Append(message, LogLevel.Error);
    }

    private void OnCommandError(Exception ex)
    {
        var message = $"Ошибка автоматизации: {ex.Message}";
        MarkRunningStepFailed(message);
        _isRunActive = false;
        OnPropertyChanged(nameof(IsRunActive));
        CancelCommand.RaiseCanExecuteChanged();
        _cts?.Dispose();
        _cts = null;
        State.EndBusy();
        State.Status.Set(StatusKind.Error, message);
        _log.Append(message, LogLevel.Error);
    }
}
