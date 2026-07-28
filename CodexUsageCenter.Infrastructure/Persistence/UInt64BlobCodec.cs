using System.Buffers.Binary;

namespace CodexUsageCenter.Infrastructure.Persistence;

/// <summary>
/// Encodes UInt64 values as an eight-byte big-endian SQLite BLOB.
/// SQLite INTEGER is signed, so a BLOB is required to preserve the complete
/// UInt64 range without silently converting large values to REAL.
/// </summary>
public static class UInt64BlobCodec
{
    public const int EncodedLength = sizeof(ulong);

    public static byte[] Encode(ulong value)
    {
        var bytes = new byte[EncodedLength];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    public static void Encode(ulong value, Span<byte> destination)
    {
        if (destination.Length < EncodedLength)
        {
            throw new ArgumentException(
                $"The destination must contain at least {EncodedLength} bytes.",
                nameof(destination));
        }

        BinaryPrimitives.WriteUInt64BigEndian(destination, value);
    }

    public static ulong Decode(ReadOnlySpan<byte> value)
    {
        if (value.Length != EncodedLength)
        {
            throw new FormatException(
                $"A stored UInt64 must contain exactly {EncodedLength} bytes; found {value.Length}.");
        }

        return BinaryPrimitives.ReadUInt64BigEndian(value);
    }

    public static ulong Decode(byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Decode(value.AsSpan());
    }

    public static ulong CheckedAdd(ulong left, ulong right) => checked(left + right);

    public static ulong CheckedSubtract(ulong left, ulong right)
    {
        if (right > left)
        {
            throw new OverflowException("A token rollup cannot become negative.");
        }

        return left - right;
    }
}
