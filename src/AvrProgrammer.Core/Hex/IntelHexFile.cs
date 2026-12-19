using System.Text;

namespace AvrProgrammer.Core.Hex;

/// <summary>Ошибка формата Intel HEX с указанием строки.</summary>
public sealed class IntelHexException : Exception
{
    public int LineNumber { get; }

    public IntelHexException(string message, int lineNumber = 0, Exception? inner = null)
        : base(lineNumber > 0 ? $"Строка {lineNumber}: {message}" : message, inner)
    {
        LineNumber = lineNumber;
    }
}

public sealed record HexSegment(uint Address, byte[] Bytes);

/// <summary>
/// Разбор и каноническая запись Intel HEX (I8HEX/I16HEX/I32HEX).
/// Поддерживаются записи типов 00, 01, 02, 03, 04 и 05.
/// </summary>
public sealed class IntelHexFile
{
    private readonly SortedDictionary<uint, byte> _data;

    private IntelHexFile(SortedDictionary<uint, byte> data, uint? startLinearAddress)
    {
        _data = data;
        StartLinearAddress = startLinearAddress;
    }

    public IReadOnlyDictionary<uint, byte> Data => _data;

    public uint? StartLinearAddress { get; }

    public int ByteCount => _data.Count;

    public uint MinAddress => _data.Count == 0 ? 0u : _data.Keys.First();

    public uint MaxAddressExclusive => _data.Count == 0 ? 0u : _data.Keys.Last() + 1u;

    public static IntelHexFile FromBytes(uint startAddress, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
            throw new ArgumentException("Пустой образ данных.", nameof(bytes));

        var data = new SortedDictionary<uint, byte>();
        for (var i = 0; i < bytes.Length; i++)
            data[checked(startAddress + (uint)i)] = bytes[i];

        return new IntelHexFile(data, null);
    }

    public static IntelHexFile Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IntelHexException($"Не удалось прочитать файл «{path}»: {ex.Message}", inner: ex);
        }

        return Parse(text);
    }

    public static IntelHexFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var data = new SortedDictionary<uint, byte>();
        uint? startLinearAddress = null;
        uint upperBase = 0;
        var sawEof = false;
        var lineNumber = 0;

        foreach (var rawLine in text.Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (sawEof)
                break;

            if (line[0] != ':')
                throw new IntelHexException("запись должна начинаться с символа ':'", lineNumber);

            byte[] bytes;
            try
            {
                bytes = Convert.FromHexString(line.AsSpan(1));
            }
            catch (FormatException ex)
            {
                throw new IntelHexException("некорректные шестнадцатеричные данные", lineNumber, ex);
            }

            if (bytes.Length < 5)
                throw new IntelHexException("слишком короткая запись", lineNumber);

            var count = bytes[0];
            if (bytes.Length != count + 5)
                throw new IntelHexException(
                    $"длина записи {bytes.Length - 5} не совпадает с полем count={count}", lineNumber);

            var sum = 0;
            foreach (var b in bytes)
                sum += b;
            if ((sum & 0xFF) != 0)
                throw new IntelHexException("неверная контрольная сумма", lineNumber);

            var offset = (uint)((bytes[1] << 8) | bytes[2]);
            var type = bytes[3];

            switch (type)
            {
                case 0x00:
                    for (var i = 0; i < count; i++)
                    {
                        var address = (ulong)upperBase + offset + (uint)i;
                        if (address > uint.MaxValue)
                            throw new IntelHexException("адрес данных выходит за пределы 32-битного пространства", lineNumber);
                        data[(uint)address] = bytes[4 + i];
                    }
                    break;

                case 0x01:
                    if (count != 0)
                        throw new IntelHexException("запись EOF не должна содержать данных", lineNumber);
                    sawEof = true;
                    break;

                case 0x02:
                    if (count != 2)
                        throw new IntelHexException("запись типа 02 должна содержать 2 байта", lineNumber);
                    upperBase = (uint)((bytes[4] << 8) | bytes[5]) << 4;
                    break;

                case 0x03:
                    if (count != 4)
                        throw new IntelHexException("запись типа 03 должна содержать 4 байта", lineNumber);
                    // Стартовый адрес в формате CS:IP для AVR не используется — принимаем и игнорируем.
                    break;

                case 0x04:
                    if (count != 2)
                        throw new IntelHexException("запись типа 04 должна содержать 2 байта", lineNumber);
                    upperBase = (uint)((bytes[4] << 8) | bytes[5]) << 16;
                    break;

                case 0x05:
                    if (count != 4)
                        throw new IntelHexException("запись типа 05 должна содержать 4 байта", lineNumber);
                    startLinearAddress = ((uint)bytes[4] << 24) | ((uint)bytes[5] << 16) |
                                         ((uint)bytes[6] << 8) | bytes[7];
                    break;

                default:
                    throw new IntelHexException($"неподдерживаемый тип записи 0x{type:X2}", lineNumber);
            }
        }

        if (!sawEof)
            throw new IntelHexException("отсутствует завершающая запись EOF (:00000001FF)");
        if (data.Count == 0)
            throw new IntelHexException("файл не содержит данных");

        return new IntelHexFile(data, startLinearAddress);
    }

    /// <summary>Непрерывные участки данных (без дыр).</summary>
    public IReadOnlyList<HexSegment> GetSegments()
    {
        var result = new List<HexSegment>();
        if (_data.Count == 0)
            return result;

        uint segmentStart = 0;
        uint previous = 0;
        var buffer = new List<byte>();

        foreach (var pair in _data)
        {
            if (buffer.Count == 0)
            {
                segmentStart = pair.Key;
            }
            else if (pair.Key != previous + 1)
            {
                result.Add(new HexSegment(segmentStart, buffer.ToArray()));
                buffer.Clear();
                segmentStart = pair.Key;
            }

            buffer.Add(pair.Value);
            previous = pair.Key;
        }

        if (buffer.Count > 0)
            result.Add(new HexSegment(segmentStart, buffer.ToArray()));

        return result;
    }

    public byte[] GetBytes(uint address, int length, byte fill = 0xFF)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var start = (ulong)address + (uint)length;
        if (start > (ulong)uint.MaxValue + 1)
            throw new ArgumentOutOfRangeException(nameof(length));

        var result = new byte[length];
        Array.Fill(result, fill);

        for (var i = 0; i < length; i++)
        {
            var a = address + (uint)i;
            if (_data.TryGetValue(a, out var value))
                result[i] = value;
        }

        return result;
    }

    /// <summary>Возвращает копию файла с заменёнными байтами по указанному адресу.</summary>
    public IntelHexFile WithBytes(uint address, ReadOnlySpan<byte> values)
    {
        if (values.Length == 0)
            return this;
        if ((ulong)address + (uint)values.Length > (ulong)uint.MaxValue + 1)
            throw new ArgumentOutOfRangeException(nameof(address));

        var copy = new SortedDictionary<uint, byte>(_data);
        for (var i = 0; i < values.Length; i++)
            copy[checked(address + (uint)i)] = values[i];

        return new IntelHexFile(copy, StartLinearAddress);
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        uint currentHigh = 0;
        var highInitialized = false;

        foreach (var segment in GetSegments())
        {
            var position = segment.Address;
            var consumed = 0;

            while (consumed < segment.Bytes.Length)
            {
                var high = position >> 16;
                if ((!highInitialized && high != 0) || (highInitialized && high != currentHigh))
                {
                    AppendRecord(sb, 0x04, 0x0000, [(byte)(high >> 8), (byte)high]);
                    currentHigh = high;
                }
                highInitialized = true;

                var toBoundary = 0x10000 - (int)(position & 0xFFFF);
                var chunk = Math.Min(16, Math.Min(segment.Bytes.Length - consumed, toBoundary));
                AppendRecord(sb, 0x00, (ushort)(position & 0xFFFF), segment.Bytes.AsSpan(consumed, chunk));

                position += (uint)chunk;
                consumed += chunk;
            }
        }

        if (StartLinearAddress is { } start)
        {
            AppendRecord(sb, 0x05, 0x0000,
                [(byte)(start >> 24), (byte)(start >> 16), (byte)(start >> 8), (byte)start]);
        }

        sb.Append(":00000001FF\n");
        return sb.ToString();
    }

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(path, ToText(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void AppendRecord(StringBuilder sb, byte type, ushort address, ReadOnlySpan<byte> payload)
    {
        var sum = payload.Length + (address >> 8) + (address & 0xFF) + type;
        sb.Append(':');
        sb.Append(payload.Length.ToString("X2"));
        sb.Append(address.ToString("X4"));
        sb.Append(type.ToString("X2"));

        foreach (var b in payload)
        {
            sb.Append(b.ToString("X2"));
            sum += b;
        }

        sb.Append(((byte)(0x100 - (sum & 0xFF)) & 0xFF).ToString("X2"));
        sb.Append('\n');
    }
}
