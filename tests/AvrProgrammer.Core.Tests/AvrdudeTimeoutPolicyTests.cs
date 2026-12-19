using AvrProgrammer.Core.Avrdude;

namespace AvrProgrammer.Core.Tests;

public sealed class AvrdudeTimeoutPolicyTests
{
    private const int Flash32K = 32 * 1024;
    private const int Eeprom1K = 1024;

    [Fact]
    public void FlashRead_At125kHz_ExtendsTimeoutWithMargin()
    {
        var invocation = Target(bitClockMicroseconds: 8).CreateInvocation(
            [AvrdudeOperation.Read("flash", "dump.hex")]);

        Assert.Equal(TimeSpan.FromSeconds(37), invocation.Timeout);
    }

    [Fact]
    public void FlashAndEeprom_At125kHz_UseBothMemorySizes()
    {
        var invocation = Target(bitClockMicroseconds: 8).CreateInvocation(
            [
                AvrdudeOperation.Read("flash", "dump.hex"),
                AvrdudeOperation.Read("eeprom", "eeprom.hex")
            ]);

        Assert.Equal(TimeSpan.FromSeconds(38), invocation.Timeout);
    }

    [Fact]
    public void EepromOnly_UsesEepromSizeAndBaseTimeoutAsFloor()
    {
        var invocation = Target(bitClockMicroseconds: 8, baseSeconds: 10).CreateInvocation(
            [AvrdudeOperation.Read("eeprom", "eeprom.hex")]);

        Assert.Equal(TimeSpan.FromSeconds(21), invocation.Timeout);
    }

    [Fact]
    public void FuseAndSignature_KeepBaseTimeout()
    {
        var invocation = Target(bitClockMicroseconds: 8).CreateInvocation(
            [
                AvrdudeOperation.Read("lfuse", "lfuse.txt", "h"),
                AvrdudeOperation.Read("signature", "signature.txt", "h")
            ]);

        Assert.Equal(TimeSpan.FromSeconds(30), invocation.Timeout);
    }

    [Fact]
    public void FastClock_KeepsBaseTimeout()
    {
        var invocation = Target(bitClockMicroseconds: 1).CreateInvocation(
            [AvrdudeOperation.Read("flash", "dump.hex")]);

        Assert.Equal(TimeSpan.FromSeconds(30), invocation.Timeout);
    }

    [Fact]
    public void MissingBitClock_KeepsBaseTimeout()
    {
        var invocation = Target(bitClockMicroseconds: null).CreateInvocation(
            [AvrdudeOperation.Read("flash", "dump.hex")]);

        Assert.Equal(TimeSpan.FromSeconds(30), invocation.Timeout);
    }

    [Fact]
    public void ExtremelySlowClock_IsCappedAtOneHour()
    {
        var invocation = Target(bitClockMicroseconds: 10_000, flashBytes: 256 * 1024, eepromBytes: 4096).CreateInvocation(
            [AvrdudeOperation.Read("flash", "dump.hex")]);

        Assert.Equal(TimeSpan.FromHours(1), invocation.Timeout);
    }

    private static AvrdudeTarget Target(
        double? bitClockMicroseconds,
        int baseSeconds = 30,
        long flashBytes = Flash32K,
        long eepromBytes = Eeprom1K) => new()
    {
        ExecutablePath = "avrdude.exe",
        PartId = "m328p",
        Programmer = "dryrun",
        BitClockMicroseconds = bitClockMicroseconds,
        FlashSizeBytes = flashBytes,
        EepromSizeBytes = eepromBytes,
        Timeout = TimeSpan.FromSeconds(baseSeconds)
    };
}
