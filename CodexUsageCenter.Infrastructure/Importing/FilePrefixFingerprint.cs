using System.Security.Cryptography;

namespace CodexUsageCenter.Infrastructure.Importing;

internal readonly record struct FilePrefixMarker(
    int Length,
    byte[] Fingerprint);

internal static class FilePrefixFingerprint
{
    public const int MaximumPrefixLength = 64 * 1024;

    public static async Task<FilePrefixMarker> CaptureAsync(
        string path,
        int? prefixLength,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var length = prefixLength ??
            checked((int)Math.Min(stream.Length, MaximumPrefixLength));
        if (length < 0 || length > MaximumPrefixLength)
        {
            throw new InvalidDataException(
                $"Invalid persisted prefix length {length} for {path}.");
        }

        if (stream.Length < length)
        {
            throw new EndOfStreamException(
                $"File {path} is shorter than its persisted {length}-byte marker.");
        }

        var bytes = new byte[length];
        var read = 0;
        while (read < bytes.Length)
        {
            var count = await stream.ReadAsync(
                bytes.AsMemory(read),
                cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                throw new EndOfStreamException(
                    $"File {path} changed while its prefix marker was being read.");
            }

            read = checked(read + count);
        }

        return new FilePrefixMarker(length, SHA256.HashData(bytes));
    }

    public static bool Matches(
        FilePrefixMarker current,
        int persistedLength,
        byte[]? persistedFingerprint) =>
        current.Length == persistedLength &&
        persistedFingerprint is { Length: 32 } &&
        CryptographicOperations.FixedTimeEquals(
            current.Fingerprint,
            persistedFingerprint);
}
