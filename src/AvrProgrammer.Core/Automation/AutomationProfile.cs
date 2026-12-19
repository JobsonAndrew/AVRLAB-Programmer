using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.Core.Automation;

/// <summary>Версия и идентификатор формата файла профиля автоматизации.</summary>
public static class AutomationProfileFormat
{
    public const string Schema = "avrlabprogrammer.automation";
    public const string LegacySchema = "avrprogrammer.automation";
    public const int Version = 1;

    public static bool IsSupportedSchema(string? schema) =>
        string.Equals(schema, Schema, StringComparison.Ordinal) ||
        string.Equals(schema, LegacySchema, StringComparison.Ordinal);
}

public sealed class AutomationProfileException : Exception
{
    public AutomationProfileException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>Сохраняемая конфигурация задания автоматизации (без прогресса партии и путей к AVRDUDE).</summary>
public sealed class AutomationProfile
{
    public string Schema { get; set; } = string.Empty;
    public int Version { get; set; }
    public string? Name { get; set; }
    public DateTimeOffset SavedAtUtc { get; set; }
    public AutomationProfileTarget Target { get; set; } = new();
    public string? FlashFile { get; set; }
    public string? EepromFile { get; set; }
    public Dictionary<string, string> Fuses { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? LockHex { get; set; }
    public AutomationProfileOperations Operations { get; set; } = new();
    public AutomationProfileSerial Serial { get; set; } = new();

    public static AutomationProfile Create() => new()
    {
        Schema = AutomationProfileFormat.Schema,
        Version = AutomationProfileFormat.Version,
        SavedAtUtc = DateTimeOffset.UtcNow
    };
}

public sealed class AutomationProfileTarget
{
    public string McuId { get; set; } = string.Empty;
    public string ProgrammerId { get; set; } = string.Empty;
    public string? Port { get; set; }
    /// <summary>Пустое значение или null означает автоматическую скорость.</summary>
    public string? Baud { get; set; }
    public string? BitClock { get; set; }
}

public sealed class AutomationProfileOperations
{
    public bool WriteFlash { get; set; }
    public bool VerifyFlash { get; set; }
    public bool WriteEeprom { get; set; }
    public bool VerifyEeprom { get; set; }
    public bool WriteFuses { get; set; }
    public bool VerifyFuses { get; set; }
    public bool WriteLock { get; set; }
}

public sealed class AutomationProfileSerial
{
    public bool Enabled { get; set; }
    public string Address { get; set; } = "0x0100";
    public int Length { get; set; } = 4;
    public SerialByteOrder Order { get; set; } = SerialByteOrder.LittleEndian;
    public string Start { get; set; } = "1";
    public string Step { get; set; } = "1";
    public int Count { get; set; } = 1;
    public string? OutputDirectory { get; set; }
}

public static class AutomationProfileSerializer
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static string Serialize(AutomationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            return JsonSerializer.Serialize(profile, Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            throw new AutomationProfileException($"Не удалось сериализовать профиль автоматизации: {ex.Message}", ex);
        }
    }

    public static AutomationProfile Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new AutomationProfileException("Файл профиля пуст.");

        AutomationProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<AutomationProfile>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new AutomationProfileException($"Файл не является корректным JSON-профилем: {ex.Message}", ex);
        }

        if (profile is null)
            throw new AutomationProfileException("Не удалось прочитать профиль автоматизации.");

        ValidateEnvelope(profile);
        return profile;
    }

    public static void Save(AutomationProfile profile, string path)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(path))
            throw new AutomationProfileException("Не указан путь для сохранения профиля.");

        try
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(fullPath, Serialize(profile), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (AutomationProfileException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new AutomationProfileException($"Не удалось сохранить профиль «{path}»: {ex.Message}", ex);
        }
    }

    public static AutomationProfile Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new AutomationProfileException("Не указан путь к файлу профиля.");

        try
        {
            var json = File.ReadAllText(path);
            return Deserialize(json);
        }
        catch (AutomationProfileException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new AutomationProfileException($"Не удалось прочитать профиль «{path}»: {ex.Message}", ex);
        }
    }

    private static void ValidateEnvelope(AutomationProfile profile)
    {
        if (!AutomationProfileFormat.IsSupportedSchema(profile.Schema))
            throw new AutomationProfileException(
                "Файл не является профилем автоматизации AVRLAB Programmer: отсутствует или неверно поле schema.");

        if (profile.Version != AutomationProfileFormat.Version)
        {
            throw new AutomationProfileException(profile.Version > AutomationProfileFormat.Version
                ? $"Профиль создан более новой версией приложения (версия {profile.Version}, поддерживается {AutomationProfileFormat.Version})."
                : $"Неподдерживаемая версия профиля автоматизации: {profile.Version}.");
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>Семантическая проверка загруженного или собранного профиля до применения к состоянию.</summary>
public static class AutomationProfileValidator
{
    public static void Validate(AutomationProfile profile, McuDatabase database)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(database);

        if (!AutomationProfileFormat.IsSupportedSchema(profile.Schema))
            throw new AutomationProfileException(
                "Файл не является профилем автоматизации AVRLAB Programmer: отсутствует или неверно поле schema.");

        if (profile.Version != AutomationProfileFormat.Version)
            throw new AutomationProfileException(
                $"Неподдерживаемая версия профиля автоматизации: {profile.Version}.");

        if (profile.Target is null)
            throw new AutomationProfileException("В профиле отсутствует раздел target.");
        if (string.IsNullOrWhiteSpace(profile.Target.McuId))
            throw new AutomationProfileException("В профиле не указан микроконтроллер (target.mcuId).");

        var mcu = database.Find(profile.Target.McuId)
                  ?? throw new AutomationProfileException(
                      $"Микроконтроллер «{profile.Target.McuId}» не найден среди профилей приложения.");
        if (string.IsNullOrWhiteSpace(profile.Target.ProgrammerId))
            throw new AutomationProfileException("В профиле не указан программатор (target.programmerId).");

        if (!string.IsNullOrWhiteSpace(profile.Target.Baud) &&
            (!int.TryParse(profile.Target.Baud.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var baud) || baud <= 0))
        {
            throw new AutomationProfileException($"Некорректная скорость «{profile.Target.Baud}» в профиле.");
        }

        if (!string.IsNullOrWhiteSpace(profile.Target.BitClock) &&
            (!TryParseDouble(profile.Target.BitClock, out var bitClock) || bitClock <= 0))
        {
            throw new AutomationProfileException($"Некорректный битовый период «{profile.Target.BitClock}» в профиле.");
        }

        if (profile.Operations is null)
            throw new AutomationProfileException("В профиле отсутствует раздел operations.");

        var operations = profile.Operations;
        if (!operations.WriteFlash && !operations.VerifyFlash &&
            !operations.WriteEeprom && !operations.VerifyEeprom &&
            !operations.WriteFuses && !operations.VerifyFuses && !operations.WriteLock)
        {
            throw new AutomationProfileException("В профиле не выбрано ни одной операции.");
        }

        ValidateFuses(profile, mcu);
        ValidateLock(profile, mcu);
        ValidateSerial(profile, mcu, operations);
    }

    private static void ValidateFuses(AutomationProfile profile, McuProfile mcu)
    {
        if (profile.Fuses is null)
            throw new AutomationProfileException("В профиле отсутствует раздел fuses.");

        var supplied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in profile.Fuses)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                throw new AutomationProfileException("В профиле есть fuse-байт с пустым именем.");
            if (string.Equals(pair.Key, AvrMemory.Lock, StringComparison.OrdinalIgnoreCase))
                throw new AutomationProfileException("Lock-байт должен храниться в поле lockHex, а не в fuses.");
            if (!supplied.TryAdd(pair.Key, pair.Value))
                throw new AutomationProfileException($"Fuse-байт «{pair.Key}» указан в профиле дважды.");
        }

        foreach (var fuse in mcu.Fuses)
        {
            if (!supplied.Remove(fuse.Key, out var raw))
                throw new AutomationProfileException($"В профиле отсутствует значение {fuse.Key} для {mcu.DisplayName}.");
            if (!TryParseByte(raw, out _))
                throw new AutomationProfileException($"{fuse.Title}: некорректное значение «{raw}».");
        }

        if (supplied.Count > 0)
        {
            var extra = supplied.Keys.First();
            throw new AutomationProfileException($"У профиля {mcu.DisplayName} нет fuse-байта «{extra}».");
        }
    }

    private static void ValidateLock(AutomationProfile profile, McuProfile mcu)
    {
        var lockProfile = mcu.Lock
                          ?? throw new AutomationProfileException($"У профиля {mcu.DisplayName} не описан lock-байт.");
        if (!TryParseByte(profile.LockHex, out var lockValue))
            throw new AutomationProfileException($"Lock bits: некорректное значение «{profile.LockHex}».");

        foreach (var bit in lockProfile.Bits.Where(b => b.IsReserved))
        {
            if ((lockValue & (1 << bit.Bit)) == 0)
            {
                throw new AutomationProfileException(
                    $"Lock bits: зарезервированный бит {bit.Bit} должен быть равен 1 (значение 0x{lockValue:X2}).");
            }
        }

        if (lockProfile.GetLevel(lockValue) == LockProtectionLevel.Reserved)
        {
            throw new AutomationProfileException(
                "Lock bits: недопустимая комбинация LB2=0, LB1=1. Допустимы 0xFF, 0xFE или 0xFC.");
        }
    }

    private static void ValidateSerial(AutomationProfile profile, McuProfile mcu, AutomationProfileOperations operations)
    {
        if (profile.Serial is null)
            throw new AutomationProfileException("В профиле отсутствует раздел serial.");

        var serial = profile.Serial;
        if (!TryParseUInt32(serial.Address, out var address))
            throw new AutomationProfileException($"Серийные номера: некорректный адрес «{serial.Address}».");
        if (serial.Length is < 1 or > 8)
            throw new AutomationProfileException("Серийные номера: длина должна быть от 1 до 8 байт.");
        if (!Enum.IsDefined(serial.Order))
            throw new AutomationProfileException("Серийные номера: неизвестный порядок байтов.");
        if (!TryParseUInt64(serial.Start, out var start))
            throw new AutomationProfileException($"Серийные номера: некорректный начальный номер «{serial.Start}».");
        if (!TryParseUInt64(serial.Step, out var step))
            throw new AutomationProfileException($"Серийные номера: некорректный шаг «{serial.Step}».");
        if (serial.Count < 1)
            throw new AutomationProfileException("Серийные номера: количество устройств должно быть не меньше 1.");

        try
        {
            new SerialNumberSettings(address, serial.Length, serial.Order, start, step, serial.Count).Validate();
        }
        catch (SerialNumberException ex)
        {
            throw new AutomationProfileException($"Серийные номера: {ex.Message}");
        }

        if (!serial.Enabled)
            return;

        if (!operations.WriteFlash && !operations.VerifyFlash)
        {
            throw new AutomationProfileException(
                "Автоподстановка серийного номера включена, но в профиле нет записи или проверки flash.");
        }

        var rangeEnd = (ulong)address + (uint)serial.Length - 1;
        if (rangeEnd >= (uint)mcu.FlashSize)
            throw new AutomationProfileException(
                $"Серийные номера: область 0x{address:X}…0x{rangeEnd:X} выходит за пределы flash {mcu.DisplayName}.");
    }

    private static bool TryParseByte(string? text, out byte value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var token = text.Trim();
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            token = token[2..];
        return token.Length is >= 1 and <= 2 &&
               byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseUInt64(string? text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var token = text.Trim().Replace("_", string.Empty);
        return token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(token[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            : ulong.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseUInt32(string? text, out uint value)
    {
        value = 0;
        if (!TryParseUInt64(text, out var parsed) || parsed > uint.MaxValue)
            return false;

        value = (uint)parsed;
        return true;
    }

    private static bool TryParseDouble(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
