using System.Text;

namespace AvrProgrammer.Core.Avrdude;

/// <summary>Прогресс чтения/записи памяти: реальный от AVRDUDE или оценённый по таймеру.</summary>
public sealed record AvrdudeProgress(string? Title, int Percent, bool IsEstimated);

/// <summary>
/// Разбирает поток stderr AVRDUDE в не-TTY режиме. AVRDUDE печатает прогресс в виде
/// «Writing | #####... | 100% 0.01s», без переводов строки до завершения.
/// </summary>
public sealed class AvrdudeProgressParser
{
    private static readonly string[] Headers =
    [
        "Reading/Writing", "Reading", "Writing", "Erasing", "Caching"
    ];

    private readonly Action<AvrdudeProgress> _report;
    private readonly string? _titleOverride;
    private readonly StringBuilder _line = new();
    private string? _header;
    private int _hashCount;
    private int _lastReportedPercent = -1;

    public AvrdudeProgressParser(Action<AvrdudeProgress> report, string? titleOverride = null)
    {
        _report = report ?? throw new ArgumentNullException(nameof(report));
        _titleOverride = string.IsNullOrWhiteSpace(titleOverride) ? null : titleOverride;
    }

    public void Feed(string chunk)
    {
        if (string.IsNullOrEmpty(chunk))
            return;

        foreach (var ch in chunk)
        {
            if (_header is null)
            {
                if (ch is '\r' or '\n')
                {
                    _line.Clear();
                    continue;
                }

                _line.Append(ch);
                if (TryFindHeader(out var headerEnd))
                {
                    _hashCount = 0;
                    _lastReportedPercent = -1;

                    for (var i = headerEnd; i < _line.Length; i++)
                    {
                        if (_line[i] == '#')
                            _hashCount++;
                    }

                    Report(0);
                    if (_hashCount > 0)
                        Report(_hashCount * 2);
                }
                else if (_line.Length > 512)
                {
                    // Длинная строка без перевода строки не может быть заголовком прогресса.
                    _line.Remove(0, _line.Length - 256);
                }

                continue;
            }

            if (ch is '\r' or '\n')
            {
                _header = null;
                _line.Clear();
                _hashCount = 0;
                _lastReportedPercent = -1;
                continue;
            }

            _line.Append(ch);
            if (ch == '#')
            {
                _hashCount++;
                Report(_hashCount * 2);
            }
        }
    }

    private void Report(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (percent == _lastReportedPercent)
            return;

        _lastReportedPercent = percent;
        _report(new AvrdudeProgress(_titleOverride ?? _header, percent, IsEstimated: false));
    }

    private bool TryFindHeader(out int headerEnd)
    {
        var text = _line.ToString();
        foreach (var header in Headers)
        {
            var marker = header + " | ";
            if (!text.StartsWith(marker, StringComparison.Ordinal))
                continue;

            _header = header;
            headerEnd = marker.Length;
            return true;
        }

        _header = null;
        headerEnd = 0;
        return false;
    }
}
