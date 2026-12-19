using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Hex;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.Core.Tests;

/// <summary>
/// Сквозная проверка аргументов на настоящем avrdude.exe с программатором dryrun:
/// реальное железо не требуется. Если встроенный AVRDUDE не найден, тест не выполняет проверки.
/// </summary>
public sealed class AvrdudeDryRunIntegrationTests
{
    [Fact]
    public async Task FullCommandSequence_IsAcceptedByRealAvrdude()
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        using var temp = new TempDirectory();
        var mcu = McuDatabase.Default.GetRequired("m328p");

        var baseImage = IntelHexFile.FromBytes(0, Enumerable.Repeat((byte)0xFF, 0x100).ToArray());
        var patched = SerialNumberCodec.Patch(baseImage, 0x40, 4, SerialByteOrder.LittleEndian, 0x0000002A, (uint)mcu.FlashSize);
        var flashPath = Path.Combine(temp.Path, "serial.hex");
        patched.Save(flashPath);
        var eepromPath = Path.Combine(temp.Path, "eeprom.hex");
        IntelHexFile.FromBytes(0, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray()).Save(eepromPath);

        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = mcu.Id,
            Programmer = "dryrun",
            Timeout = TimeSpan.FromSeconds(30)
        };

        var operations = new List<AvrdudeOperation>
        {
            AvrdudeOperation.Write("flash", flashPath, "i"),
            AvrdudeOperation.Verify("flash", flashPath, "i"),
            AvrdudeOperation.Write("eeprom", eepromPath, "i"),
            AvrdudeOperation.Verify("eeprom", eepromPath, "i"),
            new("lfuse", AvrdudeOperationKind.Write, "0x62", "m"),
            new("lfuse", AvrdudeOperationKind.Verify, "0x62", "m"),
            new("hfuse", AvrdudeOperationKind.Write, "0xD9", "m"),
            new("hfuse", AvrdudeOperationKind.Verify, "0xD9", "m"),
            new("efuse", AvrdudeOperationKind.Write, "0xFD", "m"),
            new("efuse", AvrdudeOperationKind.Verify, "0xFD", "m"),
            new("lock", AvrdudeOperationKind.Write, "0xFC", "m"),
            new("lock", AvrdudeOperationKind.Verify, "0xFC", "m")
        };

        var invocation = target.CreateInvocation(operations, disableAutoVerify: true);
        var lines = new List<string>();
        var runner = new AvrdudeRunner();

        var result = await runner.RunAsync(invocation, lines.Add);

        Assert.True(result.Succeeded, $"AVRDUDE завершился с ошибкой.\n{result.Output}\nКоманда: {result.CommandLine}");
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(lines, l => l.Contains("flash verified", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, l => l.Contains("lock verified", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, l => l.Contains("eeprom verified", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EfuseWithUnusedBitsZero_VerifiesForAtmega32U4()
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = "m32u4",
            Programmer = "dryrun",
            Timeout = TimeSpan.FromSeconds(30)
        };

        var invocation = target.CreateInvocation(
            [
                new AvrdudeOperation("efuse", AvrdudeOperationKind.Write, "0xCB", "m"),
                new AvrdudeOperation("efuse", AvrdudeOperationKind.Verify, "0xCB", "m")
            ],
            disableAutoVerify: true);

        var result = await new AvrdudeRunner().RunAsync(invocation);

        Assert.True(result.Succeeded, $"AVRDUDE завершился с ошибкой.\n{result.Output}");
    }

    [Fact]
    public async Task DeviceService_ReadsSignatureAndFusesWithRealAvrdude()
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = "m328p",
            Programmer = "dryrun",
            Timeout = TimeSpan.FromSeconds(30)
        };
        var service = new AvrdudeDeviceService(new AvrdudeRunner());

        var signature = await service.ReadSignatureAsync(target);
        var fuses = await service.ReadFusesAsync(target, McuDatabase.Default.GetRequired("m328p"));

        Assert.True(signature.Succeeded, signature.Error);
        Assert.Equal(new byte[] { 0x1E, 0x95, 0x0F }, signature.Signature);
        Assert.True(fuses.Succeeded, fuses.Error);
        Assert.Equal(0x62, fuses.Values["lfuse"]);
        Assert.Equal(0xD9, fuses.Values["hfuse"]);
        Assert.Equal(0xFF, fuses.Values["efuse"]);
        Assert.Equal(0xFF, fuses.Values["lock"]);
    }

    [Fact]
    public async Task DeviceService_ReadsAtmega328PBDefaultsWithRealAvrdude()
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        var mcu = McuDatabase.Default.GetRequired("m328pb");
        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = mcu.Id,
            Programmer = "dryrun",
            Timeout = TimeSpan.FromSeconds(30)
        };
        var service = new AvrdudeDeviceService(new AvrdudeRunner());

        var signature = await service.ReadSignatureAsync(target);
        var fuses = await service.ReadFusesAsync(target, mcu);

        Assert.True(signature.Succeeded, signature.Error);
        Assert.Equal(new byte[] { 0x1E, 0x95, 0x16 }, signature.Signature);
        Assert.True(fuses.Succeeded, fuses.Error);
        Assert.Equal(0x62, fuses.Values["lfuse"]);
        Assert.Equal(0xD9, fuses.Values["hfuse"]);
        Assert.Equal(0xF7, fuses.Values["efuse"]);
        Assert.Equal(0xFF, fuses.Values["lock"]);
    }

    [Fact]
    public async Task DeviceService_ReadsAtmega1284PDefaultsWithRealAvrdude()
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        var mcu = McuDatabase.Default.GetRequired("m1284p");
        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = mcu.Id,
            Programmer = "dryrun",
            Timeout = TimeSpan.FromSeconds(30)
        };
        var service = new AvrdudeDeviceService(new AvrdudeRunner());

        var signature = await service.ReadSignatureAsync(target);
        var fuses = await service.ReadFusesAsync(target, mcu);

        Assert.True(signature.Succeeded, signature.Error);
        Assert.Equal(new byte[] { 0x1E, 0x97, 0x05 }, signature.Signature);
        Assert.True(fuses.Succeeded, fuses.Error);
        Assert.Equal(0x62, fuses.Values["lfuse"]);
        Assert.Equal(0x99, fuses.Values["hfuse"]);
        Assert.Equal(0xFF, fuses.Values["efuse"]);
        Assert.Equal(0xFF, fuses.Values["lock"]);
    }

    [Theory]
    [InlineData("t2313a", 0x1E, 0x91, 0x0A)]
    [InlineData("t4313", 0x1E, 0x92, 0x0D)]
    public async Task DeviceService_ReadsAttiny2313FamilyDefaultsWithRealAvrdude(
        string mcuId, int signature0, int signature1, int signature2)
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        var mcu = McuDatabase.Default.GetRequired(mcuId);
        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = mcu.Id,
            Programmer = "dryrun",
            Timeout = TimeSpan.FromSeconds(30)
        };
        var service = new AvrdudeDeviceService(new AvrdudeRunner());

        var signature = await service.ReadSignatureAsync(target);
        var fuses = await service.ReadFusesAsync(target, mcu);

        Assert.True(signature.Succeeded, signature.Error);
        Assert.Equal(new byte[] { (byte)signature0, (byte)signature1, (byte)signature2 }, signature.Signature);
        Assert.True(fuses.Succeeded, fuses.Error);
        Assert.Equal(0x62, fuses.Values["lfuse"]);
        Assert.Equal(0xDF, fuses.Values["hfuse"]);
        Assert.Equal(0xFF, fuses.Values["efuse"]);
        Assert.Equal(0xFF, fuses.Values["lock"]);
    }

    [Fact]
    public async Task Runner_ReportsIncrementalProgressForFlashWrite()
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "firmware.hex");
        IntelHexFile.FromBytes(0, new byte[4096]).Save(path);

        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = "m328p",
            Programmer = "dryrun",
            FlashSizeBytes = 32 * 1024,
            Timeout = TimeSpan.FromSeconds(30)
        };
        var invocation = target.CreateInvocation(
            [AvrdudeOperation.Write("flash", path, "i")],
            disableAutoVerify: true,
            progressTitle: "Запись flash");

        var events = new List<AvrdudeProgress>();
        var gate = new object();
        var result = await new AvrdudeRunner().RunAsync(
            invocation,
            onProgress: progress =>
            {
                lock (gate)
                    events.Add(progress);
            });

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(events, p => !p.IsEstimated && p.Percent is > 0 and < 100);
        Assert.Contains(events, p => p.Percent == 100);
        Assert.All(events.Where(p => !p.IsEstimated), p => Assert.Equal("Запись flash", p.Title));
    }

    [Fact]
    public async Task WrongFuseValue_FailsVerificationInRealAvrdude()
    {
        var (exe, conf) = FindBundledAvrdude();
        if (exe is null || conf is null)
            return;

        var target = new AvrdudeTarget
        {
            ExecutablePath = exe,
            ConfigPath = conf,
            PartId = "m328p",
            Programmer = "dryrun",
            Timeout = TimeSpan.FromSeconds(30)
        };

        var invocation = target.CreateInvocation(
            [
                new AvrdudeOperation("lfuse", AvrdudeOperationKind.Write, "0x62", "m"),
                new AvrdudeOperation("lfuse", AvrdudeOperationKind.Verify, "0xE2", "m")
            ],
            disableAutoVerify: true);

        var result = await new AvrdudeRunner().RunAsync(invocation);

        Assert.False(result.Succeeded);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("verification mismatch", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    private static (string? Exe, string? Conf) FindBundledAvrdude()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tools", "avrdude", "avrdude.exe");
            if (File.Exists(candidate))
                return (candidate, Path.Combine(dir.FullName, "tools", "avrdude", "avrdude.conf"));
            dir = dir.Parent;
        }

        return (null, null);
    }
}
