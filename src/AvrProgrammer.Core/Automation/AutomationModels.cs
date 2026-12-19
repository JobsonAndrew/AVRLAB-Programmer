using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Models;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.Core.Automation;

public enum AutomationProgressKind
{
    StepStarted,
    Output,
    StepCompleted,
    /// <summary>Прогресс текущей операции чтения/записи памяти (реальный или оценённый).</summary>
    OperationProgress
}

public sealed record AutomationProgress(
    int StepNumber,
    int TotalSteps,
    string StepKey,
    string StepTitle,
    AutomationProgressKind Kind,
    string? Message = null,
    string? CommandLine = null,
    bool? Succeeded = null,
    TimeSpan? Duration = null,
    bool? Cancelled = null,
    int? ProgressPercent = null,
    bool ProgressIsEstimated = false);

public sealed class AutomationRequest
{
    public required AvrdudeTarget Target { get; init; }
    public McuProfile? Mcu { get; init; }

    public string? FlashFile { get; init; }
    public bool WriteFlash { get; init; }
    public bool VerifyFlash { get; init; }

    public string? EepromFile { get; init; }
    public bool WriteEeprom { get; init; }
    public bool VerifyEeprom { get; init; }

    public bool WriteFuses { get; init; }
    public bool VerifyFuses { get; init; }
    public IReadOnlyDictionary<string, byte> FuseValues { get; init; } =
        new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

    public string? LockValueHex { get; init; }
    public bool WriteLock { get; init; }
    public bool VerifyLock { get; init; }

    /// <summary>Параметры серийного номера. Если заданы вместе с SerialValue, HEX патчится перед flash-операциями.</summary>
    public SerialNumberSettings? SerialNumbers { get; init; }
    public ulong? SerialValue { get; init; }
    public string? SerialOutputDirectory { get; init; }

    public bool HasFlashOperations => WriteFlash || VerifyFlash;
    public bool HasEepromOperations => WriteEeprom || VerifyEeprom;
    public bool HasFuseOperations => WriteFuses || VerifyFuses;
    public bool HasLockOperations => WriteLock || VerifyLock;
}

public sealed class AutomationStepResult
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public bool Succeeded { get; init; }
    public bool Cancelled { get; init; }
    public TimeSpan Duration { get; init; }
    public string CommandLine { get; init; } = string.Empty;
    public string Output { get; init; } = string.Empty;
    public string? Error { get; init; }
}

public sealed class AutomationResult
{
    public bool Succeeded { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }
    public string? FlashFileUsed { get; init; }
    public ulong? SerialValueUsed { get; init; }
    public string? LockValueVerifiedHex { get; init; }
    public IReadOnlyList<AutomationStepResult> Steps { get; init; } = [];
    public TimeSpan Duration { get; init; }
}

public sealed class AutomationException : Exception
{
    public AutomationException(string message) : base(message)
    {
    }
}
