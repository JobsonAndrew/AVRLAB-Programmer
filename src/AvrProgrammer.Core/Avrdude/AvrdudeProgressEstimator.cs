using AvrProgrammer.Core.Hex;
using AvrProgrammer.Core.Models;

namespace AvrProgrammer.Core.Avrdude;

/// <summary>
/// Ориентировочная оценка длительности чтения/записи для таймерной имитации прогресса,
/// когда AVRDUDE не выдал собственные отметки. Скорость привязана к частоте ISP/скорости
/// интерфейса; для EEPROM учитывается медленный цикл записи.
/// </summary>
public static class AvrdudeProgressEstimator
{
    private const double MinimumDurationSeconds = 0.75;
    private const double DefaultInterfaceFrequencyHz = 125_000;
    private const double TransferEfficiency = 0.5;
    private const double BaseBytesPerSecond = 1500;
    private const double FlashWriteFactor = 0.85;
    private const double EepromWriteBytesPerSecond = 400;

    public static TimeSpan? Estimate(AvrdudeTarget target, IReadOnlyList<AvrdudeOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(operations);

        if (operations.Count == 0)
            return null;

        double totalSeconds = 0;
        var hasEstimate = false;

        foreach (var operation in operations)
        {
            var seconds = EstimateSeconds(target, operation);
            if (seconds is null)
                continue;

            totalSeconds += seconds.Value;
            hasEstimate = true;
        }

        return hasEstimate
            ? TimeSpan.FromSeconds(Math.Max(MinimumDurationSeconds, totalSeconds))
            : null;
    }

    private static double? EstimateSeconds(AvrdudeTarget target, AvrdudeOperation operation)
    {
        var isFlash = string.Equals(operation.Memory, AvrMemory.Flash, StringComparison.OrdinalIgnoreCase);
        var isEeprom = string.Equals(operation.Memory, AvrMemory.Eeprom, StringComparison.OrdinalIgnoreCase);
        if (!isFlash && !isEeprom)
            return null;

        var bytes = operation.Kind == AvrdudeOperationKind.Read
            ? (isFlash ? target.FlashSizeBytes : target.EepromSizeBytes)
            : ReadHexByteCount(operation);

        if (bytes <= 0)
            return null;

        var rate = EstimateBytesPerSecond(target, operation.Kind, isEeprom);
        return rate > 0 ? bytes / rate : null;
    }

    private static long ReadHexByteCount(AvrdudeOperation operation)
    {
        if (operation.Format is not ("i" or "I") || string.IsNullOrWhiteSpace(operation.FileName))
            return 0;

        try
        {
            if (!File.Exists(operation.FileName))
                return 0;

            return IntelHexFile.Load(operation.FileName).ByteCount;
        }
        catch
        {
            // Оценка прогресса не должна ломать саму операцию; AVRDUDE сообщит об ошибке файла.
            return 0;
        }
    }

    private static double EstimateBytesPerSecond(
        AvrdudeTarget target, AvrdudeOperationKind kind, bool isEeprom)
    {
        var frequency = target.BitClockMicroseconds is > 0
            ? 1_000_000.0 / target.BitClockMicroseconds.Value
            : target.BaudRate is > 0
                ? target.BaudRate.Value
                : DefaultInterfaceFrequencyHz;

        // Примерно 4 байта SPI-обмена на один байт памяти плюс накладные расходы.
        var rate = frequency / 8.0 / 4.0 * TransferEfficiency + BaseBytesPerSecond;

        if (isEeprom)
        {
            // Запись EEPROM ограничена циклом записи ячейки/страницы, а не только ISP.
            return kind == AvrdudeOperationKind.Write
                ? Math.Min(rate, EepromWriteBytesPerSecond)
                : rate;
        }

        // Запись flash дополнительно тратит время на page write и автостирание.
        return kind == AvrdudeOperationKind.Write ? rate * FlashWriteFactor : rate;
    }
}
