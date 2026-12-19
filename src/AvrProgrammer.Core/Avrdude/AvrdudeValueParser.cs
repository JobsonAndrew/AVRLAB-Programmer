using System.Globalization;
using System.Text.RegularExpressions;

namespace AvrProgrammer.Core.Avrdude;

/// <summary>Разбор вывода AVRDUDE в формате 'h' (список 0x-байтов).</summary>
public static partial class AvrdudeValueParser
{
    [GeneratedRegex(@"[\s,;]+", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorRegex();

    public static byte[] ParseHexByteList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("AVRDUDE вернул пустое значение.");

        var tokens = SeparatorRegex().Split(text.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToArray();

        if (tokens.Length == 0)
            throw new FormatException("AVRDUDE вернул пустое значение.");

        var result = new byte[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i].Trim();
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                token = token[2..];

            if (!byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                throw new FormatException($"Не удалось разобрать значение AVRDUDE «{tokens[i]}».");
            result[i] = value;
        }

        return result;
    }

    public static byte ParseSingleByte(string? text)
    {
        var bytes = ParseHexByteList(text);
        if (bytes.Length != 1)
            throw new FormatException($"Ожидался один байт, получено {bytes.Length}.");
        return bytes[0];
    }
}
