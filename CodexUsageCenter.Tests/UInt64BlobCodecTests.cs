using CodexUsageCenter.Infrastructure.Persistence;

namespace CodexUsageCenter.Tests;

public sealed class UInt64BlobCodecTests
{
    public static TheoryData<ulong> BoundaryValues =>
        new()
        {
            0,
            uint.MaxValue,
            (ulong)long.MaxValue,
            (ulong)long.MaxValue + 1,
            ulong.MaxValue,
        };

    [Theory]
    [MemberData(nameof(BoundaryValues))]
    public void EncodeDecode_RoundTripsCompleteUInt64Range(ulong value)
    {
        byte[] encoded = UInt64BlobCodec.Encode(value);

        Assert.Equal(UInt64BlobCodec.EncodedLength, encoded.Length);
        Assert.Equal(value, UInt64BlobCodec.Decode(encoded));
    }

    [Fact]
    public void Encode_UsesBigEndianByteOrder()
    {
        byte[] encoded = UInt64BlobCodec.Encode(0x0102030405060708UL);

        Assert.Equal(
            new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 },
            encoded);
    }

    [Fact]
    public void SpanEncode_RejectsShortDestination()
    {
        Assert.Throws<ArgumentException>(
            () => UInt64BlobCodec.Encode(1, new byte[7]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(9)]
    public void Decode_RejectsInvalidBlobLength(int length)
    {
        Assert.Throws<FormatException>(
            () => UInt64BlobCodec.Decode(new byte[length]));
    }

    [Fact]
    public void CheckedArithmetic_NeverWraps()
    {
        Assert.Equal(ulong.MaxValue, UInt64BlobCodec.CheckedAdd(ulong.MaxValue, 0));
        Assert.Throws<OverflowException>(
            () => UInt64BlobCodec.CheckedAdd(ulong.MaxValue, 1));
        Assert.Throws<OverflowException>(
            () => UInt64BlobCodec.CheckedSubtract(0, 1));
    }
}
