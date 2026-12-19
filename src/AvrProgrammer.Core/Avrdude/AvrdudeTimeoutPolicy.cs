namespace AvrProgrammer.Core.Avrdude;

/// <summary>
/// Автоматически увеличивает таймаут команд flash/EEPROM на медленной ISP-частоте.
/// Базовое значение из настроек остаётся нижней границей; время передачи полного
/// объёма памяти оценивается с запасом на накладные расходы программатора.
/// </summary>
public static class AvrdudeTimeoutPolicy
{
    public const double SafetyFactor = 8;
    public static readonly TimeSpan FixedOverhead = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan MaxAutoTimeout = TimeSpan.FromHours(1);

    public static TimeSpan Calculate(
        TimeSpan baseTimeout,
        double? bitClockMicroseconds,
        long flashSizeBytes,
        long eepromSizeBytes,
        IEnumerable<AvrdudeOperation> operations)
    {
        var baseline = baseTimeout > TimeSpan.Zero ? baseTimeout : TimeSpan.FromSeconds(30);
        if (operations is null || bitClockMicroseconds is not > 0)
            return baseline;

        var touchesFlash = false;
        var touchesEeprom = false;
        foreach (var operation in operations)
        {
            var memory = operation.Memory?.Trim();
            if (string.Equals(memory, "flash", StringComparison.OrdinalIgnoreCase))
                touchesFlash = true;
            else if (string.Equals(memory, "eeprom", StringComparison.OrdinalIgnoreCase))
                touchesEeprom = true;
        }

        var totalBytes = (touchesFlash ? Math.Max(0, flashSizeBytes) : 0) +
                         (touchesEeprom ? Math.Max(0, eepromSizeBytes) : 0);
        if (totalBytes <= 0)
            return baseline;

        var frequencyHz = 1_000_000.0 / bitClockMicroseconds.Value;
        if (!double.IsFinite(frequencyHz) || frequencyHz <= 0)
            return baseline;

        var estimatedSeconds = FixedOverhead.TotalSeconds +
                               totalBytes * 8.0 / frequencyHz * SafetyFactor;
        if (!double.IsFinite(estimatedSeconds))
            return MaxAutoTimeout > baseline ? MaxAutoTimeout : baseline;

        var auto = TimeSpan.FromSeconds(Math.Ceiling(estimatedSeconds));
        if (auto > MaxAutoTimeout)
            auto = MaxAutoTimeout;

        return auto > baseline ? auto : baseline;
    }
}
