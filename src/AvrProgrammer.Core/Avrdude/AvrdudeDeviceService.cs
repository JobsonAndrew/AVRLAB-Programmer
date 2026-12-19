using AvrProgrammer.Core.Models;

namespace AvrProgrammer.Core.Avrdude;

public sealed class SignatureReadResult
{
    public bool Succeeded { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }
    public string CommandLine { get; init; } = string.Empty;
    public string Output { get; init; } = string.Empty;
    public byte[] Signature { get; init; } = [];
}

public sealed class FuseReadResult
{
    public bool Succeeded { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }
    public string CommandLine { get; init; } = string.Empty;
    public string Output { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, byte> Values { get; init; } = new Dictionary<string, byte>();
}

/// <summary>Чтение signature и fuse/lock-байтов через AVRDUDE (текстовый формат h).</summary>
public sealed class AvrdudeDeviceService
{
    private readonly IAvrdudeRunner _runner;

    public AvrdudeDeviceService(IAvrdudeRunner runner)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<SignatureReadResult> ReadSignatureAsync(
        AvrdudeTarget target, Action<string>? onOutput = null, Action<string>? onCommand = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var read = await ReadMemoriesAsync(target, ["signature"], onOutput, onCommand, cancellationToken).ConfigureAwait(false);

        if (!read.Result.Succeeded)
        {
            return new SignatureReadResult
            {
                Succeeded = false,
                Cancelled = read.Result.Cancelled,
                Error = BuildError(read.Result, "Не удалось прочитать signature."),
                CommandLine = read.Result.CommandLine,
                Output = read.Result.Output
            };
        }

        try
        {
            var bytes = AvrdudeValueParser.ParseHexByteList(RequireContent(read.Contents, "signature"));
            if (bytes.Length == 0)
                throw new FormatException("пустой ответ signature.");

            return new SignatureReadResult
            {
                Succeeded = true,
                CommandLine = read.Result.CommandLine,
                Output = read.Result.Output,
                Signature = bytes
            };
        }
        catch (FormatException ex)
        {
            return new SignatureReadResult
            {
                Succeeded = false,
                Error = $"Не удалось разобрать signature: {ex.Message}",
                CommandLine = read.Result.CommandLine,
                Output = read.Result.Output
            };
        }
    }

    public async Task<FuseReadResult> ReadFusesAsync(
        AvrdudeTarget target, McuProfile profile, Action<string>? onOutput = null, Action<string>? onCommand = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(profile);

        var keys = profile.Fuses.Select(f => f.Key).ToList();
        if (profile.Lock is not null)
            keys.Add(AvrMemory.Lock);

        var read = await ReadMemoriesAsync(target, keys, onOutput, onCommand, cancellationToken).ConfigureAwait(false);
        if (!read.Result.Succeeded)
        {
            return new FuseReadResult
            {
                Succeeded = false,
                Cancelled = read.Result.Cancelled,
                Error = BuildError(read.Result, "Не удалось прочитать fuse/lock-байты."),
                CommandLine = read.Result.CommandLine,
                Output = read.Result.Output
            };
        }

        try
        {
            var values = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in keys)
                values[key] = AvrdudeValueParser.ParseSingleByte(RequireContent(read.Contents, key));

            return new FuseReadResult
            {
                Succeeded = true,
                CommandLine = read.Result.CommandLine,
                Output = read.Result.Output,
                Values = values
            };
        }
        catch (FormatException ex)
        {
            return new FuseReadResult
            {
                Succeeded = false,
                Error = $"Не удалось разобрать значения fuse/lock: {ex.Message}",
                CommandLine = read.Result.CommandLine,
                Output = read.Result.Output
            };
        }
    }

    private static string RequireContent(IReadOnlyDictionary<string, string> contents, string key) =>
        contents.TryGetValue(key, out var text)
            ? text
            : throw new FormatException($"AVRDUDE не вернул значение {key}.");

    private async Task<(AvrdudeResult Result, Dictionary<string, string> Contents)> ReadMemoriesAsync(
        AvrdudeTarget target, IReadOnlyList<string> memoryKeys, Action<string>? onOutput, Action<string>? onCommand,
        CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), "AvrProgrammer", "read", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var operations = new List<AvrdudeOperation>();
            foreach (var key in memoryKeys)
            {
                var path = Path.Combine(directory, $"{key}.txt");
                files[key] = path;
                operations.Add(AvrdudeOperation.Read(key, path, "h"));
            }

            AvrdudeInvocation invocation;
            try
            {
                invocation = target.CreateInvocation(operations);
            }
            catch (InvalidOperationException ex)
            {
                return (new AvrdudeResult
                {
                    Succeeded = false,
                    ExitCode = -1,
                    Error = ex.Message,
                    Output = ex.Message
                }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            }

            onCommand?.Invoke(invocation.CommandLine);
            var result = await _runner.RunAsync(invocation, onOutput, cancellationToken).ConfigureAwait(false);

            // Файлы читаем до выхода из finally: временный каталог удаляется сразу после этого метода.
            var contents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (result.Succeeded)
            {
                foreach (var pair in files)
                {
                    if (File.Exists(pair.Value))
                        contents[pair.Key] = File.ReadAllText(pair.Value);
                }
            }

            return (result, contents);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (new AvrdudeResult
            {
                Succeeded = false,
                ExitCode = -1,
                Error = ex.Message,
                Output = ex.Message
            }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Временный каталог очистится ОС.
            }
        }
    }

    private static string BuildError(AvrdudeResult result, string fallback)
    {
        if (result.Cancelled)
            return "Операция отменена.";

        var line = FindErrorLine(result.Output);
        if (!string.IsNullOrWhiteSpace(line))
            return $"AVRDUDE: {line}";
        if (!string.IsNullOrWhiteSpace(result.Error))
            return $"{fallback} {result.Error}";
        return fallback;
    }

    private static string? FindErrorLine(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var lines = output
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? found = null;
        foreach (var line in lines)
        {
            if (line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("cannot", StringComparison.OrdinalIgnoreCase))
            {
                found = line;
            }
        }

        return found;
    }
}
