using AvrProgrammer.Core.Automation;
using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Hex;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.Core.Tests;

public sealed class AutomationServiceTests
{
    private static readonly Dictionary<string, byte> FullFuses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["lfuse"] = 0x62,
        ["hfuse"] = 0xD9
    };

    [Fact]
    public async Task FullCycle_RunsStepsInCorrectOrder_AndPatchesSerial()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var progress = new CollectingProgress<AutomationProgress>();
        var request = env.CreateRequest();

        var result = await service.RunAsync(request, progress);

        Assert.True(result.Succeeded, result.Error);
        Assert.False(result.Cancelled);
        Assert.Equal(8, result.Steps.Count);
        Assert.Equal(
            ["flash-write", "flash-verify", "eeprom-write", "eeprom-verify", "fuses-write", "fuses-verify", "lock-write", "lock-verify"],
            result.Steps.Select(s => s.Key));
        Assert.All(result.Steps, s => Assert.True(s.Succeeded));

        var expectedSerialFile = Path.Combine(env.Temp.Path, "generated", "firmware_sn_0000000A.hex");
        Assert.Equal(expectedSerialFile, result.FlashFileUsed);
        Assert.Equal(10UL, result.SerialValueUsed);
        Assert.Equal("0xFC", result.LockValueVerifiedHex);
        Assert.True(File.Exists(expectedSerialFile));

        Assert.Equal(8, runner.Invocations.Count);
        AssertStepSpecs(runner.Invocations[0], $@"flash:w:{expectedSerialFile}:i", autoVerifyDisabled: true);
        AssertStepSpecs(runner.Invocations[1], $@"flash:v:{expectedSerialFile}:i", autoVerifyDisabled: false);
        AssertStepSpecs(runner.Invocations[2], $@"eeprom:w:{env.EepromPath}:i", autoVerifyDisabled: true);
        AssertStepSpecs(runner.Invocations[3], $@"eeprom:v:{env.EepromPath}:i", autoVerifyDisabled: false);
        AssertStepSpecs(runner.Invocations[4], "lfuse:w:0x62:m", "hfuse:w:0xD9:m", autoVerifyDisabled: true);
        AssertStepSpecs(runner.Invocations[5], "lfuse:v:0x62:m", "hfuse:v:0xD9:m", autoVerifyDisabled: false);
        AssertStepSpecs(runner.Invocations[6], "lock:w:0xFC:m", autoVerifyDisabled: true);
        AssertStepSpecs(runner.Invocations[7], "lock:v:0xFC:m", autoVerifyDisabled: false);

        Assert.Equal("m328p", InvocationAssertions.ArgumentAfter(runner.Invocations[0], "-p"));
        Assert.Equal("usbasp", InvocationAssertions.ArgumentAfter(runner.Invocations[0], "-c"));
        Assert.Equal("COM7", InvocationAssertions.ArgumentAfter(runner.Invocations[0], "-P"));

        // Проверяем, что в сгенерированный HEX записан little-endian серийный номер,
        // а исходная прошивка не изменилась.
        var generated = IntelHexFile.Load(expectedSerialFile);
        Assert.Equal(new byte[] { 0x0A, 0x00, 0x00, 0x00 }, generated.GetBytes(0x20, 4));
        Assert.Equal(0xFF, generated.Data[0x10]);
        Assert.Equal(0x11, generated.Data[0x30]);
        Assert.Equal(0x00, env.BaseFlash.Data[0x20]);
        Assert.Equal(0xFF, env.BaseFlash.Data[0x10]);

        var started = progress.Values.Where(p => p.Kind == AutomationProgressKind.StepStarted).ToList();
        Assert.Equal(Enumerable.Range(1, 8), started.Select(p => p.StepNumber));
        Assert.All(started, p => Assert.Equal(8, p.TotalSteps));
        Assert.All(started, p => Assert.False(string.IsNullOrWhiteSpace(p.CommandLine)));

        var completed = progress.Values.Where(p => p.Kind == AutomationProgressKind.StepCompleted).ToList();
        Assert.Equal(8, completed.Count);
        Assert.All(completed, p => Assert.True(p.Succeeded));
        Assert.Contains(progress.Values, p => p.Kind == AutomationProgressKind.Output);
    }

    [Fact]
    public async Task OperationProgress_IsForwardedWithStepInfo()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner
        {
            ProgressToReport =
            [
                new AvrdudeProgress(null, 25, IsEstimated: false),
                new AvrdudeProgress(null, 100, IsEstimated: true)
            ]
        };
        var service = new AutomationService(runner);
        var progress = new CollectingProgress<AutomationProgress>();
        var request = env.CreateRequest(
            writeFlash: true, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: false, verifyFuses: false, writeLock: false, verifyLock: false, serial: false);

        var result = await service.RunAsync(request, progress);

        Assert.True(result.Succeeded, result.Error);
        var operation = progress.Values
            .Where(p => p.Kind == AutomationProgressKind.OperationProgress)
            .ToArray();
        Assert.Equal(2, operation.Length);
        Assert.All(operation, p =>
        {
            Assert.Equal(1, p.StepNumber);
            Assert.Equal("flash-write", p.StepKey);
            Assert.Equal("Запись flash", p.StepTitle);
        });
        Assert.Equal([25, 100], operation.Select(p => p.ProgressPercent!.Value));
        Assert.Equal([false, true], operation.Select(p => p.ProgressIsEstimated));
    }

    [Fact]
    public async Task EmptyRequest_ReturnsValidationError_AndDoesNotStartAvrdude()
    {
        var runner = new FakeRunner();
        var service = new AutomationService(runner);

        var result = await service.RunAsync(new AutomationRequest { Target = CreateTarget() });

        Assert.False(result.Succeeded);
        Assert.Contains("Не выбрано ни одной операции", result.Error);
        Assert.Empty(result.Steps);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task WriteLock_AlwaysAddsLockVerificationStep()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);

        var result = await service.RunAsync(env.CreateRequest(
            writeFlash: false, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: false, verifyFuses: false, writeLock: true, verifyLock: false, serial: false));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["lock-write", "lock-verify"], result.Steps.Select(s => s.Key));
        Assert.Equal("0xFC", result.LockValueVerifiedHex);
        AssertStepSpecs(runner.Invocations[0], "lock:w:0xFC:m", autoVerifyDisabled: true);
        AssertStepSpecs(runner.Invocations[1], "lock:v:0xFC:m", autoVerifyDisabled: false);
    }

    [Fact]
    public async Task VerifyLockOnly_AddsOnlyVerificationStep()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);

        var result = await service.RunAsync(env.CreateRequest(
            writeFlash: false, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: false, verifyFuses: false, writeLock: false, verifyLock: true, serial: false));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["lock-verify"], result.Steps.Select(s => s.Key));
        AssertStepSpecs(runner.Invocations.Single(), "lock:v:0xFC:m", autoVerifyDisabled: false);
        Assert.Equal("0xFC", result.LockValueVerifiedHex);
    }

    [Fact]
    public async Task FlashOnly_WorksWithoutMcuProfile()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);

        var result = await service.RunAsync(new AutomationRequest
        {
            Target = env.Target,
            FlashFile = env.FlashPath,
            WriteFlash = true,
            VerifyFlash = true
        });

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(2, result.Steps.Count);
        AssertStepSpecs(runner.Invocations[0], $@"flash:w:{env.FlashPath}:i", autoVerifyDisabled: true);
        AssertStepSpecs(runner.Invocations[1], $@"flash:v:{env.FlashPath}:i", autoVerifyDisabled: false);
        Assert.Null(result.SerialValueUsed);
        Assert.Null(result.LockValueVerifiedHex);
    }

    [Fact]
    public async Task FailedStep_StopsSequence_AndReportsAvrdudeError()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner
        {
            Handler = (invocation, index) => index == 1
                ? new AvrdudeResult
                {
                    Succeeded = false,
                    ExitCode = 1,
                    Duration = TimeSpan.FromMilliseconds(5),
                    CommandLine = invocation.CommandLine,
                    Output = "avrdude: verifying ...\navrdude: verification error, first mismatch at byte 0x0000\n0xff != 0x62\navrdude: verification error; content mismatch\n",
                    Error = "AVRDUDE завершился с кодом 1."
                }
                : FakeRunner.Success(invocation)
        };
        var service = new AutomationService(runner);

        var result = await service.RunAsync(env.CreateRequest(
            writeFlash: true, verifyFlash: true, writeEeprom: false, verifyEeprom: false,
            writeFuses: true, verifyFuses: true, writeLock: true, verifyLock: true, serial: true));

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.Steps.Count);
        Assert.False(result.Steps[1].Succeeded);
        Assert.Contains("verification error", result.Error);
        Assert.Equal(2, runner.Invocations.Count);
        Assert.DoesNotContain(runner.Invocations, i => InvocationAssertions.MemorySpecs(i).Any(s => s.StartsWith("lock:")));
        Assert.Null(result.LockValueVerifiedHex);
    }

    [Fact]
    public async Task CancelledBeforeStart_ReturnsCancelledWithoutCalls()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await service.RunAsync(env.CreateRequest(), cancellationToken: cts.Token);

        Assert.False(result.Succeeded);
        Assert.True(result.Cancelled);
        Assert.Empty(result.Steps);
        Assert.Empty(runner.Invocations);
        Assert.Contains("отменена", result.Error);
    }

    [Fact]
    public async Task CancelledDuringStep_ReturnsCancelled()
    {
        using var env = TestEnvironment.Create();
        using var cts = new CancellationTokenSource();
        var runner = new FakeRunner
        {
            Handler = (_, _) =>
            {
                cts.Cancel();
                return new AvrdudeResult
                {
                    Succeeded = false,
                    Cancelled = true,
                    ExitCode = -1,
                    Output = "Операция отменена.",
                    Error = "Операция отменена."
                };
            }
        };
        var service = new AutomationService(runner);

        var result = await service.RunAsync(
            env.CreateRequest(writeFlash: true, verifyFlash: true, writeEeprom: false, verifyEeprom: false,
                writeFuses: false, verifyFuses: false, writeLock: false, verifyLock: false, serial: false),
            cancellationToken: cts.Token);

        Assert.False(result.Succeeded);
        Assert.True(result.Cancelled);
        Assert.Single(result.Steps);
        Assert.Single(runner.Invocations);
    }

    [Theory]
    [InlineData("0x00", "зарезервирован")]
    [InlineData("0xFD", "Недопустимая комбинация")]
    [InlineData("0x3F", "зарезервирован")]
    [InlineData("bad", "Некорректное значение lock")]
    public async Task InvalidLockTarget_IsRejectedBeforeHardware(string lockHex, string expectedMessage)
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);

        var result = await service.RunAsync(env.CreateRequest(
            writeFlash: false, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: false, verifyFuses: false, writeLock: true, verifyLock: true, serial: false,
            lockHex: lockHex));

        Assert.False(result.Succeeded);
        Assert.Contains(expectedMessage, result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task FuseTargetWithUnusedBitsSetToZero_IsPassedThrough()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = env.CreateRequest(
            writeFlash: false, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: true, verifyFuses: true, writeLock: false, verifyLock: false, serial: false,
            fuses: new Dictionary<string, byte> { ["efuse"] = 0x00 });

        var result = await service.RunAsync(request);

        Assert.True(result.Succeeded, result.Error);
        // AVRDUDE сам маскирует неиспользуемые биты efuse по bitmask из avrdude.conf.
        AssertStepSpecs(runner.Invocations[0], "efuse:w:0x00:m", autoVerifyDisabled: true);
        AssertStepSpecs(runner.Invocations[1], "efuse:v:0x00:m", autoVerifyDisabled: false);
    }

    [Fact]
    public async Task UnsupportedFuse_ForProfile_IsRejected()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = env.CreateRequest(
            mcuId: "m8", writeFlash: false, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: true, verifyFuses: false, writeLock: false, verifyLock: false, serial: false,
            fuses: new Dictionary<string, byte> { ["efuse"] = 0xFF });

        var result = await service.RunAsync(request);

        Assert.False(result.Succeeded);
        Assert.Contains("нет fuse-байта", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task FuseOperations_WithoutMcu_AreRejected()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);

        var result = await service.RunAsync(new AutomationRequest
        {
            Target = env.Target,
            WriteFuses = true,
            FuseValues = new Dictionary<string, byte> { ["lfuse"] = 0x62 }
        });

        Assert.False(result.Succeeded);
        Assert.Contains("профиль микроконтроллера", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task SerialAddressOutsideFlash_IsRejected()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = env.CreateRequest(serialAddress: 0xFFFE);

        var result = await service.RunAsync(request);

        Assert.False(result.Succeeded);
        Assert.Contains("выходит за пределы flash", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task SerialSettingsWithoutValue_AreRejected()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = new AutomationRequest
        {
            Target = env.Target,
            Mcu = env.Mcu,
            FlashFile = env.FlashPath,
            WriteFlash = true,
            SerialNumbers = new SerialNumberSettings(0x20, 4, SerialByteOrder.LittleEndian, 1, 1, 1)
        };

        var result = await service.RunAsync(request);

        Assert.False(result.Succeeded);
        Assert.Contains("должны быть заданы и параметры, и текущее значение", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task SerialSettingsWithoutFlashOperations_AreRejected()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = new AutomationRequest
        {
            Target = env.Target,
            Mcu = env.Mcu,
            SerialNumbers = new SerialNumberSettings(0x20, 4, SerialByteOrder.LittleEndian, 1, 1, 1),
            SerialValue = 1
        };

        var result = await service.RunAsync(request);

        Assert.False(result.Succeeded);
        Assert.Contains("запись или проверка flash не выбраны", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task InvalidFlashHex_IsRejectedBeforeHardware()
    {
        using var env = TestEnvironment.Create();
        File.WriteAllText(env.FlashPath, "not an intel hex file");
        var runner = new FakeRunner();
        var service = new AutomationService(runner);

        var result = await service.RunAsync(new AutomationRequest
        {
            Target = env.Target,
            FlashFile = env.FlashPath,
            WriteFlash = true
        });

        Assert.False(result.Succeeded);
        Assert.Contains("Не удалось разобрать HEX прошивки", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task InvalidEepromHex_IsRejectedBeforeHardware()
    {
        using var env = TestEnvironment.Create();
        File.WriteAllText(env.EepromPath, "oops");
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = new AutomationRequest
        {
            Target = env.Target,
            EepromFile = env.EepromPath,
            WriteEeprom = true
        };

        var result = await service.RunAsync(request);

        Assert.False(result.Succeeded);
        Assert.Contains("HEX EEPROM", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task MissingFlashFile_IsRejectedBeforeHardware()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = new AutomationRequest
        {
            Target = env.Target,
            FlashFile = Path.Combine(env.Temp.Path, "missing.hex"),
            WriteFlash = true
        };

        var result = await service.RunAsync(request);

        Assert.False(result.Succeeded);
        Assert.Contains("не найден", result.Error);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BigEndianSerial_IsWrittenToSpecifiedAddress()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = env.CreateRequest(
            writeFlash: true, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: false, verifyFuses: false, writeLock: false, verifyLock: false, serial: true,
            serialByteOrder: SerialByteOrder.BigEndian, serialValue: 0x01020304, serialAddress: 0x40);

        var result = await service.RunAsync(request);

        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(result.FlashFileUsed);
        var generated = IntelHexFile.Load(result.FlashFileUsed!);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x04 }, generated.GetBytes(0x40, 4));
        Assert.Equal("01020304", Path.GetFileNameWithoutExtension(result.FlashFileUsed!).Split('_')[^1]);
    }

    [Fact]
    public async Task Fuses_AreWrittenLowThenHighThenExtended()
    {
        using var env = TestEnvironment.Create();
        var runner = new FakeRunner();
        var service = new AutomationService(runner);
        var request = env.CreateRequest(
            writeFlash: false, verifyFlash: false, writeEeprom: false, verifyEeprom: false,
            writeFuses: true, verifyFuses: false, writeLock: false, verifyLock: false, serial: false,
            fuses: new Dictionary<string, byte> { ["efuse"] = 0xFD, ["hfuse"] = 0xDE, ["lfuse"] = 0xFF });

        var result = await service.RunAsync(request);

        Assert.True(result.Succeeded, result.Error);
        AssertStepSpecs(runner.Invocations.Single(), "lfuse:w:0xFF:m", "hfuse:w:0xDE:m", "efuse:w:0xFD:m",
            autoVerifyDisabled: true);
    }

    [Fact]
    public void GetStepTitles_ReturnsHumanReadablePlan()
    {
        using var env = TestEnvironment.Create();
        var service = new AutomationService(new FakeRunner());

        var titles = service.GetStepTitles(env.CreateRequest());

        Assert.Equal(
            ["Запись flash", "Проверка flash", "Запись EEPROM", "Проверка EEPROM", "Запись fuse-битов", "Проверка fuse-битов", "Установка защиты (lock)", "Проверка защиты (lock)"],
            titles);
    }

    private static AvrdudeTarget CreateTarget() => new()
    {
        ExecutablePath = @"C:\fake\avrdude.exe",
        PartId = "m328p",
        Programmer = "usbasp"
    };

    private static void AssertStepSpecs(
        AvrdudeInvocation invocation, string expectedSpec, bool autoVerifyDisabled = false) =>
        AssertStepSpecs(invocation, [expectedSpec], autoVerifyDisabled);

    private static void AssertStepSpecs(
        AvrdudeInvocation invocation, string spec1, string spec2, bool autoVerifyDisabled = false) =>
        AssertStepSpecs(invocation, [spec1, spec2], autoVerifyDisabled);

    private static void AssertStepSpecs(
        AvrdudeInvocation invocation, string spec1, string spec2, string spec3, bool autoVerifyDisabled = false) =>
        AssertStepSpecs(invocation, [spec1, spec2, spec3], autoVerifyDisabled);

    private static void AssertStepSpecs(
        AvrdudeInvocation invocation, IReadOnlyList<string> expectedSpecs, bool autoVerifyDisabled)
    {
        Assert.Equal(expectedSpecs, InvocationAssertions.MemorySpecs(invocation));
        Assert.Equal(autoVerifyDisabled, InvocationAssertions.HasFlag(invocation, "-V"));
    }

    private sealed class TestEnvironment : IDisposable
    {
        private TestEnvironment(TempDirectory temp, McuProfile mcu, string flashPath, string eepromPath, IntelHexFile baseFlash)
        {
            Temp = temp;
            Mcu = mcu;
            FlashPath = flashPath;
            EepromPath = eepromPath;
            BaseFlash = baseFlash;
            Target = new AvrdudeTarget
            {
                ExecutablePath = @"C:\fake\avrdude.exe",
                PartId = mcu.Id,
                Programmer = "usbasp",
                Port = "COM7"
            };
        }

        public TempDirectory Temp { get; }
        public McuProfile Mcu { get; }
        public string FlashPath { get; }
        public string EepromPath { get; }
        public IntelHexFile BaseFlash { get; }
        public AvrdudeTarget Target { get; }

        public static TestEnvironment Create()
        {
            var temp = new TempDirectory();
            var mcu = McuDatabase.Default.GetRequired("m328p");

            var flashData = Enumerable.Repeat((byte)0x11, 0x200).ToArray();
            flashData[0x10] = 0xFF;
            Array.Fill(flashData, (byte)0x00, 0x20, 4);
            var baseFlash = IntelHexFile.FromBytes(0, flashData);
            var flashPath = Path.Combine(temp.Path, "firmware.hex");
            baseFlash.Save(flashPath);

            var eeprom = IntelHexFile.FromBytes(0, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray());
            var eepromPath = Path.Combine(temp.Path, "eeprom.hex");
            eeprom.Save(eepromPath);

            return new TestEnvironment(temp, mcu, flashPath, eepromPath, baseFlash);
        }

        public AutomationRequest CreateRequest(
            bool writeFlash = true,
            bool verifyFlash = true,
            bool writeEeprom = true,
            bool verifyEeprom = true,
            bool writeFuses = true,
            bool verifyFuses = true,
            bool writeLock = true,
            bool verifyLock = true,
            bool serial = true,
            string mcuId = "m328p",
            string lockHex = "0xFC",
            IReadOnlyDictionary<string, byte>? fuses = null,
            SerialNumberSettings? serialSettingsOverride = null,
            SerialByteOrder serialByteOrder = SerialByteOrder.LittleEndian,
            uint? serialAddress = null,
            ulong serialValue = 10)
        {
            var mcu = McuDatabase.Default.GetRequired(mcuId);
            var target = new AvrdudeTarget
            {
                ExecutablePath = Target.ExecutablePath,
                PartId = mcu.Id,
                Programmer = Target.Programmer,
                Port = Target.Port
            };

            var useSerial = serial;
            return new AutomationRequest
            {
                Target = target,
                Mcu = mcu,
                FlashFile = FlashPath,
                WriteFlash = writeFlash,
                VerifyFlash = verifyFlash,
                EepromFile = EepromPath,
                WriteEeprom = writeEeprom,
                VerifyEeprom = verifyEeprom,
                WriteFuses = writeFuses,
                VerifyFuses = verifyFuses,
                FuseValues = fuses ?? FullFuses,
                LockValueHex = lockHex,
                WriteLock = writeLock,
                VerifyLock = verifyLock,
                SerialNumbers = useSerial
                    ? (serialSettingsOverride ?? new SerialNumberSettings(serialAddress ?? 0x20, 4, serialByteOrder, 10, 2, 5))
                    : null,
                SerialValue = useSerial ? serialValue : null,
                SerialOutputDirectory = Path.Combine(Temp.Path, "generated")
            };
        }

        public void Dispose() => Temp.Dispose();
    }

    private sealed class FakeRunner : IAvrdudeRunner
    {
        public List<AvrdudeInvocation> Invocations { get; } = [];
        public Func<AvrdudeInvocation, int, AvrdudeResult>? Handler { get; init; }
        public IReadOnlyList<AvrdudeProgress> ProgressToReport { get; init; } = [];

        public Task<AvrdudeResult> RunAsync(
            AvrdudeInvocation invocation, Action<string>? onOutput = null, CancellationToken cancellationToken = default,
            Action<AvrdudeProgress>? onProgress = null)
        {
            Invocations.Add(invocation);
            var index = Invocations.Count - 1;

            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);

            var result = Handler?.Invoke(invocation, index) ?? Success(invocation);
            onOutput?.Invoke($"fake: {string.Join(' ', InvocationAssertions.MemorySpecs(invocation))}");
            foreach (var item in ProgressToReport)
            {
                onProgress?.Invoke(item with
                {
                    Title = invocation.ProgressTitle ?? item.Title
                });
            }

            return Task.FromResult(result);
        }

        public static AvrdudeResult Success(AvrdudeInvocation invocation) => new()
        {
            Succeeded = true,
            ExitCode = 0,
            Duration = TimeSpan.FromMilliseconds(10),
            Output = "avrdude: OK",
            CommandLine = invocation.CommandLine
        };
    }

    private sealed class CollectingProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];
        public void Report(T value) => Values.Add(value);
    }
}
