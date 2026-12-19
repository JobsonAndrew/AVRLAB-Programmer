using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AvrProgrammer.Core.Avrdude;

public interface IAvrdudeRunner
{
    Task<AvrdudeResult> RunAsync(
        AvrdudeInvocation invocation,
        Action<string>? onOutput = null,
        CancellationToken cancellationToken = default,
        Action<AvrdudeProgress>? onProgress = null);
}

/// <summary>Запускает avrdude.exe как дочерний процесс, собирает stdout/stderr и контролирует таймаут.</summary>
public sealed class AvrdudeRunner : IAvrdudeRunner
{
    public async Task<AvrdudeResult> RunAsync(
        AvrdudeInvocation invocation,
        Action<string>? onOutput = null,
        CancellationToken cancellationToken = default,
        Action<AvrdudeProgress>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        var stopwatch = Stopwatch.StartNew();
        var outputBuilder = new StringBuilder();
        var outputLock = new object();

        void Emit(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;

            lock (outputLock)
                outputBuilder.AppendLine(line);

            try
            {
                onOutput?.Invoke(line);
            }
            catch
            {
                // Ошибка в обработчике журнала не должна ломать прошивку.
            }
        }

        void ReportProgress(AvrdudeProgress progress)
        {
            try
            {
                onProgress?.Invoke(progress);
            }
            catch
            {
                // Ошибка в обработчике прогресса не должна ломать прошивку.
            }
        }

        AvrdudeResult Fail(string message)
        {
            stopwatch.Stop();
            return new AvrdudeResult
            {
                Succeeded = false,
                ExitCode = -1,
                Duration = stopwatch.Elapsed,
                Output = message,
                CommandLine = invocation.CommandLine,
                Error = message
            };
        }

        if (string.IsNullOrWhiteSpace(invocation.ExecutablePath))
            return Fail("Не указан путь к avrdude.exe.");

        var executable = invocation.ExecutablePath.Trim();

        // Если путь абсолютный или относительный с каталогом — проверяем его заранее,
        // чтобы показать понятное сообщение вместо Win32Exception.
        if (Path.IsPathFullyQualified(executable) || executable.Contains(Path.DirectorySeparatorChar) ||
            executable.Contains(Path.AltDirectorySeparatorChar))
        {
            if (!File.Exists(executable))
                return Fail($"Файл AVRDUDE не найден: {executable}");
        }

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory
        };

        foreach (var argument in invocation.Arguments)
            psi.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Emit(e.Data);

        try
        {
            if (!process.Start())
                return Fail("Не удалось запустить AVRDUDE.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return Fail($"Не удалось запустить AVRDUDE: {ex.Message}");
        }

        process.BeginOutputReadLine();

        var realProgressSeen = 0;
        var progressParser = onProgress is null
            ? null
            : new AvrdudeProgressParser(
                progress =>
                {
                    Volatile.Write(ref realProgressSeen, 1);
                    ReportProgress(progress);
                },
                invocation.ProgressTitle);

        // stderr читаем вручную: AVRDUDE печатает прогресс хешами без переводов строки,
        // поэтому построчный BeginErrorReadLine не позволяет видеть промежуточные проценты.
        var errorTask = ReadErrorStreamAsync(process.StandardError, Emit, progressParser);

        using var simulationCts = new CancellationTokenSource();
        var simulationTask = onProgress is not null && invocation.EstimatedProgressDuration is { } estimate
            ? SimulateProgressAsync(
                estimate,
                invocation,
                ReportProgress,
                () => Volatile.Read(ref realProgressSeen) != 0,
                simulationCts.Token)
            : null;

        var timedOut = false;
        var cancelled = false;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (invocation.Timeout > TimeSpan.Zero)
            timeoutCts.CancelAfter(invocation.Timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                Emit("Операция отменена пользователем.");
            }
            else
            {
                timedOut = true;
                Emit($"Превышен таймаут ожидания AVRDUDE ({invocation.Timeout.TotalSeconds:0.#} с). " +
                     "Если операция выполняется медленно, увеличьте базовый таймаут в настройках или выберите частоту ISP выше.");
            }

            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Процесс мог завершиться между проверкой и Kill.
            }

            try
            {
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Игнорируем: ниже всё равно вернём неуспешный результат.
            }
        }
        finally
        {
            simulationCts.Cancel();
        }

        if (simulationTask is not null)
        {
            try
            {
                await simulationTask.ConfigureAwait(false);
            }
            catch
            {
                // Таймерная имитация не должна влиять на результат прошивки.
            }
        }

        // Даём stdout/stderr дочитать оставшиеся данные и завершаем обработчики.
        try
        {
            process.WaitForExit();
        }
        catch
        {
            // Игнорируем.
        }

        try
        {
            await errorTask.ConfigureAwait(false);
        }
        catch
        {
            // Поток уже закрыт или процесс завершён.
        }

        stopwatch.Stop();

        var exitCode = -1;
        try
        {
            exitCode = process.ExitCode;
        }
        catch
        {
            // Процесс не запускался — остаётся -1.
        }

        var succeeded = !timedOut && !cancelled && exitCode == 0;
        string? error = null;
        if (timedOut)
            error = $"AVRDUDE не ответил за {invocation.Timeout.TotalSeconds:0.#} с. " +
                    "Увеличьте базовый таймаут или выберите частоту ISP выше.";
        else if (cancelled)
            error = "Операция отменена.";
        else if (exitCode != 0)
            error = $"AVRDUDE завершился с кодом {exitCode}.";

        if (succeeded && onProgress is not null && invocation.EstimatedProgressDuration is not null &&
            Volatile.Read(ref realProgressSeen) == 0)
        {
            ReportProgress(new AvrdudeProgress(
                invocation.ProgressTitle ?? "Операция", 100, IsEstimated: true));
        }

        string output;
        lock (outputLock)
            output = outputBuilder.ToString();

        return new AvrdudeResult
        {
            Succeeded = succeeded,
            ExitCode = exitCode,
            TimedOut = timedOut,
            Cancelled = cancelled,
            Duration = stopwatch.Elapsed,
            Output = output,
            CommandLine = invocation.CommandLine,
            Error = error
        };
    }

    private static async Task ReadErrorStreamAsync(
        StreamReader reader, Action<string?> emitLine, AvrdudeProgressParser? progressParser)
    {
        var buffer = new char[1024];
        var line = new StringBuilder();

        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
            if (read <= 0)
                break;

            var chunk = new string(buffer, 0, read);
            progressParser?.Feed(chunk);

            foreach (var ch in chunk)
            {
                if (ch is '\r' or '\n')
                {
                    if (line.Length > 0)
                    {
                        emitLine(line.ToString());
                        line.Clear();
                    }
                }
                else
                {
                    line.Append(ch);
                }
            }
        }

        if (line.Length > 0)
            emitLine(line.ToString());
    }

    private static async Task SimulateProgressAsync(
        TimeSpan estimatedDuration,
        AvrdudeInvocation invocation,
        Action<AvrdudeProgress> report,
        Func<bool> hasRealProgress,
        CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var title = invocation.ProgressTitle ?? "Операция";
        var duration = Math.Max(0.2, estimatedDuration.TotalSeconds);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                if (hasRealProgress())
                    break;

                var fraction = Math.Min(0.95, watch.Elapsed.TotalSeconds / duration);
                report(new AvrdudeProgress(title, (int)Math.Floor(fraction * 100), IsEstimated: true));
            }
        }
        catch (OperationCanceledException)
        {
            // Операция завершилась раньше расчётного времени.
        }
    }
}
