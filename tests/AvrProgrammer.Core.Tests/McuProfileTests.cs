using AvrProgrammer.Core.Models;

namespace AvrProgrammer.Core.Tests;

public sealed class McuProfileTests
{
    public static IEnumerable<object[]> Profiles()
    {
        foreach (var profile in BuiltInMcuProfiles.All)
            yield return [profile.Id];
    }

    [Fact]
    public void Catalogue_ContainsExpectedIdsAndIsCaseInsensitive()
    {
        var db = McuDatabase.Default;

        Assert.Equal(13, db.Profiles.Count);
        Assert.Equal(
            ["m328p", "m328pb", "m2560", "m1284p", "m32u4", "m8", "m16", "m32", "t85", "t84", "t2313a", "t4313", "t13a"],
            db.Profiles.Select(p => p.Id));
        Assert.NotNull(db.Find("M328P"));
        Assert.Null(db.Find("unknown"));
        Assert.Throws<KeyNotFoundException>(() => db.GetRequired("unknown"));
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void Profile_HasValidMetadataAndFuseBytes(string id)
    {
        var profile = McuDatabase.Default.GetRequired(id);

        Assert.False(string.IsNullOrWhiteSpace(profile.DisplayName));
        Assert.True(profile.FlashSize > 0);
        Assert.Matches("^[0-9A-F]{6}$", profile.Signature);
        Assert.NotEmpty(profile.Fuses);
        Assert.NotNull(profile.Lock);
        Assert.NotEmpty(profile.FusePresets);

        var keys = profile.Fuses.Select(f => f.Key).ToArray();
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(profile.Fuses, f => Assert.Contains(f.Key, new[] { "lfuse", "hfuse", "efuse" }));
        Assert.Equal(
            new[] { "lfuse", "hfuse", "efuse" }.Where(k => keys.Contains(k)),
            keys);

        foreach (var fuse in profile.FuseBytes)
        {
            AssertByteDefinition(fuse);
            foreach (var bit in fuse.Bits.Where(b => b.IsReserved))
                Assert.True((fuse.DefaultValue & (1 << bit.Bit)) != 0,
                    $"{profile.DisplayName}.{fuse.Key}: зарезервированный бит {bit.Bit} должен быть 1 в значении по умолчанию.");
        }
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void LockProfile_HasStandardPresetsAndUnusedBitsSetToOne(string id)
    {
        var profile = McuDatabase.Default.GetRequired(id);
        var lockProfile = profile.Lock!;

        Assert.Equal(0xFF, lockProfile.DefaultValue);
        var standardPresets = lockProfile.Presets
            .Where(p => p.Level != LockProtectionLevel.PartialProtected)
            .ToArray();
        Assert.Equal(new byte[] { 0xFF, 0xFE, 0xFC }, standardPresets.Select(p => p.Value));
        Assert.Equal(
            [LockProtectionLevel.Unlocked, LockProtectionLevel.WriteProtected, LockProtectionLevel.ReadProtected],
            standardPresets.Select(p => p.Level));

        foreach (var preset in lockProfile.Presets)
        {
            AssertByteDefinition(lockProfile);
            foreach (var bit in lockProfile.Bits.Where(b => b.IsReserved))
                Assert.True((preset.Value & (1 << bit.Bit)) != 0,
                    $"{profile.DisplayName}.lock: пресет {preset.Name} должен оставлять зарезервированный бит {bit.Bit} равным 1.");
        }

        Assert.Equal(LockProtectionLevel.Unlocked, lockProfile.GetLevel(0xFF));
        Assert.Equal(LockProtectionLevel.WriteProtected, lockProfile.GetLevel(0xFE));
        Assert.Equal(LockProtectionLevel.ReadProtected, lockProfile.GetLevel(0xFC));
        Assert.Equal(LockProtectionLevel.ReadProtected, lockProfile.GetLevel(0x3C));
        Assert.Equal(LockProtectionLevel.Reserved, lockProfile.GetLevel(0xFD));
        Assert.Equal("Полная защита", lockProfile.DescribeState(0xFC));
        Assert.Equal(0xFC, lockProfile.Presets.Single(p => p.Level == LockProtectionLevel.ReadProtected).Value);
    }

    [Fact]
    public void Atmega1284P_HasExpectedMemorySignatureFusesAndPresets()
    {
        var profile = McuDatabase.Default.GetRequired("m1284p");

        Assert.Equal("ATmega1284P", profile.DisplayName);
        Assert.Equal(128 * 1024, profile.FlashSize);
        Assert.Equal(4096, profile.EepromSize);
        Assert.Equal("1E9705", profile.Signature);
        Assert.Equal(["lfuse", "hfuse", "efuse"], profile.Fuses.Select(f => f.Key));
        Assert.Equal(0x62, profile.Fuses.Single(f => f.Key == "lfuse").DefaultValue);
        Assert.Equal(0x99, profile.Fuses.Single(f => f.Key == "hfuse").DefaultValue);
        Assert.Equal(0xFF, profile.Fuses.Single(f => f.Key == "efuse").DefaultValue);
        Assert.Equal(0xFF, profile.Lock!.DefaultValue);

        var mightyCore = profile.FusePresets.Single(p => p.Name.StartsWith("MightyCore", StringComparison.Ordinal));
        Assert.Equal(0xFF, mightyCore.Values["lfuse"]);
        Assert.Equal(0xDE, mightyCore.Values["hfuse"]);
        Assert.Equal(0xFD, mightyCore.Values["efuse"]);

        Assert.Equal(6, profile.Lock.Presets.Count(p => p.Level == LockProtectionLevel.PartialProtected));
        Assert.Equal(LockProtectionLevel.PartialProtected, profile.Lock.GetLevel(0xCF));
    }

    [Fact]
    public void Atmega328P_HasBootLockPresetsAndDescribesThem()
    {
        var lockProfile = McuDatabase.Default.GetRequired("m328p").Lock!;
        var bootPresets = lockProfile.Presets
            .Where(p => p.Level == LockProtectionLevel.PartialProtected)
            .ToArray();

        Assert.Equal(new byte[] { 0xEF, 0xCF, 0xFB, 0xF3, 0xEB, 0xC3 }, bootPresets.Select(p => p.Value));
        Assert.All(bootPresets, p => Assert.Equal(0x03, p.Value & 0x03)); // LB остаётся снятой
        Assert.All(bootPresets, p => Assert.Equal(LockProtectionLevel.PartialProtected, lockProfile.GetLevel(p.Value)));
        Assert.All(bootPresets, p => Assert.False(string.IsNullOrWhiteSpace(p.Description)));

        Assert.Equal("Boot: запрет записи", lockProfile.DescribeState(0xEF));
        Assert.Equal("Boot: запрет чтения и записи", lockProfile.DescribeState(0xCF));
        Assert.Equal("Boot+App: запрет записи", lockProfile.DescribeState(0xEB));
        Assert.Equal("Boot+App: запрет чтения и записи", lockProfile.DescribeState(0xC3));
        Assert.Equal("Boot: запрет записи; App: запрет чтения", lockProfile.DescribeState(0xE7));
        Assert.Equal("Защита снята", lockProfile.DescribeState(0xFF));
        Assert.Equal("Полная защита", lockProfile.DescribeState(0xFC));
        Assert.Equal(LockProtectionLevel.ReadProtected, lockProfile.GetLevel(0xFC));
    }

    [Theory]
    [InlineData("t2313a", 2 * 1024, 128, "1E910A")]
    [InlineData("t4313", 4 * 1024, 256, "1E920D")]
    public void Attiny2313Family_HasExpectedMetadataAndFuses(
        string id, int flashSize, int eepromSize, string signature)
    {
        var profile = McuDatabase.Default.GetRequired(id);
        var low = profile.Fuses.Single(f => f.Key == "lfuse");
        var high = profile.Fuses.Single(f => f.Key == "hfuse");
        var extended = profile.Fuses.Single(f => f.Key == "efuse");

        Assert.Equal(id, profile.Id);
        Assert.Equal(flashSize, profile.FlashSize);
        Assert.Equal(eepromSize, profile.EepromSize);
        Assert.Equal(signature, profile.Signature);
        Assert.Equal(["lfuse", "hfuse", "efuse"], profile.Fuses.Select(f => f.Key));

        Assert.Equal(0x62, low.DefaultValue);
        Assert.Equal(0xDF, high.DefaultValue);
        Assert.Equal(0xFF, extended.DefaultValue);
        Assert.Equal("DWEN", high.GetBit(7)?.Name);
        Assert.Equal("EESAVE", high.GetBit(6)?.Name);
        Assert.Equal("SPIEN", high.GetBit(5)?.Name);
        Assert.Equal("WDTON", high.GetBit(4)?.Name);
        Assert.Equal("BODLEVEL2", high.GetBit(3)?.Name);
        Assert.Equal("BODLEVEL1", high.GetBit(2)?.Name);
        Assert.Equal("BODLEVEL0", high.GetBit(1)?.Name);
        Assert.Equal("RSTDISBL", high.GetBit(0)?.Name);
        Assert.Equal("SELFPRGEN", extended.GetBit(0)?.Name);

        Assert.Equal(3, profile.Lock!.Presets.Count);
        Assert.DoesNotContain(profile.Lock.Presets, p => p.Level == LockProtectionLevel.PartialProtected);

        var eightMhz = profile.FusePresets.Single(p => p.Name == "Внутренний генератор 8 МГц");
        Assert.Equal(0xE2, eightMhz.Values["lfuse"]);
        Assert.Equal(0xDF, eightMhz.Values["hfuse"]);
        Assert.Equal(0xFF, eightMhz.Values["efuse"]);
    }

    [Fact]
    public void AttinyWithoutBootBits_HasNoBootLockPresets()
    {
        var lockProfile = McuDatabase.Default.GetRequired("t85").Lock!;

        Assert.DoesNotContain(lockProfile.Presets, p => p.Level == LockProtectionLevel.PartialProtected);
        Assert.Equal(3, lockProfile.Presets.Count);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void FusePresets_OnlyUseExistingFuses(string id)
    {
        var profile = McuDatabase.Default.GetRequired(id);

        foreach (var preset in profile.FusePresets)
        {
            Assert.False(string.IsNullOrWhiteSpace(preset.Name));
            Assert.NotEmpty(preset.Values);

            foreach (var pair in preset.Values)
            {
                var fuse = profile.Fuses.SingleOrDefault(f =>
                    string.Equals(f.Key, pair.Key, StringComparison.OrdinalIgnoreCase));
                Assert.True(fuse is not null, $"{profile.DisplayName}: пресет {preset.Name} ссылается на {pair.Key}.");
                // Зарезервированные биты fuse-байтов AVRDUDE маскирует по bitmask из avrdude.conf,
                // поэтому, например, официальный пресет Leonardo с efuse=0xCB допустим.
            }
        }
    }

    [Fact]
    public void Atmega328P_DefaultAndArduinoPresetsAreExact()
    {
        var profile = McuDatabase.Default.GetRequired("m328p");

        Assert.Equal(0x62, profile.FindFuse("lfuse")!.DefaultValue);
        Assert.Equal(0xD9, profile.FindFuse("hfuse")!.DefaultValue);
        Assert.Equal(0xFF, profile.FindFuse("efuse")!.DefaultValue);
        Assert.Equal(0x62, profile.Fuses[0].DefaultValue);
        Assert.Equal(0xD9, profile.Fuses[1].DefaultValue);
        Assert.Equal(0xFF, profile.Fuses[2].DefaultValue);

        var arduino = profile.FusePresets.Single(p => p.Name.StartsWith("Arduino Uno", StringComparison.Ordinal));
        Assert.Equal(0xFF, arduino.Values["lfuse"]);
        Assert.Equal(0xDE, arduino.Values["hfuse"]);
        Assert.Equal(0xFD, arduino.Values["efuse"]);
    }

    [Fact]
    public void Atmega328PB_HasCfdInExtendedFuseAndExpectedDefaults()
    {
        var profile = McuDatabase.Default.GetRequired("m328pb");

        Assert.Equal("ATmega328PB", profile.DisplayName);
        Assert.Equal(32 * 1024, profile.FlashSize);
        Assert.Equal(1024, profile.EepromSize);
        Assert.Equal("1E9516", profile.Signature);
        Assert.Equal(3, profile.Fuses.Count);
        Assert.Equal(0x62, profile.FindFuse("lfuse")!.DefaultValue);
        Assert.Equal(0xD9, profile.FindFuse("hfuse")!.DefaultValue);
        Assert.Equal(0xF7, profile.FindFuse("efuse")!.DefaultValue);

        var high = profile.FindFuse("hfuse")!;
        Assert.Equal("RSTDISBL", high.GetBit(7)!.Name);
        Assert.Equal("DWEN", high.GetBit(6)!.Name);
        Assert.Equal("SPIEN", high.GetBit(5)!.Name);
        Assert.Equal("BOOTRST", high.GetBit(0)!.Name);

        var extended = profile.FindFuse("efuse")!;
        var cfd = extended.GetBit(3)!;
        Assert.Equal("CFD", cfd.Name);
        Assert.False(cfd.IsReserved);
        Assert.Contains("0 —", cfd.Description);
        Assert.Equal("BODLEVEL2", extended.GetBit(2)!.Name);
        Assert.Equal("BODLEVEL1", extended.GetBit(1)!.Name);
        Assert.Equal("BODLEVEL0", extended.GetBit(0)!.Name);

        var defaultPreset = profile.FusePresets.Single(p => p.Name.StartsWith("AVRDUDE", StringComparison.Ordinal));
        Assert.Equal(0x62, defaultPreset.Values["lfuse"]);
        Assert.Equal(0xD9, defaultPreset.Values["hfuse"]);
        Assert.Equal(0xF7, defaultPreset.Values["efuse"]);

        var quartzPreset = profile.FusePresets.Single(p => p.Name.StartsWith("16", StringComparison.Ordinal));
        Assert.Equal(0xFF, quartzPreset.Values["lfuse"]);
        Assert.Equal(0xDE, quartzPreset.Values["hfuse"]);
        Assert.Equal(0xF5, quartzPreset.Values["efuse"]);
    }

    [Fact]
    public void Atmega2560And32U4_UseOcdJtagHighFuseLayout()
    {
        foreach (var id in new[] { "m2560", "m32u4" })
        {
            var high = McuDatabase.Default.GetRequired(id).FindFuse("hfuse")!;
            Assert.Equal("OCDEN", high.GetBit(7)!.Name);
            Assert.Equal("JTAGEN", high.GetBit(6)!.Name);
            Assert.Equal("SPIEN", high.GetBit(5)!.Name);
        }

        var mega2560 = McuDatabase.Default.GetRequired("m2560");
        Assert.Equal("BOOTRST", mega2560.FindFuse("hfuse")!.GetBit(0)!.Name);
        Assert.Equal(0x99, mega2560.FindFuse("hfuse")!.DefaultValue);
        Assert.Equal(0xFD, mega2560.FusePresets.Single(p => p.Name.StartsWith("Arduino Mega", StringComparison.Ordinal)).Values["efuse"]);

        var mega32u4 = McuDatabase.Default.GetRequired("m32u4");
        Assert.Equal("HWBE", mega32u4.FindFuse("efuse")!.GetBit(3)!.Name);
        Assert.Equal(0xCB, mega32u4.FusePresets.Single(p => p.Name.StartsWith("Arduino Leonardo", StringComparison.Ordinal)).Values["efuse"]);
    }

    [Fact]
    public void Atmega328P_HighFuseUsesRstdisblAndDwen()
    {
        var high = McuDatabase.Default.GetRequired("m328p").FindFuse("hfuse")!;

        Assert.Equal("RSTDISBL", high.GetBit(7)!.Name);
        Assert.Equal("DWEN", high.GetBit(6)!.Name);
        Assert.Equal("SPIEN", high.GetBit(5)!.Name);
        Assert.Equal("WDTON", high.GetBit(4)!.Name);
    }

    [Fact]
    public void LegacyAtmega8_HasNoExtendedFuseAndDifferentHighLayout()
    {
        var m8 = McuDatabase.Default.GetRequired("m8");

        Assert.Null(m8.FindFuse("efuse"));
        Assert.Equal("BODLEVEL", m8.FindFuse("lfuse")!.GetBit(7)!.Name);
        Assert.Equal("BODEN", m8.FindFuse("lfuse")!.GetBit(6)!.Name);
        Assert.Equal("WDTON", m8.FindFuse("hfuse")!.GetBit(6)!.Name);
        Assert.Equal("CKOPT", m8.FindFuse("hfuse")!.GetBit(4)!.Name);
        Assert.Equal("RSTDISBL", m8.FindFuse("hfuse")!.GetBit(7)!.Name);
    }

    [Fact]
    public void Attiny13A_UsesOwnFuseLayout()
    {
        var tiny = McuDatabase.Default.GetRequired("t13a");

        Assert.Equal("SPIEN", tiny.FindFuse("lfuse")!.GetBit(7)!.Name);
        Assert.Equal("CKDIV8", tiny.FindFuse("lfuse")!.GetBit(4)!.Name);
        Assert.Equal("SUT_CKSEL3", tiny.FindFuse("lfuse")!.GetBit(3)!.Name);
        Assert.Equal("SELFPRGEN", tiny.FindFuse("hfuse")!.GetBit(4)!.Name);
        Assert.Equal("RSTDISBL", tiny.FindFuse("hfuse")!.GetBit(0)!.Name);
        Assert.Null(tiny.FindFuse("efuse"));
        Assert.Equal(0x7A, tiny.FusePresets.Single(p => p.Name.StartsWith("Внутренний", StringComparison.Ordinal)).Values["lfuse"]);
    }

    [Fact]
    public void FuseBitHelpers_UseInvertedLogic()
    {
        var lfuse = McuDatabase.Default.GetRequired("m328p").FindFuse("lfuse")!;

        Assert.False(FuseByteProfile.IsProgrammed(0xFF, 7));
        Assert.True(FuseByteProfile.IsProgrammed(0x62, 7));
        Assert.Equal(0x62, FuseByteProfile.SetProgrammed(0x62, 7, true));
        Assert.Equal(0xE2, FuseByteProfile.SetProgrammed(0x62, 7, false));
        Assert.Equal(0x62, FuseByteProfile.SetProgrammed(0xE2, 7, true));
    }

    private static void AssertByteDefinition(FuseByteProfile fuse)
    {
        Assert.False(string.IsNullOrWhiteSpace(fuse.Key));
        Assert.False(string.IsNullOrWhiteSpace(fuse.Title));
        Assert.False(string.IsNullOrWhiteSpace(fuse.Description));
        Assert.Equal(8, fuse.Bits.Count);
        Assert.Equal(Enumerable.Range(0, 8), fuse.Bits.Select(b => b.Bit).OrderBy(b => b));
        Assert.Equal(Enumerable.Range(0, 8).Reverse(), fuse.DisplayBits.Select(b => b.Bit));
        Assert.All(fuse.Bits, b =>
        {
            Assert.False(string.IsNullOrWhiteSpace(b.Name));
            Assert.False(string.IsNullOrWhiteSpace(b.Description));
        });
    }
}
