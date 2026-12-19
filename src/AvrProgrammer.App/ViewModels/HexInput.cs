using System.Globalization;

namespace AvrProgrammer.App.ViewModels;

public static class HexInput
{
    /// <summary>Строгий разбор байта для полей ввода: ровно две hex-цифры, префикс 0x необязателен.</summary>
    public static bool TryParseByteExact(string? text, out byte value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var token = text.Trim();
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            token = token[2..];

        if (token.Length != 2)
            return false;

        return byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Мягкий разбор байта для сохранённых значений: 1–2 hex-цифры, префикс 0x необязателен.</summary>
    public static bool TryParseByteLoose(string? text, out byte value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var token = text.Trim();
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            token = token[2..];

        if (token.Length is < 1 or > 2)
            return false;

        return byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    public static string ToHex(byte value) => $"0x{value:X2}";

    /// <summary>Адреса и номера: десятичное число или hex с префиксом 0x.</summary>
    public static bool TryParseUInt64(string? text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var token = text.Trim().Replace("_", string.Empty);

        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(token[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);

        return ulong.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryParseUInt32(string? text, out uint value)
    {
        value = 0;
        if (!TryParseUInt64(text, out var parsed) || parsed > uint.MaxValue)
            return false;

        value = (uint)parsed;
        return true;
    }

    public static bool TryParseDouble(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var token = text.Trim().Replace(',', '.');
        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static string FormatAddress(uint address) => $"0x{address:X}";
}
