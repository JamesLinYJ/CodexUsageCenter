using System.Buffers;
using System.Text.Json;
using CodexUsageCenter.Infrastructure.Persistence;

namespace CodexUsageCenter.Infrastructure.Importing;

internal sealed class ReplayResolutionContext(
    SQLiteUsageRepository repository,
    IReadOnlyDictionary<string, IReadOnlyList<string>> rolloutIndex,
    IReadOnlyDictionary<string, DateTimeOffset> maximumCutoffs)
{
    private const int ReadBufferSize = 128 * 1024;
    private const int MaxRelevantLineBytes = 2 * 1024 * 1024;

    private readonly Dictionary<string, IReadOnlyList<TimedSignature>> _signatureCache =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<string>> GetCandidatesAsync(
        string parentSessionId,
        CancellationToken cancellationToken)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rolloutIndex.TryGetValue(parentSessionId, out var indexed))
        {
            foreach (var path in indexed)
            {
                if (File.Exists(path))
                {
                    result.Add(path);
                }
            }
        }

        foreach (var path in await repository.GetStoredPathsByRolloutAsync(
                     parentSessionId,
                     cancellationToken).ConfigureAwait(false))
        {
            result.Add(path);
        }

        return result.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<IReadOnlyList<TokenUsageSignature>> GetSignaturesBeforeAsync(
        string parentSessionId,
        string path,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        if (!_signatureCache.TryGetValue(path, out var signatures))
        {
            var scanUntil = maximumCutoffs.TryGetValue(
                parentSessionId,
                out var maximum)
                ? maximum
                : cutoff;
            if (scanUntil < cutoff)
            {
                scanUntil = cutoff;
            }

            signatures = await ReadSignaturesUntilAsync(
                path,
                scanUntil,
                cancellationToken).ConfigureAwait(false);
            _signatureCache.Add(path, signatures);
        }

        return signatures
            .Where(item => item.OccurredAt <= cutoff)
            .Select(item => item.Signature)
            .ToArray();
    }

    private static async Task<IReadOnlyList<TimedSignature>> ReadSignaturesUntilAsync(
        string path,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            ReadBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var result = new List<TimedSignature>();
        var line = new ArrayBufferWriter<byte>(1024);
        var discardingOversizedLine = false;
        var buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
        DateTimeOffset? maximumTimestamp = null;

        try
        {
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(
                        buffer.AsMemory(0, ReadBufferSize),
                        cancellationToken).ConfigureAwait(false)) > 0)
            {
                var span = buffer.AsSpan(0, bytesRead);
                var consumed = 0;
                while (consumed < span.Length)
                {
                    var newline = span[consumed..].IndexOf((byte)'\n');
                    var segmentLength = newline < 0
                        ? span.Length - consumed
                        : newline;
                    var segment = span.Slice(consumed, segmentLength);

                    if (!discardingOversizedLine)
                    {
                        if (line.WrittenCount + segmentLength > MaxRelevantLineBytes)
                        {
                            discardingOversizedLine = true;
                            line.Clear();
                        }
                        else
                        {
                            line.Write(segment);
                        }
                    }

                    consumed += segmentLength;
                    if (newline < 0)
                    {
                        break;
                    }

                    consumed++;
                    if (!discardingOversizedLine && line.WrittenCount > 0)
                    {
                        var record = line.WrittenSpan;
                        if (record[^1] == (byte)'\r')
                        {
                            record = record[..^1];
                        }

                        if (TryReadRecord(
                                record,
                                out var occurredAt,
                                out var signature))
                        {
                            if (occurredAt is { } timestamp)
                            {
                                maximumTimestamp = maximumTimestamp is { } current
                                    ? current > timestamp ? current : timestamp
                                    : timestamp;

                                if (signature is not null &&
                                    timestamp <= cutoff)
                                {
                                    result.Add(new TimedSignature(
                                        timestamp,
                                        signature));
                                }
                            }
                            else if (signature is not null)
                            {
                                throw new InvalidDataException(
                                    $"Parent rollout token_count has no valid timestamp: {path}");
                            }
                        }
                    }

                    line.Clear();
                    discardingOversizedLine = false;
                }
            }

            if (!discardingOversizedLine && line.WrittenCount > 0)
            {
                var record = line.WrittenSpan;
                if (record[^1] == (byte)'\r')
                {
                    record = record[..^1];
                }

                AddRecordIfRelevant(
                    record,
                    path,
                    cutoff,
                    result,
                    ref maximumTimestamp);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (maximumTimestamp is null || maximumTimestamp < cutoff)
        {
            throw new InvalidDataException(
                $"Parent rollout has not reached the child fork timestamp: {path}");
        }

        return result;
    }

    private static bool TryReadRecord(
        ReadOnlySpan<byte> utf8,
        out DateTimeOffset? occurredAt,
        out TokenUsageSignature? signature)
    {
        occurredAt = null;
        signature = null;
        try
        {
            var reader = new Utf8JsonReader(utf8, isFinalBlock: true, state: default);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (TryGetString(root, "timestamp", out var rawTimestamp) &&
                DateTimeOffset.TryParse(
                    rawTimestamp,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal |
                    System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out var parsedTimestamp))
            {
                occurredAt = parsedTimestamp.ToUniversalTime();
            }

            if (!TryGetString(root, "type", out var rootType) ||
                rootType != "event_msg" ||
                !root.TryGetProperty("payload", out var payload) ||
                payload.ValueKind != JsonValueKind.Object ||
                !TryGetString(payload, "type", out var payloadType) ||
                payloadType != "token_count" ||
                !payload.TryGetProperty("info", out var info) ||
                info.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            var total = info.TryGetProperty("total_token_usage", out var totalElement)
                ? ParseSignature(totalElement)
                : null;
            var last = info.TryGetProperty("last_token_usage", out var lastElement)
                ? ParseSignature(lastElement)
                : null;
            if (total is null && last is null)
            {
                return false;
            }

            signature = new TokenUsageSignature(total, last);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void AddRecordIfRelevant(
        ReadOnlySpan<byte> record,
        string path,
        DateTimeOffset cutoff,
        ICollection<TimedSignature> result,
        ref DateTimeOffset? maximumTimestamp)
    {
        if (!TryReadRecord(record, out var occurredAt, out var signature))
        {
            return;
        }

        if (occurredAt is { } timestamp)
        {
            maximumTimestamp = maximumTimestamp is { } current
                ? current > timestamp ? current : timestamp
                : timestamp;

            if (signature is not null && timestamp <= cutoff)
            {
                result.Add(new TimedSignature(timestamp, signature));
            }
        }
        else if (signature is not null)
        {
            throw new InvalidDataException(
                $"Parent rollout token_count has no valid timestamp: {path}");
        }
    }

    private static TokenCountersSignature? ParseSignature(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new TokenCountersSignature(
            GetUInt64(value, "input_tokens"),
            GetUInt64(value, "cached_input_tokens") ??
            GetUInt64(value, "cache_read_input_tokens"),
            GetUInt64(value, "cache_write_input_tokens") ??
            GetUInt64(value, "cache_creation_input_tokens") ??
            GetUInt64(value, "cache_creation_tokens"),
            GetUInt64(value, "output_tokens"),
            GetUInt64(value, "reasoning_output_tokens"),
            GetUInt64(value, "total_tokens"));
    }

    private static ulong? GetUInt64(JsonElement value, string property) =>
        value.TryGetProperty(property, out var element) &&
        element.ValueKind == JsonValueKind.Number &&
        element.TryGetUInt64(out var result)
            ? result
            : null;

    private static bool TryGetString(
        JsonElement value,
        string property,
        out string result)
    {
        result = string.Empty;
        if (!value.TryGetProperty(property, out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        result = element.GetString() ?? string.Empty;
        return result.Length > 0;
    }

    private readonly record struct TimedSignature(
        DateTimeOffset OccurredAt,
        TokenUsageSignature Signature);
}
