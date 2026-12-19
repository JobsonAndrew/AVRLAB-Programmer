namespace AvrProgrammer.Core.Models;

/// <summary>Описание одного бита fuse/lock-байта.</summary>
public sealed record FuseBitProfile(int Bit, string Name, string Description, bool IsReserved = false);

/// <summary>Описание fuse-байта: lfuse, hfuse, efuse или lock.</summary>
public class FuseByteProfile
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string Description { get; init; } = string.Empty;
    public byte DefaultValue { get; init; }
    public IReadOnlyList<FuseBitProfile> Bits { get; init; } = [];

    public bool HasBit(int bit) => Bits.Any(b => b.Bit == bit);

    public FuseBitProfile? GetBit(int bit) => Bits.FirstOrDefault(b => b.Bit == bit);

    /// <summary>Биты в порядке от старшего к младшему — так удобнее показывать в UI.</summary>
    public IEnumerable<FuseBitProfile> DisplayBits => Bits.OrderByDescending(b => b.Bit);

    /// <summary>Fuse-биты инверсны: «запрограммирован» означает 0.</summary>
    public static bool IsProgrammed(byte value, int bit) => (value & (1 << bit)) == 0;

    public static byte SetProgrammed(byte value, int bit, bool programmed) =>
        programmed ? (byte)(value & ~(1 << bit)) : (byte)(value | (1 << bit));

    public override string ToString() => $"{Key} = 0x{DefaultValue:X2}";
}

public enum LockProtectionLevel
{
    Unlocked,
    WriteProtected,
    ReadProtected,
    Reserved,
    /// <summary>LB не включены, но ограничены BLB-биты загрузочного/прикладного сектора.</summary>
    PartialProtected
}

public sealed record LockPreset(string Name, byte Value, string Description, LockProtectionLevel Level)
{
    public string Hex => $"0x{Value:X2}";
}

/// <summary>Байт lock с предустановками режимов защиты.</summary>
public sealed class LockProfile : FuseByteProfile
{
    public required IReadOnlyList<LockPreset> Presets { get; init; }

    public LockProtectionLevel GetLevel(byte value)
    {
        var lb = value & 0x03;
        // LB1 — бит 0, LB2 — бит 1.
        var level = lb switch
        {
            0x03 => LockProtectionLevel.Unlocked,       // LB2=1, LB1=1
            0x02 => LockProtectionLevel.WriteProtected, // LB2=1, LB1=0
            0x00 => LockProtectionLevel.ReadProtected,  // LB2=0, LB1=0
            _ => LockProtectionLevel.Reserved            // LB2=0, LB1=1
        };

        // LB не включены, но BLB0/BLB1 уже ограничивают SPM/LPM-доступ.
        if (level == LockProtectionLevel.Unlocked && (value & 0x3C) != 0x3C)
            return LockProtectionLevel.PartialProtected;

        return level;
    }

    public LockPreset? FindPreset(byte value) => Presets.FirstOrDefault(p => p.Value == value);

    public string DescribeState(byte value)
    {
        var lb = value & 0x03;
        if (lb == 0x01)
            return "Недопустимая комбинация LB2:0 / LB1:1";

        var preset = FindPreset(value);
        if (preset is not null && preset.Level == LockProtectionLevel.PartialProtected)
            return preset.Name;

        var boot = DescribeBootProtection(value);
        var lbText = lb switch
        {
            0x02 => "Запись запрещена",
            0x00 => "Полная защита",
            _ => "Защита снята"
        };

        if (lb == 0x03)
            return string.IsNullOrEmpty(boot) ? lbText : boot;
        return string.IsNullOrEmpty(boot) ? lbText : $"{lbText}; {boot}";
    }

    private static string DescribeBootProtection(byte value)
    {
        var boot = (value >> 4) & 0x03;
        var app = (value >> 2) & 0x03;
        if (boot == 0x03 && app == 0x03)
            return string.Empty;

        if (boot == app)
        {
            return boot switch
            {
                0x02 => "Boot+App: запрет записи",
                0x01 => "Boot+App: запрет чтения",
                0x00 => "Boot+App: запрет чтения и записи",
                _ => string.Empty
            };
        }

        var bootText = boot switch
        {
            0x02 => "Boot: запрет записи",
            0x01 => "Boot: запрет чтения",
            0x00 => "Boot: запрет чтения и записи",
            _ => string.Empty
        };
        var appText = app switch
        {
            0x02 => "App: запрет записи",
            0x01 => "App: запрет чтения",
            0x00 => "App: запрет чтения и записи",
            _ => string.Empty
        };
        return string.Join("; ", new[] { bootText, appText }.Where(t => !string.IsNullOrEmpty(t)));
    }
}

public sealed class FusePreset
{
    public required string Name { get; init; }
    public string Description { get; init; } = string.Empty;
    public required IReadOnlyDictionary<string, byte> Values { get; init; }

    public string Summary => string.Join("  ·  ", Values.Select(kv => $"{kv.Key}=0x{kv.Value:X2}"));

    public override string ToString() => Name;
}

/// <summary>Профиль микроконтроллера AVR.</summary>
public sealed class McuProfile
{
    /// <summary>Идентификатор для AVRDUDE (-p), например m328p.</summary>
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string Family { get; init; } = string.Empty;
    public int FlashSize { get; init; }
    public int EepromSize { get; init; }
    public string Signature { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public IReadOnlyList<FuseByteProfile> Fuses { get; init; } = [];
    public LockProfile? Lock { get; init; }
    public IReadOnlyList<FusePreset> FusePresets { get; init; } = [];

    public bool HasEeprom => EepromSize > 0;

    public IEnumerable<FuseByteProfile> FuseBytes => Lock is null ? Fuses : Fuses.Append(Lock);

    public FuseByteProfile? FindFuse(string key) =>
        Fuses.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase)) ??
        (string.Equals(key, AvrMemory.Lock, StringComparison.OrdinalIgnoreCase) ? Lock : null);

    public override string ToString() => DisplayName;
}

/// <summary>Имена областей памяти в AVRDUDE и их отображаемые названия.</summary>
public static class AvrMemory
{
    public const string Low = "lfuse";
    public const string High = "hfuse";
    public const string Extended = "efuse";
    public const string Lock = "lock";
    public const string Flash = "flash";
    public const string Eeprom = "eeprom";
    public const string Signature = "signature";

    public static readonly string[] AllFuseKeys = [Low, High, Extended];

    public static string DisplayName(string key) => key.ToLowerInvariant() switch
    {
        Low => "Low fuse",
        High => "High fuse",
        Extended => "Extended fuse",
        Lock => "Lock bits",
        Flash => "Flash",
        Eeprom => "EEPROM",
        Signature => "Signature",
        _ => key
    };
}
