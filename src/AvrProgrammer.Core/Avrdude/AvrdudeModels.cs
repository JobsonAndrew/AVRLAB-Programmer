namespace AvrProgrammer.Core.Avrdude;

public enum AvrdudeOperationKind
{
    Read,
    Write,
    Verify
}

/// <summary>Одна операция -U для AVRDUDE.</summary>
public sealed record AvrdudeOperation(string Memory, AvrdudeOperationKind Kind, string FileName, string Format)
{
    public char KindChar => Kind switch
    {
        AvrdudeOperationKind.Read => 'r',
        AvrdudeOperationKind.Write => 'w',
        AvrdudeOperationKind.Verify => 'v',
        _ => throw new ArgumentOutOfRangeException(nameof(Kind))
    };

    /// <summary>Представление вида flash:w:file.hex:i для журнала.</summary>
    public string ToMemorySpec() => $"{Memory}:{KindChar}:{FileName}:{Format}";

    public static AvrdudeOperation Read(string memory, string fileName, string format = "i") =>
        new(memory, AvrdudeOperationKind.Read, fileName, format);

    public static AvrdudeOperation Write(string memory, string fileName, string format = "i") =>
        new(memory, AvrdudeOperationKind.Write, fileName, format);

    public static AvrdudeOperation Verify(string memory, string fileName, string format = "i") =>
        new(memory, AvrdudeOperationKind.Verify, fileName, format);
}

/// <summary>Готовый к запуску вызов avrdude.exe.</summary>
public sealed class AvrdudeInvocation
{
    public required string ExecutablePath { get; init; }
    public required IReadOnlyList<string> Arguments { get; init; }
    public required string CommandLine { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Заголовок операции для UI, например «Запись flash».</summary>
    public string? ProgressTitle { get; init; }

    /// <summary>Оценка длительности для таймерной имитации прогресса, если AVRDUDE не присылает свою.</summary>
    public TimeSpan? EstimatedProgressDuration { get; init; }
}

public sealed class AvrdudeTarget
{
    public string ExecutablePath { get; set; } = "avrdude.exe";
    public string? ConfigPath { get; set; }
    public string PartId { get; set; } = "m328p";
    public string Programmer { get; set; } = "usbasp";
    public string? Port { get; set; }
    public int? BaudRate { get; set; }
    public double? BitClockMicroseconds { get; set; }
    public long FlashSizeBytes { get; set; }
    public long EepromSizeBytes { get; set; }
    public int Verbosity { get; set; }

    /// <summary>Базовый (минимальный) таймаут; для flash/EEPROM может быть увеличен по частоте ISP.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    public string ResolveConfigPath()
    {
        if (!string.IsNullOrWhiteSpace(ConfigPath))
            return ConfigPath.Trim();
        if (string.IsNullOrWhiteSpace(ExecutablePath))
            return string.Empty;

        try
        {
            var dir = Path.GetDirectoryName(ExecutablePath.Trim());
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var candidate = Path.Combine(dir, "avrdude.conf");
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        catch (ArgumentException)
        {
            // Некорректный путь — пусть AVRDUDE сообщит об ошибке сам.
        }

        return string.Empty;
    }

    public AvrdudeInvocation CreateInvocation(
        IReadOnlyList<AvrdudeOperation> operations,
        bool erase = false,
        bool disableAutoVerify = false,
        bool disableAutoErase = false,
        int? verbosityOverride = null,
        string? progressTitle = null)
    {
        ArgumentNullException.ThrowIfNull(operations);

        if (string.IsNullOrWhiteSpace(ExecutablePath))
            throw new InvalidOperationException("Не указан путь к avrdude.exe.");
        if (string.IsNullOrWhiteSpace(PartId))
            throw new InvalidOperationException("Не выбран микроконтроллер.");
        if (string.IsNullOrWhiteSpace(Programmer))
            throw new InvalidOperationException("Не выбран программатор.");

        var args = new List<string>();
        var config = ResolveConfigPath();
        if (!string.IsNullOrWhiteSpace(config))
        {
            args.Add("-C");
            args.Add(config);
        }

        args.Add("-p");
        args.Add(PartId.Trim());
        args.Add("-c");
        args.Add(Programmer.Trim());

        if (!string.IsNullOrWhiteSpace(Port))
        {
            args.Add("-P");
            args.Add(Port.Trim());
        }

        if (BaudRate is > 0)
        {
            args.Add("-b");
            args.Add(BaudRate.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (BitClockMicroseconds is > 0)
        {
            args.Add("-B");
            args.Add(BitClockMicroseconds.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (erase)
            args.Add("-e");
        if (disableAutoErase)
            args.Add("-D");
        if (disableAutoVerify)
            args.Add("-V");

        var verbosity = Math.Clamp(verbosityOverride ?? Verbosity, 0, 3);
        for (var i = 0; i < verbosity; i++)
            args.Add("-v");

        foreach (var operation in operations)
        {
            ValidateOperation(operation);
            args.Add("-U");
            args.Add(operation.ToMemorySpec());
        }

        var exe = ExecutablePath.Trim();
        var baseTimeout = Timeout > TimeSpan.Zero ? Timeout : TimeSpan.FromSeconds(30);
        return new AvrdudeInvocation
        {
            ExecutablePath = exe,
            Arguments = args,
            CommandLine = CommandLineFormatter.Format(exe, args),
            Timeout = AvrdudeTimeoutPolicy.Calculate(
                baseTimeout, BitClockMicroseconds, FlashSizeBytes, EepromSizeBytes, operations),
            ProgressTitle = string.IsNullOrWhiteSpace(progressTitle) ? null : progressTitle.Trim(),
            EstimatedProgressDuration = AvrdudeProgressEstimator.Estimate(this, operations)
        };
    }

    private static void ValidateOperation(AvrdudeOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (string.IsNullOrWhiteSpace(operation.Memory))
            throw new InvalidOperationException("Не указана область памяти для AVRDUDE.");
        if (string.IsNullOrWhiteSpace(operation.FileName))
            throw new InvalidOperationException("Не указан файл или значение для AVRDUDE.");
        if (operation.Format.Length != 1 || operation.Format[0] is not ('i' or 'I' or 's' or 'r' or 'h' or 'm'))
            throw new InvalidOperationException($"Неподдерживаемый формат данных AVRDUDE: «{operation.Format}».");
    }
}

public sealed class AvrdudeResult
{
    public bool Succeeded { get; init; }
    public int ExitCode { get; init; }
    public bool TimedOut { get; init; }
    public bool Cancelled { get; init; }
    public TimeSpan Duration { get; init; }
    public string Output { get; init; } = string.Empty;
    public string CommandLine { get; init; } = string.Empty;
    public string? Error { get; init; }
}

public static class CommandLineFormatter
{
    public static string Format(string executable, IEnumerable<string> arguments)
    {
        var parts = new List<string> { Quote(executable) };
        parts.AddRange(arguments.Select(Quote));
        return string.Join(' ', parts);
    }

    public static string Quote(string value)
    {
        if (value.Length == 0)
            return "\"\"";
        if (!value.Any(char.IsWhiteSpace) && !value.Contains('"'))
            return value;
        return "\"" + value.Replace("\"", "\\\"") + "\"";
    }
}
