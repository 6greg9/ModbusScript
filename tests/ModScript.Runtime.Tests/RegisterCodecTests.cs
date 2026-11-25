using ModScript.Language.Ast;
using ModScript.Runtime;

namespace ModScript.Runtime.Tests;

public class RegisterCodecTests
{
    [Theory]
    [InlineData(ByteOrder.ABCD, 0x1122, 0x3344)]
    [InlineData(ByteOrder.CDAB, 0x3344, 0x1122)]
    [InlineData(ByteOrder.BADC, 0x2211, 0x4433)]
    [InlineData(ByteOrder.DCBA, 0x4433, 0x2211)]
    public void U32_ByteOrders(ByteOrder order, int w0, int w1)
    {
        Assert.Equal(new[] { (ushort)w0, (ushort)w1 }, RegisterCodec.EncodeInt(0x11223344, DataType.U32, order));
        Assert.Equal(0x11223344, RegisterCodec.DecodeInt([(ushort)w0, (ushort)w1], DataType.U32, order));
    }

    [Theory]
    [InlineData(ByteOrder.ABCD, 0xFFFF, 0xFFFE)]
    [InlineData(ByteOrder.CDAB, 0xFFFE, 0xFFFF)]
    [InlineData(ByteOrder.BADC, 0xFFFF, 0xFEFF)]
    [InlineData(ByteOrder.DCBA, 0xFEFF, 0xFFFF)]
    public void I32_Negative_ByteOrders(ByteOrder order, int w0, int w1)
    {
        Assert.Equal(new[] { (ushort)w0, (ushort)w1 }, RegisterCodec.EncodeInt(-2, DataType.I32, order));
        Assert.Equal(-2, RegisterCodec.DecodeInt([(ushort)w0, (ushort)w1], DataType.I32, order));
    }

    [Theory]
    [InlineData(ByteOrder.ABCD, 0x4048, 0xF5C3)]
    [InlineData(ByteOrder.CDAB, 0xF5C3, 0x4048)]
    [InlineData(ByteOrder.BADC, 0x4840, 0xC3F5)]
    [InlineData(ByteOrder.DCBA, 0xC3F5, 0x4840)]
    public void F32_ByteOrders(ByteOrder order, int w0, int w1)
    {
        Assert.Equal(new[] { (ushort)w0, (ushort)w1 }, RegisterCodec.EncodeFloat(3.14, DataType.F32, order));
        Assert.Equal(3.14, RegisterCodec.DecodeFloat([(ushort)w0, (ushort)w1], DataType.F32, order));
    }

    [Theory]
    [InlineData(ByteOrder.ABCD, 0xC000, 0x0000)]
    [InlineData(ByteOrder.CDAB, 0x0000, 0xC000)]
    [InlineData(ByteOrder.BADC, 0x00C0, 0x0000)]
    [InlineData(ByteOrder.DCBA, 0x0000, 0x00C0)]
    public void F32_Negative(ByteOrder order, int w0, int w1)
    {
        Assert.Equal(new[] { (ushort)w0, (ushort)w1 }, RegisterCodec.EncodeFloat(-2.0, DataType.F32, order));
        Assert.Equal(-2.0, RegisterCodec.DecodeFloat([(ushort)w0, (ushort)w1], DataType.F32, order));
    }

    [Theory]
    [InlineData(ByteOrder.ABCD, new[] { 0x3FF0, 0x0000, 0x0000, 0x0001 })]
    [InlineData(ByteOrder.CDAB, new[] { 0x0001, 0x0000, 0x0000, 0x3FF0 })]
    [InlineData(ByteOrder.BADC, new[] { 0xF03F, 0x0000, 0x0000, 0x0100 })]
    [InlineData(ByteOrder.DCBA, new[] { 0x0100, 0x0000, 0x0000, 0xF03F })]
    public void F64_ByteOrders(ByteOrder order, int[] words)
    {
        var value = BitConverter.Int64BitsToDouble(0x3FF0000000000001);
        var expected = words.Select(w => (ushort)w).ToArray();
        Assert.Equal(expected, RegisterCodec.EncodeFloat(value, DataType.F64, order));
        Assert.Equal(value, RegisterCodec.DecodeFloat(expected, DataType.F64, order));
    }

    public static IEnumerable<object[]> AllOrders() => Enum.GetValues<ByteOrder>().Select(o => new object[] { o });

    [Theory]
    [MemberData(nameof(AllOrders))]
    public void Int_RoundTrip_AllTypes(ByteOrder order)
    {
        var cases = new (DataType type, long[] values)[]
        {
            (DataType.U16, [0, 1, 1234, 65535]),
            (DataType.I16, [-32768, -1, 0, 32767]),
            (DataType.U32, [0, 65536, 4294967295]),
            (DataType.I32, [int.MinValue, -123456, -1, 0, int.MaxValue]),
        };
        foreach (var (type, values) in cases)
            foreach (var v in values)
                Assert.Equal(v, RegisterCodec.DecodeInt(RegisterCodec.EncodeInt(v, type, order), type, order));
    }

    [Theory]
    [MemberData(nameof(AllOrders))]
    public void Float_RoundTrip(ByteOrder order)
    {
        foreach (var v in new[] { 0.0, -0.5, 1e-10, 123.456, -98765.4321, double.MaxValue })
            Assert.Equal(v, RegisterCodec.DecodeFloat(RegisterCodec.EncodeFloat(v, DataType.F64, order), DataType.F64, order));
        foreach (var v in new[] { 0.0, -0.5, 3.14, -273.15, 1e20 })
            Assert.Equal(v, RegisterCodec.DecodeFloat(RegisterCodec.EncodeFloat(v, DataType.F32, order), DataType.F32, order));
    }

    [Theory]
    [MemberData(nameof(AllOrders))]
    public void NaN_And_Infinity(ByteOrder order)
    {
        Assert.True(double.IsNaN(RegisterCodec.DecodeFloat(RegisterCodec.EncodeFloat(double.NaN, DataType.F32, order), DataType.F32, order)));
        Assert.True(double.IsNaN(RegisterCodec.DecodeFloat(RegisterCodec.EncodeFloat(double.NaN, DataType.F64, order), DataType.F64, order)));
        Assert.Equal(double.NegativeInfinity, RegisterCodec.DecodeFloat(RegisterCodec.EncodeFloat(double.NegativeInfinity, DataType.F32, order), DataType.F32, order));
    }

    [Fact]
    public void U16_I16_IgnoreByteOrder()
    {
        Assert.Equal(new ushort[] { 0x1234 }, RegisterCodec.EncodeInt(0x1234, DataType.U16, ByteOrder.DCBA));
        Assert.Equal(new ushort[] { 0xFFFF }, RegisterCodec.EncodeInt(-1, DataType.I16, ByteOrder.BADC));
        Assert.Equal(-1, RegisterCodec.DecodeInt([0xFFFF], DataType.I16, ByteOrder.CDAB));
    }

    [Theory]
    [InlineData(DataType.U16, 65536)]
    [InlineData(DataType.U16, -1)]
    [InlineData(DataType.I16, 32768)]
    [InlineData(DataType.I16, -32769)]
    [InlineData(DataType.U32, -1)]
    [InlineData(DataType.U32, 4294967296)]
    [InlineData(DataType.I32, 2147483648)]
    public void OutOfRange_Throws_NoTruncation(DataType type, long value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RegisterCodec.EncodeInt(value, type, ByteOrder.ABCD));

    [Fact]
    public void F32_Overflow_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RegisterCodec.EncodeFloat(1e300, DataType.F32, ByteOrder.ABCD));

    [Fact]
    public void FloatIntoIntegerType_Throws() =>
        Assert.Throws<ArgumentException>(() => RegisterCodec.Encode(new FloatValue(1.5), DataType.U16, ByteOrder.ABCD));
}
