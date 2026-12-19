using AvrProgrammer.Core.Hex;
using AvrProgrammer.Core.Serial;

namespace AvrProgrammer.Core.Tests;

public sealed class SerialNumberTests
{
    [Fact]
    public void Encode_FourByteLittleEndian()
    {
        var bytes = SerialNumberCodec.Encode(0x12345678, 4, SerialByteOrder.LittleEndian);

        Assert.Equal(new byte[] { 0x78, 0x56, 0x34, 0x12 }, bytes);
    }

    [Fact]
    public void Encode_FourByteBigEndian()
    {
        var bytes = SerialNumberCodec.Encode(0x12345678, 4, SerialByteOrder.BigEndian);

        Assert.Equal(new byte[] { 0x12, 0x34, 0x56, 0x78 }, bytes);
    }

    [Fact]
    public void Encode_OneAndEightBytes()
    {
        Assert.Equal(new byte[] { 0xFE }, SerialNumberCodec.Encode(0xFE, 1, SerialByteOrder.BigEndian));
        Assert.Equal(new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF },
            SerialNumberCodec.Encode(0x0123456789ABCDEF, 8, SerialByteOrder.BigEndian));
        Assert.Equal(new byte[] { 0xEF, 0xCD, 0xAB, 0x89, 0x67, 0x45, 0x23, 0x01 },
            SerialNumberCodec.Encode(0x0123456789ABCDEF, 8, SerialByteOrder.LittleEndian));
    }

    [Fact]
    public void Encode_RejectsOverflowAndBadLength()
    {
        Assert.Throws<SerialNumberException>(() =>
            SerialNumberCodec.Encode(0x1_0000_0000, 4, SerialByteOrder.LittleEndian));
        Assert.Throws<SerialNumberException>(() =>
            SerialNumberCodec.Encode(1, 0, SerialByteOrder.LittleEndian));
        Assert.Throws<SerialNumberException>(() =>
            SerialNumberCodec.Encode(1, 9, SerialByteOrder.LittleEndian));
    }

    [Theory]
    [InlineData(0x12345678UL, 4, SerialByteOrder.LittleEndian)]
    [InlineData(0x12345678UL, 4, SerialByteOrder.BigEndian)]
    [InlineData(0x12UL, 1, SerialByteOrder.BigEndian)]
    [InlineData(0x0123456789ABCDEFUL, 8, SerialByteOrder.BigEndian)]
    [InlineData(0x0123456789ABCDEFUL, 8, SerialByteOrder.LittleEndian)]
    public void Decode_IsInverseOfEncode(ulong value, int length, SerialByteOrder order)
    {
        var bytes = SerialNumberCodec.Encode(value, length, order);
        Assert.Equal(value, SerialNumberCodec.Decode(bytes, order));
    }

    [Fact]
    public void Settings_Validate_AcceptsValidSeries()
    {
        var settings = new SerialNumberSettings(0x100, 4, SerialByteOrder.LittleEndian, 1, 2, 10);

        settings.Validate();

        Assert.Equal(1UL, settings.ValueAt(0));
        Assert.Equal(19UL, settings.ValueAt(9));
        Assert.Equal("0x00000013", settings.FormatValue(settings.ValueAt(9)));
    }

    [Fact]
    public void Settings_Validate_RejectsOverflowOfRange()
    {
        var settings = new SerialNumberSettings(0, 4, SerialByteOrder.LittleEndian, 0xFFFFFFFE, 1, 4);

        var ex = Assert.Throws<SerialNumberException>(settings.Validate);

        Assert.Contains("4-байтового", ex.Message);
    }

    [Fact]
    public void Settings_Validate_RejectsStartBeyondLength()
    {
        var settings = new SerialNumberSettings(0, 2, SerialByteOrder.BigEndian, 0x10000, 1, 1);

        Assert.Throws<SerialNumberException>(settings.Validate);
    }

    [Fact]
    public void Settings_Validate_RejectsZeroCountAndBadLength()
    {
        Assert.Throws<SerialNumberException>(() =>
            new SerialNumberSettings(0, 4, SerialByteOrder.BigEndian, 1, 1, 0).Validate());
        Assert.Throws<SerialNumberException>(() =>
            new SerialNumberSettings(0, 0, SerialByteOrder.BigEndian, 1, 1, 1).Validate());
    }

    [Fact]
    public void Settings_ZeroStep_ReturnsSameValueForAllDevices()
    {
        var settings = new SerialNumberSettings(0, 4, SerialByteOrder.BigEndian, 7, 0, 3);

        settings.Validate();

        Assert.Equal([7UL, 7UL, 7UL], Enumerable.Range(0, 3).Select(settings.ValueAt));
    }

    [Fact]
    public void Patch_ReplacesBytesAtAddressAndPreservesOthers()
    {
        var source = IntelHexFile.FromBytes(0x100, Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        var original = source.GetBytes(0x100, 32);

        var patched = SerialNumberCodec.Patch(source, 0x110, 4, SerialByteOrder.BigEndian, 0xA1B2C3D4, flashSize: 1024);

        var result = patched.GetBytes(0x100, 32);
        Assert.Equal(new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 }, result[0x10..0x14]);
        Assert.Equal(original[..0x10], result[..0x10]);
        Assert.Equal(original[0x14..], result[0x14..]);
        Assert.Equal(original, source.GetBytes(0x100, 32));
    }

    [Fact]
    public void Patch_CanWriteOutsideLoadedButInsideFlash()
    {
        var source = IntelHexFile.FromBytes(0, [0x0C, 0x94, 0x00, 0x00]);

        var patched = SerialNumberCodec.Patch(source, 0x100, 2, SerialByteOrder.BigEndian, 0x1234, flashSize: 1024);

        Assert.Equal(0x12, patched.Data[0x100]);
        Assert.Equal(0x34, patched.Data[0x101]);
        Assert.Equal(4, source.ByteCount);
    }

    [Fact]
    public void Patch_RejectsAddressOutsideFlash()
    {
        var source = IntelHexFile.FromBytes(0, new byte[16]);

        var ex = Assert.Throws<SerialNumberException>(() =>
            SerialNumberCodec.Patch(source, 0x3FF, 4, SerialByteOrder.LittleEndian, 1, flashSize: 1024));

        Assert.Contains("выходит за пределы flash", ex.Message);
    }

    [Fact]
    public void Patch_WithoutFlashSize_RequiresLoadedRange()
    {
        var source = IntelHexFile.FromBytes(0x100, new byte[16]);

        var ex = Assert.Throws<SerialNumberException>(() =>
            SerialNumberCodec.Patch(source, 0x1000, 4, SerialByteOrder.LittleEndian, 1));

        Assert.Contains("данных HEX-файла", ex.Message);
    }

    [Fact]
    public void Patch_ResultSurvivesHexRoundTrip()
    {
        var source = IntelHexFile.FromBytes(0x100, new byte[32]);

        var patched = SerialNumberCodec.Patch(source, 0x104, 4, SerialByteOrder.LittleEndian, 0xDEADBEEF, 32768);
        var roundTrip = IntelHexFile.Parse(patched.ToText());

        Assert.Equal(new byte[] { 0xEF, 0xBE, 0xAD, 0xDE }, roundTrip.GetBytes(0x104, 4));
    }
}
