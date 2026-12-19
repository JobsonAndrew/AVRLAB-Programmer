using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using AvrProgrammer.App.Services;
using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.App.ViewModels;

public sealed record ProgrammerOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Вариант частоты ISP-тактовой. Внутри AVRDUDE и профилей хранится период в микросекундах,
/// а пользователь выбирает частоту; преобразование выполняется здесь.
/// </summary>
public sealed record BitClockOption(string Label, string PeriodText, bool IsAuto = false, bool IsCustom = false)
{
    public override string ToString() => Label;

    public bool Matches(string? text)
    {
        var candidate = (text ?? string.Empty).Trim();
        if (IsAuto)
            return candidate.Length == 0;

        if (TryParsePeriod(candidate, out var candidatePeriod) &&
            TryParsePeriod(PeriodText, out var period))
        {
            return Math.Abs(candidatePeriod - period) <= 1e-9;
        }

        return IsCustom && string.Equals(candidate, PeriodText, StringComparison.OrdinalIgnoreCase);
    }

    public static BitClockOption CreateCustom(string periodText)
    {
        var text = (periodText ?? string.Empty).Trim();
        if (TryParsePeriod(text, out var period) && period > 0)
        {
            var frequency = 1000.0 / period;
            var value = frequency >= 1000
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.##} МГц", frequency / 1000)
                : string.Format(CultureInfo.InvariantCulture, "{0:0.##} кГц", frequency);
            return new BitClockOption(value, text, IsCustom: true);
        }

        return new BitClockOption("Некорректное значение", text, IsCustom: true);
    }

    private static bool TryParsePeriod(string text, out double value) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

/// <summary>
/// Общее изменяемое состояние приложения: цель, файлы, fuse/lock, автоматизация и серийные номера.
/// Страницы редактируют одни и те же свойства, поэтому данные не рассинхронизируются.
/// </summary>
public sealed class ProgrammerState : ObservableObject
{
    private const string AtmelIceProgrammerId = "atmelice_isp";
    private const double AtmelIceDefaultBitClockMicroseconds = 8;

    public const string AutoBaudLabel = "Авто";

    private static readonly IReadOnlyList<ProgrammerOption> BuiltInProgrammers =
    [
        new("usbasp", "USBasp"),
        new("arduino_as_isp", "Arduino as ISP"),
        new("arduino", "Arduino Bootloader (STK500 v1)"),
        new("avrisp", "AVR ISP (STK500)"),
        new("avrispmkii", "AVRISP mkII"),
        new("stk500v2", "STK500 v2"),
        new("atmelice_isp", "Atmel-ICE (ISP)"),
        new("usbtiny", "USBtinyISP"),
        new("avr109", "AVR109 / AVR911 Bootloader"),
        new("buspirate", "Bus Pirate"),
        new("pickit2", "PICkit 2"),
        new("dryrun", "Dry-run (эмуляция)")
    ];

    private McuProfile _selectedMcu;
    private ProgrammerOption _selectedProgrammer;
    private string _port;
    private string _selectedBaud;
    private string _bitClockText;
    private BitClockOption _selectedBitClock = null!;
    private bool _syncingBitClock;
    private string _avrdudePath;
    private string _configPath;
    private int _verbosity;
    private int _timeoutSeconds;

    private string _flashFile;
    private string _eepromFile;

    private readonly HashSet<string> _invalidFuseInputs = new(StringComparer.OrdinalIgnoreCase);

    private string _lowTargetHex = string.Empty;
    private string _highTargetHex = string.Empty;
    private string _extTargetHex = string.Empty;
    private string _lockTargetHex = string.Empty;
    private string _lowReadHex = "—";
    private string _highReadHex = "—";
    private string _extReadHex = "—";
    private string _lockReadHex = "—";

    private bool _writeFlash;
    private bool _verifyFlash;
    private bool _writeEeprom;
    private bool _verifyEeprom;
    private bool _writeFuses;
    private bool _verifyFuses;
    private bool _writeLock;

    private bool _serialEnabled;
    private string _serialAddress;
    private int _serialLength;
    private int _serialOrderIndex;
    private string _serialStart;
    private string _serialStep;
    private int _serialCount;
    private string _serialOutputDirectory;

    private bool _isBusy;
    private string _busyMessage = string.Empty;
    private int _sessionDevicesProgrammed;
    private int _sessionFailures;

    public ProgrammerState(AppSettings? settings = null)
    {
        settings ??= new AppSettings();
        settings.Normalize();

        Mcus = McuDatabase.Default.Profiles;

        var programmers = new List<ProgrammerOption>(BuiltInProgrammers);
        if (!programmers.Any(p => string.Equals(p.Id, settings.ProgrammerId, StringComparison.OrdinalIgnoreCase)))
            programmers.Add(new ProgrammerOption(settings.ProgrammerId, $"{settings.ProgrammerId} (вручную)"));
        Programmers = new ObservableCollection<ProgrammerOption>(programmers);

        var bauds = new List<string>
        {
            AutoBaudLabel, "9600", "19200", "38400", "57600", "115200", "230400", "250000", "500000", "1000000"
        };
        if (!string.Equals(settings.Baud, AutoBaudLabel, StringComparison.OrdinalIgnoreCase) &&
            !bauds.Contains(settings.Baud, StringComparer.OrdinalIgnoreCase))
        {
            if (int.TryParse(settings.Baud, out var customBaud) && customBaud > 0)
                bauds.Add(settings.Baud);
            else
                settings.Baud = "115200";
        }

        BaudRates = new ObservableCollection<string>(bauds);
        BitClockOptions = new ObservableCollection<BitClockOption>(CreateBitClockOptions());

        _selectedMcu = Mcus.FirstOrDefault(m => string.Equals(m.Id, settings.McuId, StringComparison.OrdinalIgnoreCase))
                        ?? Mcus[0];
        _selectedProgrammer = Programmers.FirstOrDefault(p =>
                                  string.Equals(p.Id, settings.ProgrammerId, StringComparison.OrdinalIgnoreCase))
                              ?? Programmers[0];
        _port = settings.Port;
        _selectedBaud = BaudRates.FirstOrDefault(b =>
                            string.Equals(b, settings.Baud, StringComparison.OrdinalIgnoreCase)) ?? "115200";
        _bitClockText = settings.BitClock;
        SyncBitClockSelection();
        _avrdudePath = ResolveAvrdudePath(settings.AvrdudePath);
        _configPath = AvrdudeLocator.FindConfig(_avrdudePath, settings.ConfigPath) ?? string.Empty;
        _verbosity = Math.Clamp(settings.Verbosity, 0, 2);
        _timeoutSeconds = Math.Clamp(settings.TimeoutSeconds, 1, 600);

        _flashFile = settings.FlashFile;
        _eepromFile = settings.EepromFile;

        _writeFlash = settings.WriteFlash;
        _verifyFlash = settings.VerifyFlash;
        _writeEeprom = settings.WriteEeprom;
        _verifyEeprom = settings.VerifyEeprom;
        _writeFuses = settings.WriteFuses;
        _verifyFuses = settings.VerifyFuses;
        _writeLock = settings.WriteLock;

        _serialEnabled = settings.SerialEnabled;
        _serialAddress = settings.SerialAddress;
        _serialLength = Math.Clamp(settings.SerialLength, 1, 8);
        _serialOrderIndex = Math.Clamp(settings.SerialOrderIndex, 0, 1);
        _serialStart = settings.SerialStart;
        _serialStep = settings.SerialStep;
        _serialCount = Math.Max(1, settings.SerialCount);
        _serialOutputDirectory = string.IsNullOrWhiteSpace(settings.SerialOutputDirectory)
            ? AppPaths.DefaultSerialOutputDirectory
            : settings.SerialOutputDirectory;

        InitializeFuseTargets(settings);
    }

    public IReadOnlyList<McuProfile> Mcus { get; }
    public ObservableCollection<ProgrammerOption> Programmers { get; }
    public ObservableCollection<string> BaudRates { get; }
    public IReadOnlyList<int> SerialLengthOptions { get; } = [1, 2, 3, 4, 5, 6, 7, 8];
    public IReadOnlyList<string> SerialOrderOptions { get; } = ["Little-endian (LE)", "Big-endian (BE)"];

    public StatusViewModel Status { get; } = new();

    // ---------------------------------------------------------------- цель

    public McuProfile SelectedMcu
    {
        get => _selectedMcu;
        set
        {
            if (value is null)
                return;
            if (SetProperty(ref _selectedMcu, value))
                ResetFuseTargetsForCurrentMcu();
        }
    }

    public ProgrammerOption SelectedProgrammer
    {
        get => _selectedProgrammer;
        set
        {
            if (value is not null)
                SetProperty(ref _selectedProgrammer, value);
        }
    }

    public string Port
    {
        get => _port;
        set => SetProperty(ref _port, value ?? string.Empty);
    }

    public string SelectedBaud
    {
        get => _selectedBaud;
        set
        {
            if (value is not null)
                SetProperty(ref _selectedBaud, value);
        }
    }

    public string BitClockText
    {
        get => _bitClockText;
        set
        {
            if (SetProperty(ref _bitClockText, value ?? string.Empty) && !_syncingBitClock)
                SyncBitClockSelection();
        }
    }

    /// <summary>Частоты ISP для выпадающего списка; «Авто» использует значение AVRDUDE (для Atmel-ICE — 8 мкс).</summary>
    public ObservableCollection<BitClockOption> BitClockOptions { get; }

    public BitClockOption SelectedBitClock
    {
        get => _selectedBitClock;
        set
        {
            if (value is null || ReferenceEquals(_selectedBitClock, value))
                return;

            _syncingBitClock = true;
            try
            {
                BitClockText = value.PeriodText;
            }
            finally
            {
                _syncingBitClock = false;
            }

            SetProperty(ref _selectedBitClock, value, nameof(SelectedBitClock));
        }
    }

    public string AvrdudePath
    {
        get => _avrdudePath;
        set => SetProperty(ref _avrdudePath, value ?? string.Empty);
    }

    public string ConfigPath
    {
        get => _configPath;
        set => SetProperty(ref _configPath, value ?? string.Empty);
    }

    public int Verbosity
    {
        get => _verbosity;
        set => SetProperty(ref _verbosity, Math.Clamp(value, 0, 2));
    }

    public int TimeoutSeconds
    {
        get => _timeoutSeconds;
        set => SetProperty(ref _timeoutSeconds, Math.Clamp(value, 1, 600));
    }

    // -------------------------------------------------------------- файлы

    public string FlashFile
    {
        get => _flashFile;
        set => SetProperty(ref _flashFile, value ?? string.Empty);
    }

    public string EepromFile
    {
        get => _eepromFile;
        set => SetProperty(ref _eepromFile, value ?? string.Empty);
    }

    // ------------------------------------------------------- fuse/lock байты

    public string LowTargetHex
    {
        get => _lowTargetHex;
        set => SetProperty(ref _lowTargetHex, value ?? string.Empty);
    }

    public string HighTargetHex
    {
        get => _highTargetHex;
        set => SetProperty(ref _highTargetHex, value ?? string.Empty);
    }

    public string ExtTargetHex
    {
        get => _extTargetHex;
        set => SetProperty(ref _extTargetHex, value ?? string.Empty);
    }

    public string LockTargetHex
    {
        get => _lockTargetHex;
        set => SetProperty(ref _lockTargetHex, value ?? string.Empty);
    }

    public string LowReadHex
    {
        get => _lowReadHex;
        set => SetProperty(ref _lowReadHex, value ?? "—");
    }

    public string HighReadHex
    {
        get => _highReadHex;
        set => SetProperty(ref _highReadHex, value ?? "—");
    }

    public string ExtReadHex
    {
        get => _extReadHex;
        set => SetProperty(ref _extReadHex, value ?? "—");
    }

    public string LockReadHex
    {
        get => _lockReadHex;
        set => SetProperty(ref _lockReadHex, value ?? "—");
    }

    // ---------------------------------------------------- флаги автоматизации

    public bool WriteFlash
    {
        get => _writeFlash;
        set => SetProperty(ref _writeFlash, value);
    }

    public bool VerifyFlash
    {
        get => _verifyFlash;
        set => SetProperty(ref _verifyFlash, value);
    }

    public bool WriteEeprom
    {
        get => _writeEeprom;
        set => SetProperty(ref _writeEeprom, value);
    }

    public bool VerifyEeprom
    {
        get => _verifyEeprom;
        set => SetProperty(ref _verifyEeprom, value);
    }

    public bool WriteFuses
    {
        get => _writeFuses;
        set => SetProperty(ref _writeFuses, value);
    }

    public bool VerifyFuses
    {
        get => _verifyFuses;
        set => SetProperty(ref _verifyFuses, value);
    }

    public bool WriteLock
    {
        get => _writeLock;
        set
        {
            if (SetProperty(ref _writeLock, value))
                OnPropertyChanged(nameof(LockEffectiveDescription));
        }
    }

    public string LockEffectiveDescription =>
        WriteLock
            ? "lock будет записан и сразу проверен. После этого чтение flash/EEPROM может стать недоступно."
            : "lock не изменяется. Защиту можно включить галочкой выше.";

    // ---------------------------------------------------------- серийный номер

    public bool SerialEnabled
    {
        get => _serialEnabled;
        set => SetProperty(ref _serialEnabled, value);
    }

    public string SerialAddress
    {
        get => _serialAddress;
        set => SetProperty(ref _serialAddress, value ?? string.Empty);
    }

    public int SerialLength
    {
        get => _serialLength;
        set
        {
            if (SetProperty(ref _serialLength, Math.Clamp(value, 1, 8)))
            {
                OnPropertyChanged(nameof(SerialMaxValue));
                OnPropertyChanged(nameof(SerialMaxValueText));
            }
        }
    }

    public int SerialOrderIndex
    {
        get => _serialOrderIndex;
        set
        {
            if (SetProperty(ref _serialOrderIndex, Math.Clamp(value, 0, 1)))
                OnPropertyChanged(nameof(SerialOrder));
        }
    }

    public SerialByteOrder SerialOrder =>
        SerialOrderIndex == 1 ? SerialByteOrder.BigEndian : SerialByteOrder.LittleEndian;

    public ulong SerialMaxValue => SerialLength >= 8 ? ulong.MaxValue : (1UL << (8 * Math.Clamp(SerialLength, 1, 8))) - 1;

    public string SerialMaxValueText => "0x" + SerialMaxValue.ToString($"X{Math.Clamp(SerialLength, 1, 8) * 2}");

    public string SerialStart
    {
        get => _serialStart;
        set => SetProperty(ref _serialStart, value ?? string.Empty);
    }

    public string SerialStep
    {
        get => _serialStep;
        set => SetProperty(ref _serialStep, value ?? string.Empty);
    }

    public int SerialCount
    {
        get => _serialCount;
        set => SetProperty(ref _serialCount, Math.Max(1, value));
    }

    public string SerialOutputDirectory
    {
        get => _serialOutputDirectory;
        set => SetProperty(ref _serialOutputDirectory, value ?? string.Empty);
    }

    // -------------------------------------------------------- занятость/статистика

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(IsNotBusy));
        }
    }

    public bool IsNotBusy => !IsBusy;

    public string BusyMessage
    {
        get => _busyMessage;
        private set => SetProperty(ref _busyMessage, value ?? string.Empty);
    }

    public int SessionDevicesProgrammed
    {
        get => _sessionDevicesProgrammed;
        private set => SetProperty(ref _sessionDevicesProgrammed, value);
    }

    public int SessionFailures
    {
        get => _sessionFailures;
        private set => SetProperty(ref _sessionFailures, value);
    }

    public void BeginBusy(string message)
    {
        BusyMessage = message;
        IsBusy = true;
        Status.ClearProgress();
    }

    public void EndBusy()
    {
        IsBusy = false;
        BusyMessage = string.Empty;
        Status.ClearProgress();
    }

    public void UpdateBusyMessage(string message)
    {
        if (IsBusy)
            BusyMessage = message;
    }

    public void RecordDeviceProgrammed()
    {
        SessionDevicesProgrammed++;
    }

    public void RecordFailure()
    {
        SessionFailures++;
    }

    // ------------------------------------------------------------ fuse-хелперы

    /// <summary>Отмечает, что текстовое поле fuse/lock содержит незавершённое или некорректное значение.</summary>
    public void SetFuseInputValid(string key, bool valid)
    {
        if (valid)
            _invalidFuseInputs.Remove(key);
        else
            _invalidFuseInputs.Add(key);
    }

    public bool IsFuseInputValid(string key) => !_invalidFuseInputs.Contains(key);

    public void SetFuseTargetValue(string key, byte value)
    {
        var hex = HexInput.ToHex(value);
        _invalidFuseInputs.Remove(key);
        switch (key.ToLowerInvariant())
        {
            case AvrMemory.Low:
                LowTargetHex = hex;
                break;
            case AvrMemory.High:
                HighTargetHex = hex;
                break;
            case AvrMemory.Extended:
                ExtTargetHex = hex;
                break;
            case AvrMemory.Lock:
                LockTargetHex = hex;
                break;
        }
    }

    public string GetFuseTargetHex(string key) => key.ToLowerInvariant() switch
    {
        AvrMemory.Low => LowTargetHex,
        AvrMemory.High => HighTargetHex,
        AvrMemory.Extended => ExtTargetHex,
        AvrMemory.Lock => LockTargetHex,
        _ => string.Empty
    };

    public string GetFuseReadHex(string key) => key.ToLowerInvariant() switch
    {
        AvrMemory.Low => LowReadHex,
        AvrMemory.High => HighReadHex,
        AvrMemory.Extended => ExtReadHex,
        AvrMemory.Lock => LockReadHex,
        _ => "—"
    };

    public void SetFuseReadValue(string key, byte value)
    {
        var hex = HexInput.ToHex(value);
        switch (key.ToLowerInvariant())
        {
            case AvrMemory.Low:
                LowReadHex = hex;
                break;
            case AvrMemory.High:
                HighReadHex = hex;
                break;
            case AvrMemory.Extended:
                ExtReadHex = hex;
                break;
            case AvrMemory.Lock:
                LockReadHex = hex;
                break;
        }
    }

    public void ClearFuseReadValues()
    {
        LowReadHex = "—";
        HighReadHex = "—";
        ExtReadHex = "—";
        LockReadHex = "—";
    }

    public void ResetFuseTargetsForCurrentMcu()
    {
        _invalidFuseInputs.Clear();
        foreach (var fuse in _selectedMcu.Fuses)
            SetFuseTargetValue(fuse.Key, fuse.DefaultValue);

        if (_selectedMcu.FindFuse(AvrMemory.Extended) is null)
            ExtTargetHex = string.Empty;

        LockTargetHex = HexInput.ToHex(_selectedMcu.Lock?.DefaultValue ?? 0xFF);
        ClearFuseReadValues();
    }

    public bool TryGetFuseTargets(out Dictionary<string, byte> values, out string error, bool includeLock = false)
    {
        values = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        foreach (var fuse in _selectedMcu.Fuses)
        {
            if (!IsFuseInputValid(fuse.Key))
            {
                error = $"{fuse.Title}: в поле осталось некорректное значение. Исправьте его на странице «Фьюзы и защита».";
                return false;
            }

            if (!HexInput.TryParseByteLoose(GetFuseTargetHex(fuse.Key), out var value))
            {
                error = $"{fuse.Title}: некорректное значение «{GetFuseTargetHex(fuse.Key)}». Введите байт в hex, например 0x62.";
                return false;
            }

            values[fuse.Key] = value;
        }

        if (includeLock && _selectedMcu.Lock is not null)
        {
            if (!TryGetLockTarget(out var lockValue, out error))
                return false;
            values[AvrMemory.Lock] = lockValue;
        }

        return true;
    }

    public bool TryGetLockTarget(out byte value, out string error)
    {
        value = 0;
        error = string.Empty;

        if (_selectedMcu.Lock is null)
        {
            error = $"У профиля {_selectedMcu.DisplayName} не описан lock-байт.";
            return false;
        }

        if (!IsFuseInputValid(AvrMemory.Lock))
        {
            error = "Lock bits: в поле осталось некорректное значение. Исправьте его на странице «Фьюзы и защита».";
            return false;
        }

        if (!HexInput.TryParseByteLoose(LockTargetHex, out value))
        {
            error = $"Lock bits: некорректное значение «{LockTargetHex}». Введите байт в hex, например 0xFC.";
            return false;
        }

        return true;
    }

    // -------------------------------------------------------- серийный номер: парсинг

    public bool TryParseSerialAddress(out uint address, out string error)
    {
        address = 0;
        error = string.Empty;
        if (!HexInput.TryParseUInt32(SerialAddress, out address))
        {
            error = $"Некорректный адрес серийного номера «{SerialAddress}». Пример: 0x0100 или 256.";
            return false;
        }

        return true;
    }

    public bool TryCreateSerialRunSettings(ulong value, out SerialNumberSettings settings, out string error)
    {
        settings = null!;
        error = string.Empty;

        if (!TryParseSerialAddress(out var address, out error))
            return false;

        if (SerialLength is < 1 or > 8)
        {
            error = "Длина серийного номера должна быть от 1 до 8 байт.";
            return false;
        }

        if (value > SerialMaxValue)
        {
            error = $"Серийный номер 0x{value:X} не помещается в {SerialLength} байт (максимум {SerialMaxValueText}).";
            return false;
        }

        settings = new SerialNumberSettings(address, SerialLength, SerialOrder, value, 1, 1);
        return true;
    }

    public bool TryCreateBatchSerialSettings(out SerialNumberSettings settings, out string error)
    {
        settings = null!;
        error = string.Empty;

        if (!TryParseSerialAddress(out var address, out error))
            return false;

        if (!HexInput.TryParseUInt64(SerialStart, out var start))
        {
            error = $"Некорректный начальный номер «{SerialStart}». Используйте число или hex с 0x.";
            return false;
        }

        if (!HexInput.TryParseUInt64(SerialStep, out var step))
        {
            error = $"Некорректный шаг «{SerialStep}». Используйте число или hex с 0x.";
            return false;
        }

        if (SerialLength is < 1 or > 8)
        {
            error = "Длина серийного номера должна быть от 1 до 8 байт.";
            return false;
        }

        if (SerialCount < 1)
        {
            error = "Количество устройств в партии должно быть не меньше 1.";
            return false;
        }

        var candidate = new SerialNumberSettings(address, SerialLength, SerialOrder, start, step, SerialCount);
        try
        {
            candidate.Validate();
        }
        catch (SerialNumberException ex)
        {
            error = ex.Message;
            return false;
        }

        settings = candidate;
        return true;
    }

    // ----------------------------------------------------------- цель AVRDUDE

    public bool TryCreateTarget(out AvrdudeTarget? target, out string error)
    {
        target = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(AvrdudePath) || !File.Exists(AvrdudePath))
        {
            error = "avrdude.exe не найден. Укажите путь к нему на странице «Настройки».";
            return false;
        }

        if (string.IsNullOrWhiteSpace(ConfigPath) || !File.Exists(ConfigPath))
        {
            error = "avrdude.conf не найден. Укажите путь к конфигурации на странице «Настройки».";
            return false;
        }

        if (SelectedProgrammer is null || string.IsNullOrWhiteSpace(SelectedProgrammer.Id))
        {
            error = "Не выбран программатор.";
            return false;
        }

        int? baud = null;
        if (!string.Equals(SelectedBaud, AutoBaudLabel, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(SelectedBaud))
        {
            if (!int.TryParse(SelectedBaud, out var parsedBaud) || parsedBaud <= 0)
            {
                error = $"Некорректная скорость «{SelectedBaud}».";
                return false;
            }

            baud = parsedBaud;
        }

        double? bitClock = null;
        if (!string.IsNullOrWhiteSpace(BitClockText))
        {
            if (!HexInput.TryParseDouble(BitClockText, out var parsedClock) || parsedClock <= 0)
            {
                error = $"Некорректное значение частоты ISP «{BitClockText}». Выберите частоту из списка.";
                return false;
            }

            bitClock = parsedClock;
        }

        // AVRDUDE для Atmel-ICE по умолчанию использует период 125 мкс (8 кГц):
        // чтение/запись 32 КБ не укладываются в разумный таймаут. Если пользователь
        // не задал период явно, применяем безопасные 8 мкс (125 кГц).
        if (bitClock is null &&
            string.Equals(SelectedProgrammer.Id, AtmelIceProgrammerId, StringComparison.OrdinalIgnoreCase))
        {
            bitClock = AtmelIceDefaultBitClockMicroseconds;
        }

        target = new AvrdudeTarget
        {
            ExecutablePath = AvrdudePath,
            ConfigPath = ConfigPath,
            PartId = SelectedMcu.Id,
            Programmer = SelectedProgrammer.Id,
            Port = string.IsNullOrWhiteSpace(Port) ? null : Port.Trim(),
            BaudRate = baud,
            BitClockMicroseconds = bitClock,
            FlashSizeBytes = SelectedMcu.FlashSize,
            EepromSizeBytes = SelectedMcu.EepromSize,
            Verbosity = Math.Clamp(Verbosity, 0, 2),
            Timeout = TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 1, 600))
        };
        return true;
    }

    private static IEnumerable<BitClockOption> CreateBitClockOptions() =>
    [
        new("Авто", string.Empty, IsAuto: true),
        new("2 МГц", "0.5"),
        new("1 МГц", "1"),
        new("500 кГц", "2"),
        new("250 кГц", "4"),
        new("125 кГц", "8"),
        new("62.5 кГц", "16"),
        new("31.25 кГц", "32"),
        new("15.625 кГц", "64"),
        new("8 кГц", "125")
    ];

    /// <summary>Синхронизирует выбранную частоту с периодом, который хранится в настройках и профилях.</summary>
    private void SyncBitClockSelection()
    {
        var text = (BitClockText ?? string.Empty).Trim();
        var option = BitClockOptions.FirstOrDefault(o => !o.IsCustom && o.Matches(text));
        if (option is null)
        {
            var custom = BitClockOptions.FirstOrDefault(o => o.IsCustom);
            if (custom is null || !custom.Matches(text))
            {
                if (custom is not null)
                    BitClockOptions.Remove(custom);
                custom = BitClockOption.CreateCustom(text);
                BitClockOptions.Add(custom);
            }

            option = custom;
        }
        else
        {
            var custom = BitClockOptions.FirstOrDefault(o => o.IsCustom);
            if (custom is not null)
                BitClockOptions.Remove(custom);
        }

        SetProperty(ref _selectedBitClock, option, nameof(SelectedBitClock));
    }

    private void InitializeFuseTargets(AppSettings settings)
    {
        var profile = _selectedMcu;
        _lowTargetHex = InitialFuseValue(profile.FindFuse(AvrMemory.Low), settings.LowFuseHex);
        _highTargetHex = InitialFuseValue(profile.FindFuse(AvrMemory.High), settings.HighFuseHex);
        _extTargetHex = InitialFuseValue(profile.FindFuse(AvrMemory.Extended), settings.ExtFuseHex);
        _lockTargetHex = HexInput.TryParseByteLoose(settings.LockTargetHex, out var lockValue)
            ? HexInput.ToHex(lockValue)
            : HexInput.ToHex(profile.Lock?.DefaultValue ?? 0xFF);

        _lowReadHex = "—";
        _highReadHex = "—";
        _extReadHex = "—";
        _lockReadHex = "—";
    }

    private static string InitialFuseValue(FuseByteProfile? fuse, string? savedHex)
    {
        if (fuse is null)
            return string.Empty;
        return HexInput.TryParseByteLoose(savedHex, out var value)
            ? HexInput.ToHex(value)
            : HexInput.ToHex(fuse.DefaultValue);
    }

    private static string ResolveAvrdudePath(string savedPath)
    {
        if (!string.IsNullOrWhiteSpace(savedPath) && File.Exists(savedPath))
            return Path.GetFullPath(savedPath);

        return AvrdudeLocator.FindExecutable(AppContext.BaseDirectory) ?? string.Empty;
    }
}
