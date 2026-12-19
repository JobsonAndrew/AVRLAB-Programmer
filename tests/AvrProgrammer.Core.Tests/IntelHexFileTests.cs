using AvrProgrammer.Core.Hex;

namespace AvrProgrammer.Core.Tests;

public sealed class IntelHexFileTests
{
    [Fact]
    public void Parse_ReadsKnownDataRecordAndEof()
    {
        const string text = ":10010000214601360121470136007EFE09D2190140\n:00000001FF\n";

        var hex = IntelHexFile.Parse(text);

        Assert.Equal(16, hex.ByteCount);
        Assert.Equal(0x0100u, hex.MinAddress);
        Assert.Equal(0x0110u, hex.MaxAddressExclusive);
        Assert.Equal(0x21, hex.Data[0x0100]);
        Assert.Equal(0x01, hex.Data[0x010F]);
        Assert.Null(hex.StartLinearAddress);
    }

    [Fact]
    public void Parse_ReportsLineNumberForBadChecksum()
    {
        var badRecord = HexTestHelper.DataRecord(0, 0xAA);
        badRecord = badRecord[..^2] + "00";
        var text = HexTestHelper.DataRecord(0, 0xAA) + "\n" + badRecord + "\n" + HexTestHelper.EofRecord + "\n";

        var ex = Assert.Throws<IntelHexException>(() => IntelHexFile.Parse(text));

        Assert.Equal(2, ex.LineNumber);
        Assert.Contains("контрольная сумма", ex.Message);
    }

    [Fact]
    public void Parse_RequiresEofRecord()
    {
        var ex = Assert.Throws<IntelHexException>(() => IntelHexFile.Parse(HexTestHelper.DataRecord(0, 1, 2, 3)));

        Assert.Contains("EOF", ex.Message);
    }

    [Fact]
    public void Parse_RequiresData()
    {
        var ex = Assert.Throws<IntelHexException>(() => IntelHexFile.Parse(HexTestHelper.EofRecord));

        Assert.Contains("не содержит данных", ex.Message);
    }

    [Fact]
    public void Parse_RejectsRecordWithWrongLength()
    {
        // count=2, но после поля count идёт только один байт данных и контрольная сумма
        var line = ":0200000001FE";
        var ex = Assert.Throws<IntelHexException>(() => IntelHexFile.Parse(line + "\n" + HexTestHelper.EofRecord));

        Assert.Contains("не совпадает", ex.Message);
    }

    [Fact]
    public void Parse_AppliesExtendedLinearAddress()
    {
        var text = string.Join('\n',
            HexTestHelper.Record(4, 0, 0x00, 0x01),
            HexTestHelper.DataRecord(0x0010, 0xAA, 0xBB),
            HexTestHelper.Record(4, 0, 0x00, 0x02),
            HexTestHelper.DataRecord(0x0020, 0xCC),
            HexTestHelper.EofRecord) + "\n";

        var hex = IntelHexFile.Parse(text);

        Assert.Equal(0xAA, hex.Data[0x10010]);
        Assert.Equal(0xBB, hex.Data[0x10011]);
        Assert.Equal(0xCC, hex.Data[0x20020]);
    }

    [Fact]
    public void Parse_AppliesExtendedSegmentAddress()
    {
        var text = string.Join('\n',
            HexTestHelper.Record(2, 0, 0x10, 0x00),
            HexTestHelper.DataRecord(0x0010, 0x55),
            HexTestHelper.EofRecord) + "\n";

        var hex = IntelHexFile.Parse(text);

        Assert.Equal(0x55, hex.Data[0x10010]);
    }

    [Fact]
    public void Parse_PreservesStartLinearAddress()
    {
        var text = string.Join('\n',
            HexTestHelper.DataRecord(0, 1),
            HexTestHelper.Record(5, 0, 0x00, 0x00, 0x01, 0x00),
            HexTestHelper.EofRecord) + "\n";

        var hex = IntelHexFile.Parse(text);

        Assert.Equal(0x100u, hex.StartLinearAddress);
    }

    [Fact]
    public void Parse_AcceptsStartSegmentAddressRecord()
    {
        var text = string.Join('\n',
            HexTestHelper.Record(3, 0, 0x12, 0x34, 0x56, 0x78),
            HexTestHelper.DataRecord(0, 1),
            HexTestHelper.EofRecord) + "\n";

        var hex = IntelHexFile.Parse(text);

        Assert.Equal(1, hex.ByteCount);
        Assert.Null(hex.StartLinearAddress);
    }

    [Fact]
    public void Parse_RejectsUnsupportedRecordType()
    {
        var text = HexTestHelper.Record(6, 0, 0) + "\n" + HexTestHelper.EofRecord;

        var ex = Assert.Throws<IntelHexException>(() => IntelHexFile.Parse(text));

        Assert.Contains("0x06", ex.Message);
    }

    [Fact]
    public void Write_EmitsExtendedLinearAddressAt64KBoundary()
    {
        var source = IntelHexFile.FromBytes(0xFFF0, new byte[0x30]);
        var text = source.ToText();

        Assert.Contains(":020000040001F9", text);
        Assert.Equal(":00000001FF", text.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1]);

        var roundTrip = IntelHexFile.Parse(text);
        Assert.Equal(source.ByteCount, roundTrip.ByteCount);
        Assert.Equal(0xFFF0u, roundTrip.MinAddress);
        Assert.Equal(0x10020u, roundTrip.MaxAddressExclusive);
        Assert.Equal(0, roundTrip.Data[0xFFFF]);
        Assert.Equal(0, roundTrip.Data[0x10000]);
    }

    [Fact]
    public void Write_DoesNotCross64KBoundaryInOneDataRecord()
    {
        var hex = IntelHexFile.FromBytes(0xFFF8, new byte[16]);

        var dataLines = hex.ToText().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.StartsWith(":") && l[7] == '0' && l[8] == '0')
            .ToArray();

        Assert.NotEmpty(dataLines);
        Assert.All(dataLines, line =>
        {
            var address = Convert.ToUInt16(line.Substring(3, 4), 16);
            var count = Convert.ToInt32(line.Substring(1, 2), 16);
            Assert.True(address + count <= 0x10000, $"Запись пересекает границу 64 КБ: {line}");
        });
    }

    [Fact]
    public void RoundTrip_PreservesSparseDataAndStartAddress()
    {
        var source = IntelHexFile.Parse(string.Join('\n',
            HexTestHelper.Record(4, 0, 0x00, 0x00),
            HexTestHelper.DataRecord(0x0100, 1, 2, 3),
            HexTestHelper.DataRecord(0x0103, 4),
            HexTestHelper.Record(4, 0, 0x00, 0x03),
            HexTestHelper.DataRecord(0x0005, 9, 8, 7),
            HexTestHelper.Record(5, 0, 0x00, 0x03, 0x00, 0x05),
            HexTestHelper.EofRecord) + "\n");

        var text = source.ToText();
        var roundTrip = IntelHexFile.Parse(text);

        Assert.Equal(source.Data, roundTrip.Data);
        Assert.Equal(0x30005u, roundTrip.StartLinearAddress);
        Assert.Equal(source.MinAddress, roundTrip.MinAddress);
        Assert.Equal(source.MaxAddressExclusive, roundTrip.MaxAddressExclusive);
    }

    [Fact]
    public void WithBytes_ReplacesOnlyRequestedBytes()
    {
        var source = IntelHexFile.FromBytes(0x10, [1, 2, 3, 4, 5]);

        var patched = source.WithBytes(0x12, [0xAA, 0xBB]);

        Assert.Equal(new byte[] { 1, 2, 0xAA, 0xBB, 5 }, patched.GetBytes(0x10, 5));
        Assert.Equal(3, source.Data[0x12]);
        Assert.Equal(0xBB, IntelHexFile.Parse(patched.ToText()).Data[0x13]);
    }

    [Fact]
    public void WithBytes_CanExtendOutsideExistingData()
    {
        var source = IntelHexFile.FromBytes(0, [1, 2, 3]);

        var patched = source.WithBytes(0x10, [9]);

        Assert.Equal(9, patched.Data[0x10]);
        Assert.Equal(0x11u, patched.MaxAddressExclusive);
    }

    [Fact]
    public void GetBytes_FillsMissingBytesAndChecksRange()
    {
        var source = IntelHexFile.FromBytes(1, [0xAA]);

        var bytes = source.GetBytes(0, 3, 0xEE);

        Assert.Equal(new byte[] { 0xEE, 0xAA, 0xEE }, bytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.GetBytes(uint.MaxValue, 2));
    }

    [Fact]
    public void FromBytes_RejectsEmptyData()
    {
        Assert.Throws<ArgumentException>(() => IntelHexFile.FromBytes(0, []));
    }

    [Fact]
    public void ToText_UsesUppercaseHexAndLf()
    {
        var text = IntelHexFile.FromBytes(0, [0xAB]).ToText();

        Assert.Equal(":01000000AB54\n:00000001FF\n", text);
    }
}
