using System.Diagnostics;
using System.Globalization;
using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Hex;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.Core.Automation;

/// <summary>
/// Планирует и последовательно выполняет полный цикл: flash, EEPROM, fuse-биты, lock
/// и их проверку. Серийный номер подставляется в копию HEX-файла перед flash-операциями.
/// </summary>
public sealed class AutomationService
{
    private readonly IAvrdudeRunner _runner;

    public AutomationService(IAvrdudeRunner runner)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<AutomationResult> RunAsync(
        AutomationRequest request,
        IProgress<AutomationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var total = Stopwatch.StartNew();
        AutomationPlan plan;
        try
        {
            plan = BuildPlan(request);
        }
        catch (AutomationException ex)
        {
            total.Stop();
            return new AutomationResult { Succeeded = false, Error = ex.Message, Duration = total.Elapsed };
        }

        var results = new List<AutomationStepResult>();
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            var stepNumber = i + 1;

            if (cancellationToken.IsCancellationRequested)
                return BuildCancelled(plan, results, total);

            progress?.Report(new AutomationProgress(
                stepNumber, plan.Steps.Count, step.Key, step.Title, AutomationProgressKind.StepStarted,
                CommandLine: step.Invocation.CommandLine));

            var stepWatch = Stopwatch.StartNew();
            AvrdudeResult result;
            try
            {
                result = await _runner.RunAsync(
                    step.Invocation,
                    line => progress?.Report(new AutomationProgress(
                        stepNumber, plan.Steps.Count, step.Key, step.Title,
                        AutomationProgressKind.Output, Message: line)),
                    cancellationToken,
                    avrProgress => progress?.Report(new AutomationProgress(
                        stepNumber, plan.Steps.Count, step.Key, step.Title,
                        AutomationProgressKind.OperationProgress,
                        ProgressPercent: avrProgress.Percent,
                        ProgressIsEstimated: avrProgress.IsEstimated))).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = new AvrdudeResult
                {
                    Succeeded = false,
                    Cancelled = true,
                    ExitCode = -1,
                    Output = "Операция отменена.",
                    CommandLine = step.Invocation.CommandLine,
                    Error = "Операция отменена."
                };
            }
            catch (Exception ex)
            {
                result = new AvrdudeResult
                {
                    Succeeded = false,
                    ExitCode = -1,
                    Output = ex.Message,
                    CommandLine = step.Invocation.CommandLine,
                    Error = $"Не удалось выполнить шаг «{step.Title}»: {ex.Message}"
                };
            }

            stepWatch.Stop();
            var avrError = FindAvrdudeError(result.Output);
            var stepError = result.Succeeded
                ? null
                : (avrError is not null ? $"AVRDUDE: {avrError}" : result.Error ?? $"Шаг «{step.Title}» завершился с ошибкой.");

            var stepResult = new AutomationStepResult
            {
                Key = step.Key,
                Title = step.Title,
                Succeeded = result.Succeeded,
                Cancelled = result.Cancelled,
                Duration = stepWatch.Elapsed,
                CommandLine = step.Invocation.CommandLine,
                Output = result.Output,
                Error = stepError
            };
            results.Add(stepResult);

            progress?.Report(new AutomationProgress(
                stepNumber, plan.Steps.Count, step.Key, step.Title, AutomationProgressKind.StepCompleted,
                Message: stepError, CommandLine: step.Invocation.CommandLine,
                Succeeded: result.Succeeded, Duration: stepWatch.Elapsed, Cancelled: result.Cancelled));

            if (!result.Succeeded)
            {
                if (result.Cancelled || cancellationToken.IsCancellationRequested)
                    return BuildCancelled(plan, results, total);

                total.Stop();
                return new AutomationResult
                {
                    Succeeded = false,
                    Error = stepError,
                    FlashFileUsed = plan.FlashFileUsed,
                    SerialValueUsed = plan.SerialValueUsed,
                    Steps = results,
                    Duration = total.Elapsed
                };
            }
        }

        total.Stop();
        return new AutomationResult
        {
            Succeeded = true,
            FlashFileUsed = plan.FlashFileUsed,
            SerialValueUsed = plan.SerialValueUsed,
            LockValueVerifiedHex = plan.VerifiedLockValueHex,
            Steps = results,
            Duration = total.Elapsed
        };
    }

    /// <summary>Собирает список шагов без запуска AVRDUDE. Удобно для проверки плана и тестов.</summary>
    public IReadOnlyList<string> GetStepTitles(AutomationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return BuildPlan(request).Steps.Select(s => s.Title).ToArray();
    }

    private static AutomationResult BuildCancelled(AutomationPlan plan, List<AutomationStepResult> results, Stopwatch total)
    {
        total.Stop();
        return new AutomationResult
        {
            Succeeded = false,
            Cancelled = true,
            Error = "Операция отменена.",
            FlashFileUsed = plan.FlashFileUsed,
            SerialValueUsed = plan.SerialValueUsed,
            Steps = results,
            Duration = total.Elapsed
        };
    }

    private static string? FindAvrdudeError(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var lines = output
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length > 0)
            .ToArray();

        // AVRDUDE пишет диагностику в stderr; предпочитаем последнюю содержательную строку с ошибкой.
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("cannot", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("mismatch", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------- planning

    private static AutomationPlan BuildPlan(AutomationRequest request)
    {
        if (request.Target is null)
            throw new AutomationException("Не заданы параметры программатора.");
        if (!request.HasFlashOperations && (request.SerialNumbers is not null || request.SerialValue is not null))
            throw new AutomationException("Серийный номер задан, но запись или проверка flash не выбраны.");
        if (!request.HasFlashOperations && !request.HasEepromOperations &&
            !request.HasFuseOperations && !request.HasLockOperations)
        {
            throw new AutomationException("Не выбрано ни одной операции для автоматизации.");
        }

        var steps = new List<PlannedStep>();
        string? flashFileUsed = null;
        ulong? serialValueUsed = null;

        // --- Flash (+ серийный номер) ---
        if (request.HasFlashOperations)
        {
            flashFileUsed = PrepareFlashFile(request, out serialValueUsed);

            if (request.WriteFlash)
            {
                steps.Add(CreateStep(request.Target, "flash-write", "Запись flash",
                    [AvrdudeOperation.Write(AvrMemory.Flash, flashFileUsed, "i")], disableAutoVerify: true));
            }

            if (request.VerifyFlash)
            {
                steps.Add(CreateStep(request.Target, "flash-verify", "Проверка flash",
                    [AvrdudeOperation.Verify(AvrMemory.Flash, flashFileUsed, "i")], disableAutoVerify: false));
            }
        }
        else if (request.SerialNumbers is not null || request.SerialValue is not null)
        {
            throw new AutomationException("Серийный номер задан, но запись или проверка flash не выбраны.");
        }

        // --- EEPROM ---
        if (request.HasEepromOperations)
        {
            var eepromFile = RequireExistingFile(request.EepromFile, "EEPROM");
            ValidateIntelHex(eepromFile, "EEPROM");

            if (request.WriteEeprom)
            {
                steps.Add(CreateStep(request.Target, "eeprom-write", "Запись EEPROM",
                    [AvrdudeOperation.Write(AvrMemory.Eeprom, eepromFile, "i")], disableAutoVerify: true));
            }

            if (request.VerifyEeprom)
            {
                steps.Add(CreateStep(request.Target, "eeprom-verify", "Проверка EEPROM",
                    [AvrdudeOperation.Verify(AvrMemory.Eeprom, eepromFile, "i")], disableAutoVerify: false));
            }
        }

        // --- Fuse bits ---
        if (request.HasFuseOperations)
        {
            var mcu = request.Mcu ?? throw new AutomationException(
                "Для работы с fuse-битами выберите профиль микроконтроллера.");
            if (request.FuseValues.Count == 0)
                throw new AutomationException("Не заданы значения fuse-битов.");

            var requested = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in request.FuseValues)
            {
                if (string.Equals(pair.Key, AvrMemory.Lock, StringComparison.OrdinalIgnoreCase))
                    throw new AutomationException("Lock-байт нельзя указывать среди fuse-битов.");
                if (!mcu.Fuses.Any(f => string.Equals(f.Key, pair.Key, StringComparison.OrdinalIgnoreCase)))
                    throw new AutomationException($"У профиля {mcu.DisplayName} нет fuse-байта «{pair.Key}».");

                // Для fuse-байтов AVRDUDE маскирует неиспользуемые биты по bitmask из avrdude.conf,
                // поэтому значения вроде efuse=0xCB для ATmega32U4 допустимы и проверяются корректно.
                requested[pair.Key] = pair.Value;
            }

            // Порядок как в профиле: lfuse → hfuse → efuse.
            var ordered = new List<(FuseByteProfile Profile, byte Value)>();
            foreach (var fuse in mcu.Fuses)
            {
                if (requested.Remove(fuse.Key, out var value))
                    ordered.Add((fuse, value));
            }

            if (request.WriteFuses)
            {
                var ops = ordered
                    .Select(x => new AvrdudeOperation(x.Profile.Key, AvrdudeOperationKind.Write,
                        $"0x{x.Value:X2}", "m"))
                    .ToArray();
                steps.Add(CreateStep(request.Target, "fuses-write", "Запись fuse-битов", ops, disableAutoVerify: true));
            }

            if (request.VerifyFuses)
            {
                var ops = ordered
                    .Select(x => new AvrdudeOperation(x.Profile.Key, AvrdudeOperationKind.Verify,
                        $"0x{x.Value:X2}", "m"))
                    .ToArray();
                steps.Add(CreateStep(request.Target, "fuses-verify", "Проверка fuse-битов", ops, disableAutoVerify: false));
            }
        }

        // --- Lock (всегда последним) ---
        string? lockHex = null;
        var verifyLock = false;
        if (request.HasLockOperations)
        {
            var mcu = request.Mcu ?? throw new AutomationException(
                "Для работы с lock-битами выберите профиль микроконтроллера.");
            var lockProfile = mcu.Lock ?? throw new AutomationException(
                $"У профиля {mcu.DisplayName} не описан lock-байт.");

            var lockValue = ParseByte(request.LockValueHex, "lock");
            ValidateReservedBits(lockProfile, lockValue, "lock");
            if (lockProfile.GetLevel(lockValue) == LockProtectionLevel.Reserved)
                throw new AutomationException(
                    "Недопустимая комбинация LB2=0, LB1=1. Выберите штатный режим защиты или значение 0xFF/0xFE/0xFC.");

            lockHex = $"0x{lockValue:X2}";
            verifyLock = request.WriteLock || request.VerifyLock;

            if (request.WriteLock)
            {
                steps.Add(CreateStep(request.Target, "lock-write", "Установка защиты (lock)",
                    [new AvrdudeOperation(AvrMemory.Lock, AvrdudeOperationKind.Write, lockHex, "m")],
                    disableAutoVerify: true));
            }

            // Если lock записывается, его проверка обязательна — это и есть контроль того, что прошивка закрыта.
            if (verifyLock)
            {
                steps.Add(CreateStep(request.Target, "lock-verify", "Проверка защиты (lock)",
                    [new AvrdudeOperation(AvrMemory.Lock, AvrdudeOperationKind.Verify, lockHex, "m")],
                    disableAutoVerify: false));
            }
        }

        if (steps.Count == 0)
            throw new AutomationException("Не выбрано ни одной операции для автоматизации.");

        return new AutomationPlan(
            steps,
            flashFileUsed,
            serialValueUsed,
            verifyLock ? lockHex : null);
    }

    private static string PrepareFlashFile(AutomationRequest request, out ulong? serialValueUsed)
    {
        serialValueUsed = null;

        var flashFile = RequireExistingFile(request.FlashFile, "прошивки");
        var hex = LoadIntelHex(flashFile, "прошивки");

        var hasSerialSettings = request.SerialNumbers is not null;
        var hasSerialValue = request.SerialValue.HasValue;
        if (hasSerialSettings != hasSerialValue)
            throw new AutomationException(
                "Для подстановки серийного номера должны быть заданы и параметры, и текущее значение номера.");

        if (!hasSerialSettings)
            return Path.GetFullPath(flashFile);

        var settings = request.SerialNumbers!;
        var value = request.SerialValue!.Value;

        try
        {
            settings.Validate();
            if (value > settings.MaxValue)
                throw new SerialNumberException(
                    $"Серийный номер 0x{value:X} не помещается в {settings.ByteLength} байт.");

            uint? flashSize = request.Mcu is { FlashSize: > 0 } mcu ? (uint)mcu.FlashSize : null;
            var patched = SerialNumberCodec.Patch(
                hex, settings.Address, settings.ByteLength, settings.Order, value, flashSize);

            var outputDirectory = string.IsNullOrWhiteSpace(request.SerialOutputDirectory)
                ? Path.Combine(Path.GetTempPath(), "AvrProgrammer", "serial")
                : Path.GetFullPath(request.SerialOutputDirectory);

            Directory.CreateDirectory(outputDirectory);

            var stem = Path.GetFileNameWithoutExtension(flashFile);
            var hexValue = value.ToString($"X{settings.ByteLength * 2}", CultureInfo.InvariantCulture);
            var outputPath = Path.Combine(outputDirectory, $"{stem}_sn_{hexValue}.hex");
            patched.Save(outputPath);

            serialValueUsed = value;
            return outputPath;
        }
        catch (SerialNumberException ex)
        {
            throw new AutomationException(ex.Message);
        }
        catch (IntelHexException ex)
        {
            throw new AutomationException($"Не удалось подготовить HEX с серийным номером: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new AutomationException($"Не удалось сохранить HEX с серийным номером: {ex.Message}");
        }
    }

    private static string RequireExistingFile(string? path, string what)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new AutomationException($"Не указан файл {what}.");
        if (!File.Exists(path))
            throw new AutomationException($"Файл {what} не найден: {path}");
        return Path.GetFullPath(path);
    }

    private static IntelHexFile LoadIntelHex(string path, string what)
    {
        try
        {
            return IntelHexFile.Load(path);
        }
        catch (IntelHexException ex)
        {
            throw new AutomationException($"Не удалось разобрать HEX {what}: {ex.Message}");
        }
    }

    private static void ValidateIntelHex(string path, string what) => _ = LoadIntelHex(path, what);

    private static void ValidateReservedBits(FuseByteProfile profile, byte value, string label)
    {
        foreach (var bit in profile.Bits.Where(b => b.IsReserved))
        {
            if ((value & (1 << bit.Bit)) == 0)
            {
                throw new AutomationException(
                    $"{label}: бит {bit.Bit} зарезервирован и должен быть равен 1 (значение 0x{value:X2}).");
            }
        }
    }

    private static byte ParseByte(string? text, string label)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new AutomationException($"Не указано значение {label}.");

        var token = text.Trim();
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            token = token[2..];

        if (token.Length == 0 ||
            !byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            throw new AutomationException($"Некорректное значение {label}: «{text}». Ожидается байт в hex, например 0xFC.");
        }

        return value;
    }

    private static PlannedStep CreateStep(
        AvrdudeTarget target, string key, string title, IReadOnlyList<AvrdudeOperation> operations,
        bool disableAutoVerify)
    {
        try
        {
            var invocation = target.CreateInvocation(
                operations, disableAutoVerify: disableAutoVerify, progressTitle: title);
            return new PlannedStep(key, title, invocation);
        }
        catch (InvalidOperationException ex)
        {
            throw new AutomationException(ex.Message);
        }
    }

    private sealed record PlannedStep(string Key, string Title, AvrdudeInvocation Invocation);

    private sealed record AutomationPlan(
        IReadOnlyList<PlannedStep> Steps,
        string? FlashFileUsed,
        ulong? SerialValueUsed,
        string? VerifiedLockValueHex);
}
