using System.Text.Json;
using AvrProgrammer.Core.Automation;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.Core.Tests;

public sealed class AutomationProfileTests
{
    [Fact]
    public void Create_InitializesSchemaVersionAndTimestamp()
    {
        var profile = AutomationProfile.Create();

        Assert.Equal(AutomationProfileFormat.Schema, profile.Schema);
        Assert.Equal(AutomationProfileFormat.Version, profile.Version);
        Assert.True(profile.SavedAtUtc > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public void SerializeDeserialize_RoundTripsAllSettings()
    {
        var profile = ValidProfile();
        profile.Name = "production-328p";
        profile.SavedAtUtc = new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero);

        var json = AutomationProfileSerializer.Serialize(profile);
        var parsed = AutomationProfileSerializer.Deserialize(json);

        Assert.Equal("production-328p", parsed.Name);
        Assert.Equal(profile.SavedAtUtc, parsed.SavedAtUtc);
        Assert.Equal("m328p", parsed.Target.McuId);
        Assert.Equal("usbasp", parsed.Target.ProgrammerId);
        Assert.Equal("COM3", parsed.Target.Port);
        Assert.Equal("115200", parsed.Target.Baud);
        Assert.Equal("1.5", parsed.Target.BitClock);
        Assert.Equal("firmware.hex", parsed.FlashFile);
        Assert.Equal("eeprom.hex", parsed.EepromFile);
        Assert.Equal("0xFF", parsed.Fuses["lfuse"]);
        Assert.Equal("0xDE", parsed.Fuses["hfuse"]);
        Assert.Equal("0xFD", parsed.Fuses["efuse"]);
        Assert.Equal("0xFC", parsed.LockHex);
        Assert.True(parsed.Operations.WriteFlash);
        Assert.True(parsed.Operations.VerifyFlash);
        Assert.True(parsed.Operations.WriteFuses);
        Assert.True(parsed.Operations.VerifyFuses);
        Assert.True(parsed.Operations.WriteLock);
        Assert.False(parsed.Operations.WriteEeprom);
        Assert.False(parsed.Operations.VerifyEeprom);
        Assert.True(parsed.Serial.Enabled);
        Assert.Equal("0x20", parsed.Serial.Address);
        Assert.Equal(4, parsed.Serial.Length);
        Assert.Equal(SerialByteOrder.LittleEndian, parsed.Serial.Order);
        Assert.Equal("5", parsed.Serial.Start);
        Assert.Equal("2", parsed.Serial.Step);
        Assert.Equal(3, parsed.Serial.Count);
        Assert.Equal("generated", parsed.Serial.OutputDirectory);
    }

    [Fact]
    public void Serialize_UsesCamelCaseAndStringEnum()
    {
        var json = AutomationProfileSerializer.Serialize(ValidProfile());

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(AutomationProfileFormat.Schema, root.GetProperty("schema").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.True(root.TryGetProperty("flashFile", out _));
        Assert.True(root.TryGetProperty("lockHex", out _));
        Assert.True(root.GetProperty("target").TryGetProperty("mcuId", out _));
        Assert.True(root.GetProperty("operations").TryGetProperty("writeFlash", out _));
        Assert.True(root.GetProperty("serial").TryGetProperty("outputDirectory", out _));
        Assert.Equal("LittleEndian", root.GetProperty("serial").GetProperty("order").GetString());
    }

    [Fact]
    public void Serialize_OmitsOptionalNullFields()
    {
        var profile = ValidProfile();
        profile.Name = null;
        profile.Target.Port = null;
        profile.Target.BitClock = null;
        profile.Target.Baud = null;
        profile.FlashFile = null;
        profile.EepromFile = null;
        profile.Serial.OutputDirectory = null;

        var json = AutomationProfileSerializer.Serialize(profile);

        Assert.DoesNotContain("\"name\"", json);
        Assert.DoesNotContain("\"port\"", json);
        Assert.DoesNotContain("\"bitClock\"", json);
        Assert.DoesNotContain("\"eepromFile\"", json);
        Assert.DoesNotContain("\"outputDirectory\"", json);
    }

    [Fact]
    public void SaveLoad_WorksWithFile()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "profiles", "job.json");
        var profile = ValidProfile();

        AutomationProfileSerializer.Save(profile, path);
        var loaded = AutomationProfileSerializer.Load(path);

        Assert.True(File.Exists(path));
        Assert.Equal("m328p", loaded.Target.McuId);
        Assert.Equal("0x20", loaded.Serial.Address);
        Assert.False(File.ReadAllText(path).StartsWith('\uFEFF'));
    }

    [Fact]
    public void Load_ReportsMissingFile()
    {
        using var temp = new TempDirectory();
        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileSerializer.Load(Path.Combine(temp.Path, "missing.json")));

        Assert.Contains("Не удалось прочитать профиль", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Deserialize_RejectsEmptyInput(string json)
    {
        var ex = Assert.Throws<AutomationProfileException>(() => AutomationProfileSerializer.Deserialize(json));

        Assert.Contains("пуст", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Deserialize_RejectsForeignOrMissingSchema()
    {
        var missing = Assert.Throws<AutomationProfileException>(() => AutomationProfileSerializer.Deserialize("{}"));
        var foreign = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileSerializer.Deserialize("{\"schema\":\"other.app\",\"version\":1}"));

        Assert.Contains("schema", missing.Message);
        Assert.Contains("schema", foreign.Message);
    }

    [Fact]
    public void Deserialize_RejectsUnsupportedVersions()
    {
        var newer = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileSerializer.Deserialize($"{{\"schema\":\"{AutomationProfileFormat.Schema}\",\"version\":99}}"));
        var older = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileSerializer.Deserialize($"{{\"schema\":\"{AutomationProfileFormat.Schema}\",\"version\":0}}"));

        Assert.Contains("более новой", newer.Message);
        Assert.Contains("Неподдерживаемая версия", older.Message);
    }

    [Fact]
    public void Deserialize_AcceptsLegacySchemaForBackwardCompatibility()
    {
        var json = AutomationProfileSerializer.Serialize(ValidProfile())
            .Replace(AutomationProfileFormat.Schema, AutomationProfileFormat.LegacySchema, StringComparison.Ordinal);

        var parsed = AutomationProfileSerializer.Deserialize(json);

        Assert.Equal(AutomationProfileFormat.LegacySchema, parsed.Schema);
        var ex = Record.Exception(() => AutomationProfileValidator.Validate(parsed, McuDatabase.Default));
        Assert.Null(ex);
    }

    [Fact]
    public void Deserialize_RejectsBrokenJson()
    {
        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileSerializer.Deserialize("{ this is not json"));

        Assert.Contains("JSON", ex.Message);
    }

    [Fact]
    public void Validate_AcceptsValidProfile()
    {
        var profile = ValidProfile();

        var ex = Record.Exception(() => AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Null(ex);
    }

    [Fact]
    public void Validate_AcceptsAutoBaudMissingBitClockAndDisabledSerial()
    {
        var profile = ValidProfile();
        profile.Target.Baud = null;
        profile.Target.BitClock = null;
        profile.Serial.Enabled = false;
        profile.Serial.Address = "0xFFFFFF00";
        profile.Operations = new AutomationProfileOperations { VerifyFuses = true };

        var ex = Record.Exception(() => AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Null(ex);
    }

    [Fact]
    public void Validate_RejectsUnknownMcuAndEmptyProgrammer()
    {
        var unknownMcu = ValidProfile();
        unknownMcu.Target.McuId = "unknown";
        var noProgrammer = ValidProfile();
        noProgrammer.Target.ProgrammerId = " ";

        var ex1 = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(unknownMcu, McuDatabase.Default));
        var ex2 = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(noProgrammer, McuDatabase.Default));

        Assert.Contains("не найден", ex1.Message);
        Assert.Contains("программатор", ex2.Message);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    public void Validate_RejectsBadBaud(string baud)
    {
        var profile = ValidProfile();
        profile.Target.Baud = baud;

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("скорость", ex.Message);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    public void Validate_RejectsBadBitClock(string bitClock)
    {
        var profile = ValidProfile();
        profile.Target.BitClock = bitClock;

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("битовый период", ex.Message);
    }

    [Fact]
    public void Validate_RejectsEmptyOperations()
    {
        var profile = ValidProfile();
        profile.Operations = new AutomationProfileOperations();

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("ни одной операции", ex.Message);
    }

    [Fact]
    public void Validate_RejectsMissingFuseValue()
    {
        var profile = ValidProfile();
        profile.Fuses.Remove("efuse");

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("отсутствует значение efuse", ex.Message);
    }

    [Fact]
    public void Validate_RejectsUnknownFuseAndLockInsideFuses()
    {
        var unknown = ValidProfile();
        unknown.Fuses["foo"] = "0x00";
        var lockInside = ValidProfile();
        lockInside.Fuses["lock"] = "0xFC";

        var ex1 = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(unknown, McuDatabase.Default));
        var ex2 = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(lockInside, McuDatabase.Default));

        Assert.Contains("нет fuse-байта", ex1.Message);
        Assert.Contains("lockHex", ex2.Message);
    }

    [Theory]
    [InlineData("zz")]
    [InlineData("")]
    [InlineData("0x1FF")]
    public void Validate_RejectsBadFuseValue(string value)
    {
        var profile = ValidProfile();
        profile.Fuses["lfuse"] = value;

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("некорректное значение", ex.Message);
    }

    [Fact]
    public void Validate_ChecksFusesAgainstSelectedMcu()
    {
        var profile = ValidProfile();
        profile.Target.McuId = "m8"; // у ATmega8 нет efuse

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("нет fuse-байта «efuse»", ex.Message);
    }

    [Fact]
    public void Validate_AcceptsBootLockProtectionBytes()
    {
        foreach (var lockHex in new[] { "0xEF", "0xCF", "0xFB", "0xF3", "0xEB", "0xC3" })
        {
            var profile = ValidProfile();
            profile.LockHex = lockHex;

            var ex = Record.Exception(() => AutomationProfileValidator.Validate(profile, McuDatabase.Default));

            Assert.Null(ex);
        }
    }

    [Theory]
    [InlineData("0x00", "зарезервированный")]
    [InlineData("0xFD", "недопустимая комбинация")]
    [InlineData("0x3F", "зарезервированный")]
    [InlineData("zz", "некорректное значение")]
    public void Validate_RejectsInvalidLock(string lockHex, string expected)
    {
        var profile = ValidProfile();
        profile.LockHex = lockHex;

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains(expected, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_RejectsEnabledSerialWithoutFlashOperations()
    {
        var profile = ValidProfile();
        profile.Operations = new AutomationProfileOperations { VerifyFuses = true, WriteLock = true };
        profile.Serial.Enabled = true;

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("нет записи или проверки flash", ex.Message);
    }

    [Fact]
    public void Validate_RejectsSerialRangeOutsideFlash()
    {
        var profile = ValidProfile();
        profile.Serial.Address = "0x7FFE";
        profile.Serial.Length = 4;

        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Contains("за пределы flash", ex.Message);
    }

    [Fact]
    public void Validate_AcceptsSerialAtLastBytesOfFlash()
    {
        var profile = ValidProfile();
        profile.Serial.Address = "0x7FFC";
        profile.Serial.Length = 4;

        var ex = Record.Exception(() => AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Null(ex);
    }

    [Fact]
    public void Validate_RejectsBadSerialParameters()
    {
        var badLength = ValidProfile();
        badLength.Serial.Length = 0;
        var badCount = ValidProfile();
        badCount.Serial.Count = 0;
        var overflow = ValidProfile();
        overflow.Serial.Length = 4;
        overflow.Serial.Start = "0xFFFFFFFF";
        overflow.Serial.Step = "1";
        overflow.Serial.Count = 2;

        Assert.Contains("длина", Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(badLength, McuDatabase.Default)).Message);
        Assert.Contains("количество", Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(badCount, McuDatabase.Default)).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("4-байтового", Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(overflow, McuDatabase.Default)).Message);
    }

    [Fact]
    public void Validate_RejectsNullSections()
    {
        var profile = ValidProfile();
        profile.Target = null!;
        var ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(profile, McuDatabase.Default));
        Assert.Contains("target", ex.Message);

        var noFuses = ValidProfile();
        noFuses.Fuses = null!;
        ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(noFuses, McuDatabase.Default));
        Assert.Contains("fuses", ex.Message);

        var noOperations = ValidProfile();
        noOperations.Operations = null!;
        ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(noOperations, McuDatabase.Default));
        Assert.Contains("operations", ex.Message);

        var noSerial = ValidProfile();
        noSerial.Serial = null!;
        ex = Assert.Throws<AutomationProfileException>(() =>
            AutomationProfileValidator.Validate(noSerial, McuDatabase.Default));
        Assert.Contains("serial", ex.Message);
    }

    [Fact]
    public void RepositoryExampleProfile_IsValid()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "docs", "examples", "atmega328p-uno-serial.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var path = Path.Combine(directory!.FullName, "docs", "examples", "atmega328p-uno-serial.json");
        var profile = AutomationProfileSerializer.Load(path);

        var ex = Record.Exception(() => AutomationProfileValidator.Validate(profile, McuDatabase.Default));

        Assert.Null(ex);
        Assert.Equal("m328p", profile.Target.McuId);
        Assert.Equal("0xFC", profile.LockHex);
        Assert.True(profile.Serial.Enabled);
    }

    private static AutomationProfile ValidProfile()
    {
        var profile = AutomationProfile.Create();
        profile.Name = "test-job";
        profile.Target = new AutomationProfileTarget
        {
            McuId = "m328p",
            ProgrammerId = "usbasp",
            Port = "COM3",
            Baud = "115200",
            BitClock = "1.5"
        };
        profile.FlashFile = "firmware.hex";
        profile.EepromFile = "eeprom.hex";
        profile.Fuses = new Dictionary<string, string>
        {
            ["lfuse"] = "0xFF",
            ["hfuse"] = "0xDE",
            ["efuse"] = "0xFD"
        };
        profile.LockHex = "0xFC";
        profile.Operations = new AutomationProfileOperations
        {
            WriteFlash = true,
            VerifyFlash = true,
            WriteFuses = true,
            VerifyFuses = true,
            WriteLock = true
        };
        profile.Serial = new AutomationProfileSerial
        {
            Enabled = true,
            Address = "0x20",
            Length = 4,
            Order = SerialByteOrder.LittleEndian,
            Start = "5",
            Step = "2",
            Count = 3,
            OutputDirectory = "generated"
        };
        return profile;
    }
}
