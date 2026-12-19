using AvrProgrammer.Core.Hex;

namespace AvrProgrammer.Core.Serial;

public enum SerialByteOrder
{
    LittleEndian,
    BigEndian
}

public sealed class SerialNumberException : Exception
{
    public SerialNumberException(string message) : base(message)
    {
    }
}

/// <summary>Параметры пакетной генерации серийных номеров.</summary>
public sealed record SerialNumberSettings(
    uint Address,
    int ByteLength,
    SerialByteOrder Order,
    ulong Start,
    ulong Step,
    int Count)
{
    public ulong MaxValue => ByteLength switch
    {
        >= 1 and < 8 => (1UL << (8 * ByteLength)) - 1,
        8 => ulong.MaxValue,
        _ => 0
    };

    public void Validate()
    {
        if (ByteLength is < 1 or > 8)
            throw new SerialNumberException("Длина серийного номера должна быть от 1 до 8 байт.");
        if (Count < 1)
            throw new SerialNumberException("Количество устройств должно быть не меньше 1.");
        if (Start > MaxValue)
            throw new SerialNumberException(
                $"Начальный номер 0x{Start:X} не помещается в {ByteLength} байт (максимум 0x{MaxValue:X}).");

        var steps = (ulong)(Count - 1);
        if (Step > 0 && steps > (MaxValue - Start) / Step)
            throw new SerialNumberException(
                $"Диапазон номеров выходит за пределы {ByteLength}-байтового значения (максимум 0x{MaxValue:X}).");
        if (Step == 0 && Start > MaxValue)
            throw new SerialNumberException("Начальный номер вне допустимого диапазона.");
    }

    public ulong ValueAt(int index)
    {
        if (index < 0 || index >= Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        if (Step == 0)
            return Start;

        var delta = checked((ulong)index * Step);
        var value = checked(Start + delta);
        if (value > MaxValue)
            throw new SerialNumberException("Серийный номер вышел за пределы допустимого диапазона.");
        return value;
    }

    public string FormatValue(ulong value) => SerialNumberCodec.FormatValue(value, ByteLength);

    public override string ToString() =>
        $"{ByteLength} байт @ 0x{Address:X}, {Order}, start={FormatValue(Start)}, step={Step}, count={Count}";
}

public static class SerialNumberCodec
{
    public static string FormatValue(ulong value, int byteLength)
    {
        if (byteLength is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(byteLength));
        return "0x" + value.ToString($"X{byteLength * 2}");
    }

    public static string FormatBytes(ReadOnlySpan<byte> bytes) =>
        string.Join(' ', bytes.ToArray().Select(b => b.ToString("X2")));

    public static byte[] Encode(ulong value, int byteLength, SerialByteOrder order)
    {
        if (byteLength is < 1 or > 8)
            throw new SerialNumberException("Длина серийного номера должна быть от 1 до 8 байт.");

        var max = byteLength == 8 ? ulong.MaxValue : (1UL << (8 * byteLength)) - 1;
        if (value > max)
            throw new SerialNumberException(
                $"Значение 0x{value:X} не помещается в {byteLength} байт (максимум 0x{max:X}).");

        var bytes = new byte[byteLength];
        for (var i = 0; i < byteLength; i++)
        {
            var shift = 8 * (order == SerialByteOrder.BigEndian ? byteLength - 1 - i : i);
            bytes[i] = (byte)(value >> shift);
        }

        return bytes;
    }

    public static ulong Decode(ReadOnlySpan<byte> bytes, SerialByteOrder order)
    {
        if (bytes.Length is < 1 or > 8)
            throw new SerialNumberException("Длина серийного номера должна быть от 1 до 8 байт.");

        ulong value = 0;

        if (order == SerialByteOrder.BigEndian)
        {
            foreach (var b in bytes)
                value = (value << 8) | b;
            return value;
        }

        // Для little-endian байты идут от младшего к старшему — собираем в обратном порядке.
        for (var i = bytes.Length - 1; i >= 0; i--)
            value = (value << 8) | bytes[i];
        return value;
    }

    /// <summary>
    /// Проверяет, что диапазон серийного номера помещается во flash (если размер известен),
    /// иначе — в загруженный диапазон данных HEX-файла.
    /// </summary>
    public static void ValidateAddress(IntelHexFile source, uint address, int byteLength, uint? flashSize)
    {
        if (byteLength is < 1 or > 8)
            throw new SerialNumberException("Длина серийного номера должна быть от 1 до 8 байт.");
        if ((ulong)address + (uint)byteLength > (ulong)uint.MaxValue + 1)
            throw new SerialNumberException("Адрес серийного номера выходит за пределы 32-битного адресного пространства.");

        if (flashSize is > 0)
        {
            if ((ulong)address + (uint)byteLength > flashSize.Value)
                throw new SerialNumberException(
                    $"Область серийного номера 0x{address:X}…0x{address + (uint)byteLength - 1:X} " +
                    $"выходит за пределы flash ({flashSize.Value} байт).");
            return;
        }

        if (source.ByteCount == 0)
            throw new SerialNumberException("HEX-файл не содержит данных.");
        if (address < source.MinAddress || (ulong)address + (uint)byteLength > source.MaxAddressExclusive)
            throw new SerialNumberException(
                $"Область серийного номера 0x{address:X}…0x{address + (uint)byteLength - 1:X} выходит за пределы " +
                $"данных HEX-файла (0x{source.MinAddress:X}…0x{source.MaxAddressExclusive - 1:X}).");
    }

    /// <summary>Возвращает копию прошивки с записанным по адресу серийным номером.</summary>
    public static IntelHexFile Patch(
        IntelHexFile source, uint address, int byteLength, SerialByteOrder order, ulong value, uint? flashSize = null)
    {
        ValidateAddress(source, address, byteLength, flashSize);
        var bytes = Encode(value, byteLength, order);
        return source.WithBytes(address, bytes);
    }
}
