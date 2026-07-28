using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexUsageCenter.Infrastructure.Importing;

/// <summary>
/// Streams Codex JSONL files from a persisted byte offset. Complete records
/// advance the cursor even when the final record has no newline; an
/// actively-written, syntactically incomplete tail is retried without loss.
/// </summary>
internal sealed partial class CodexJsonlParser
{
    private const int ReadBufferSize = 128 * 1024;
    private const int MaxRelevantLineBytes = 2 * 1024 * 1024;

    [GeneratedRegex(
        @"(?i)(?:^|[/\\])rollout-[^/\\]*-([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\.jsonl$",
        RegexOptions.CultureInvariant)]
    private static partial Regex RolloutIdRegex();

    [GeneratedRegex(@"-\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDateSuffixRegex();

    [GeneratedRegex(@"-\d{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex CompactDateSuffixRegex();

    public static string? GetRolloutId(string path)
    {
        var match = RolloutIdRegex().Match(path.Replace('/', Path.DirectorySeparatorChar));
        return match.Success && Guid.TryParse(match.Groups[1].Value, out var id)
            ? id.ToString("D")
            : null;
    }

    public async Task<ParsedCodexChunk> ParseIncrementalAsync(
        string path,
        ParserState seed,
        DateTimeOffset fallbackTimestamp,
        CancellationToken cancellationToken) =>
        await ParseIncrementalCoreAsync(
            path,
            seed,
            fallbackTimestamp,
            stopAtTimestamp: null,
            cancellationToken).ConfigureAwait(false);

    private async Task<ParsedCodexChunk> ParseIncrementalCoreAsync(
        string path,
        ParserState seed,
        DateTimeOffset fallbackTimestamp,
        DateTimeOffset? stopAtTimestamp,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(seed);

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            ReadBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (seed.ByteOffset < 0 || seed.ByteOffset > stream.Length)
        {
            throw new InvalidDataException(
                $"Persisted offset {seed.ByteOffset} is outside file length {stream.Length}.");
        }

        stream.Seek(seed.ByteOffset, SeekOrigin.Begin);
        var state = new MutableParserState(seed);
        var events = new List<ParsedUsageEvent>();
        var diagnostics = new List<string>();
        var malformed = 0;
        var lastCompleteOffset = seed.ByteOffset;
        var absoluteOffset = seed.ByteOffset;
        var line = new ArrayBufferWriter<byte>(1024);
        var discardingOversizedLine = false;
        var stoppedAtCutoff = false;
        var buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);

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
                    absoluteOffset += segmentLength;

                    if (newline < 0)
                    {
                        break;
                    }

                    consumed++;
                    absoluteOffset++;
                    lastCompleteOffset = absoluteOffset;

                    if (discardingOversizedLine)
                    {
                        diagnostics.Add(
                            $"Skipped an oversized JSONL record ending at byte {absoluteOffset}.");
                    }
                    else if (line.WrittenCount > 0)
                    {
                        var record = line.WrittenSpan;
                        if (record[^1] == (byte)'\r')
                        {
                            record = record[..^1];
                        }

                        if (!record.IsEmpty &&
                            (LooksRelevant(record) || stopAtTimestamp is not null))
                        {
                            if (!TryParseRecord(
                                    record,
                                    absoluteOffset,
                                    fallbackTimestamp,
                                    state,
                                    events,
                                    diagnostics,
                                    stopAtTimestamp,
                                    out var recordTimestamp))
                            {
                                malformed++;
                            }
                            else if (stopAtTimestamp is { } cutoff &&
                                     recordTimestamp >= cutoff)
                            {
                                stoppedAtCutoff = true;
                            }
                        }
                    }

                    line.Clear();
                    discardingOversizedLine = false;
                    if (stoppedAtCutoff)
                    {
                        break;
                    }
                }

                if (stoppedAtCutoff)
                {
                    break;
                }
            }

            if (!stoppedAtCutoff && line.WrittenCount > 0)
            {
                var record = line.WrittenSpan;
                if (record[^1] == (byte)'\r')
                {
                    record = record[..^1];
                }

                var tailStatus = ClassifyTail(record);
                if (tailStatus != TailRecordStatus.Incomplete)
                {
                    lastCompleteOffset = absoluteOffset;
                    if (tailStatus == TailRecordStatus.Malformed)
                    {
                        if (LooksRelevant(record))
                        {
                            malformed++;
                            diagnostics.Add(
                                $"Skipped a malformed complete JSON record ending at byte {absoluteOffset}.");
                        }
                    }
                    else if (!record.IsEmpty &&
                             (LooksRelevant(record) || stopAtTimestamp is not null) &&
                             !TryParseRecord(
                                 record,
                                 absoluteOffset,
                                 fallbackTimestamp,
                                 state,
                                 events,
                                 diagnostics,
                                 stopAtTimestamp,
                                 out _))
                    {
                        // Classification already proved this is complete JSON,
                        // but retain the guard in case parsing rules diverge.
                        malformed++;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        state.ByteOffset = lastCompleteOffset;
        return new ParsedCodexChunk(
            state.ToImmutable(),
            events,
            stream.Length,
            absoluteOffset > lastCompleteOffset,
            malformed,
            diagnostics);
    }

    public async Task<IReadOnlyList<TokenUsageSignature>> ReadSignaturesBeforeAsync(
        string path,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        var parsed = await ParseIncrementalCoreAsync(
            path,
            ParserState.Empty,
            DateTimeOffset.MinValue,
            cutoff,
            cancellationToken).ConfigureAwait(false);

        if (parsed.State.SessionStartedAt is null)
        {
            throw new InvalidDataException($"Parent rollout has no session metadata: {path}");
        }

        return parsed.TokenEvents
            .Where(item => item.OccurredAt <= cutoff)
            .Select(item => item.Signature)
            .ToArray();
    }

    public static int MatchingReplayPrefix(
        IReadOnlyList<ParsedUsageEvent> child,
        IReadOnlyList<TokenUsageSignature> parent)
    {
        var parentOffset = 0;
        var matched = 0;
        foreach (var item in child)
        {
            var foundAt = -1;
            for (var index = parentOffset; index < parent.Count; index++)
            {
                if (Equals(parent[index], item.Signature))
                {
                    foundAt = index;
                    break;
                }
            }

            if (foundAt < 0)
            {
                break;
            }

            parentOffset = foundAt + 1;
            matched++;
        }

        return matched;
    }

    public static string NormalizeModel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "unknown";
        }

        var model = raw.Trim().ToLowerInvariant();
        var slash = model.LastIndexOfAny(['/', '\\']);
        if (slash >= 0 && slash + 1 < model.Length)
        {
            model = model[(slash + 1)..];
        }

        model = IsoDateSuffixRegex().Replace(model, string.Empty);
        model = CompactDateSuffixRegex().Replace(model, string.Empty);
        return string.IsNullOrWhiteSpace(model) ? "unknown" : model;
    }

    private static bool LooksRelevant(ReadOnlySpan<byte> record) =>
        record.IndexOf("\"session_meta\""u8) >= 0 ||
        record.IndexOf("\"turn_context\""u8) >= 0 ||
        (record.IndexOf("\"event_msg\""u8) >= 0 &&
         record.IndexOf("\"token_count\""u8) >= 0);

    private static bool TryParseRecord(
        ReadOnlySpan<byte> utf8,
        long lineEndOffset,
        DateTimeOffset fallbackTimestamp,
        MutableParserState state,
        ICollection<ParsedUsageEvent> events,
        ICollection<string> diagnostics,
        DateTimeOffset? stopAtTimestamp,
        out DateTimeOffset recordTimestamp)
    {
        recordTimestamp = state.SessionStartedAt ?? fallbackTimestamp;
        try
        {
            var reader = new Utf8JsonReader(utf8, isFinalBlock: true, state: default);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (!TryGetString(root, "type", out var type))
            {
                return true;
            }

            var timestamp = TryGetString(root, "timestamp", out var rawTimestamp) &&
                            DateTimeOffset.TryParse(
                                rawTimestamp,
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AssumeUniversal |
                                System.Globalization.DateTimeStyles.AdjustToUniversal,
                                out var parsedTimestamp)
                ? parsedTimestamp
                : state.SessionStartedAt ?? fallbackTimestamp;
            recordTimestamp = timestamp;

            // Signature scans only need records strictly before the fork
            // boundary. Once the timestamp reaches that boundary, avoid
            // validating or materializing a potentially very large payload.
            // Session metadata is the sole exception because callers require
            // it to identify the parent rollout.
            if (stopAtTimestamp is { } cutoff &&
                timestamp >= cutoff &&
                !string.Equals(type, "session_meta", StringComparison.Ordinal))
            {
                return true;
            }

            if (!root.TryGetProperty("payload", out var payload) ||
                payload.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            switch (type)
            {
                case "session_meta":
                    // Only the first session_meta identifies the rollout root.
                    // Later metadata can be embedded by forked or spawned
                    // histories and must not replace the root lineage used for
                    // replay-prefix resolution.
                    if (state.SessionStartedAt is null)
                    {
                        ParseSessionMeta(payload, timestamp, state, diagnostics);
                    }
                    break;
                case "turn_context":
                    ParseTurnContext(payload, state);
                    break;
                case "event_msg":
                    ParseTokenEvent(
                        payload,
                        timestamp,
                        lineEndOffset,
                        state,
                        events,
                        diagnostics);
                    break;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (OverflowException error)
        {
            throw new OverflowException(
                $"Token value or arithmetic overflow at byte {lineEndOffset}: {error.Message}",
                error);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException(
                $"Invalid token data at byte {lineEndOffset}: {error.Message}",
                error);
        }
    }

    private static TailRecordStatus ClassifyTail(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty || IsJsonWhitespace(utf8))
        {
            return TailRecordStatus.Complete;
        }

        try
        {
            using var _ = JsonDocument.Parse(utf8.ToArray());
            return TailRecordStatus.Complete;
        }
        catch (JsonException)
        {
            try
            {
                var reader = new Utf8JsonReader(
                    utf8,
                    isFinalBlock: false,
                    state: default);
                while (reader.Read())
                {
                }

                return TailRecordStatus.Incomplete;
            }
            catch (JsonException)
            {
                return TailRecordStatus.Malformed;
            }
        }
    }

    private static bool IsJsonWhitespace(ReadOnlySpan<byte> utf8)
    {
        foreach (var value in utf8)
        {
            if (value is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }

        return true;
    }

    private static void ParseSessionMeta(
        JsonElement payload,
        DateTimeOffset timestamp,
        MutableParserState state,
        ICollection<string> diagnostics)
    {
        var id = GetFirstNonEmptyString(payload, "id", "thread_id", "threadId");
        if (id is not null && Guid.TryParse(id, out var parsed))
        {
            var normalized = parsed.ToString("D");
            if (state.SessionId is not null &&
                !string.Equals(state.SessionId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(
                    $"Session metadata changed from {state.SessionId} to {normalized}; kept the first value.");
            }
            else
            {
                state.SessionId = normalized;
            }
        }

        state.SessionStartedAt ??= timestamp;

        var forked = GetFirstNonEmptyString(payload, "forked_from_id");
        var directParent = GetFirstNonEmptyString(
            payload,
            "parent_thread_id",
            "parentThreadId");
        string? spawned = null;
        if (payload.TryGetProperty("source", out var source) &&
            source.ValueKind == JsonValueKind.Object &&
            source.TryGetProperty("subagent", out var subagent) &&
            subagent.ValueKind == JsonValueKind.Object &&
            subagent.TryGetProperty("thread_spawn", out var spawn) &&
            spawn.ValueKind == JsonValueKind.Object)
        {
            spawned = GetFirstNonEmptyString(spawn, "parent_thread_id");
        }

        var replayParent = forked ?? spawned;
        var declaredParents = new[] { forked, spawned, directParent }
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (declaredParents.Length > 1)
        {
            diagnostics.Add(
                $"Conflicting parent IDs in session metadata: {string.Join(", ", declaredParents)}.");
        }

        // A direct parent identifies ordinary subagent lineage but does not by
        // itself mean the child log replays the parent's token snapshots.
        // forked_from/thread_spawn are the two replay-capable shapes.
        var parent = replayParent ?? directParent;
        if (parent is not null && Guid.TryParse(parent, out var parentId))
        {
            var normalized = parentId.ToString("D");
            if (string.Equals(state.SessionId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add("Ignored a session that named itself as its parent.");
            }
            else
            {
                state.ParentSessionId = normalized;
                if (replayParent is null)
                {
                    state.ReplayResolved = true;
                }
            }
        }
    }

    private static void ParseTurnContext(JsonElement payload, MutableParserState state)
    {
        var model = GetFirstNonEmptyString(payload, "model");
        if (model is null &&
            payload.TryGetProperty("info", out var info) &&
            info.ValueKind == JsonValueKind.Object)
        {
            model = GetFirstNonEmptyString(info, "model");
        }

        if (model is not null)
        {
            state.RawModel = model;
            state.CurrentModel = NormalizeModel(model);
        }
    }

    private static void ParseTokenEvent(
        JsonElement payload,
        DateTimeOffset timestamp,
        long lineEndOffset,
        MutableParserState state,
        ICollection<ParsedUsageEvent> events,
        ICollection<string> diagnostics)
    {
        if (!TryGetString(payload, "type", out var payloadType) ||
            payloadType != "token_count" ||
            !payload.TryGetProperty("info", out var info) ||
            info.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var eventModel = GetFirstNonEmptyString(info, "model", "model_name") ??
                         GetFirstNonEmptyString(payload, "model");
        if (eventModel is not null)
        {
            state.RawModel = eventModel;
            state.CurrentModel = NormalizeModel(eventModel);
        }

        var totalSignature = info.TryGetProperty("total_token_usage", out var totalElement)
            ? ParseSignature(totalElement)
            : null;
        var lastSignature = info.TryGetProperty("last_token_usage", out var lastElement)
            ? ParseSignature(lastElement)
            : null;

        if (totalSignature is null && lastSignature is null)
        {
            return;
        }

        var signature = new TokenUsageSignature(totalSignature, lastSignature);
        ParsedTokenUsage delta;
        var counterReset = false;
        var reasoningAvailable =
            totalSignature?.ReasoningOutputTokens is not null ||
            lastSignature?.ReasoningOutputTokens is not null;

        if (totalSignature is not null)
        {
            var current = ToCumulativeUsage(totalSignature, state.CumulativeTokens);
            delta = current.DeltaFrom(state.CumulativeTokens, out counterReset);
            state.CumulativeTokens = current;
            if (counterReset)
            {
                diagnostics.Add(
                    $"Cumulative token counters reset at byte {lineEndOffset}; current values were used as a new baseline.");
            }
        }
        else
        {
            delta = ToUsage(lastSignature!);
        }

        var eventIndex = 0L;
        if (!delta.IsZero)
        {
            state.LastEventIndex = checked(state.LastEventIndex + 1);
            eventIndex = state.LastEventIndex;
        }

        events.Add(new ParsedUsageEvent(
            lineEndOffset,
            eventIndex,
            timestamp.ToUniversalTime(),
            state.CurrentModel,
            state.RawModel,
            delta,
            reasoningAvailable,
            signature,
            counterReset));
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

    private static ParsedTokenUsage ToUsage(TokenCountersSignature signature) =>
        new(
            signature.InputTokens ?? 0,
            signature.CachedInputTokens ?? 0,
            signature.CacheWriteInputTokens ?? 0,
            signature.OutputTokens ?? 0,
            signature.ReasoningOutputTokens ?? 0);

    private static ParsedTokenUsage ToCumulativeUsage(
        TokenCountersSignature signature,
        ParsedTokenUsage? previous)
    {
        var prior = previous ?? ParsedTokenUsage.Zero;
        return new ParsedTokenUsage(
            signature.InputTokens ?? prior.InputTokens,
            signature.CachedInputTokens ?? prior.CachedInputTokens,
            signature.CacheWriteInputTokens ?? prior.CacheWriteInputTokens,
            signature.OutputTokens ?? prior.OutputTokens,
            signature.ReasoningOutputTokens ?? prior.ReasoningOutputTokens);
    }

    private static ulong? GetUInt64(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var element))
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException(
                $"Token property '{property}' must be a JSON unsigned integer, not {element.ValueKind}.");
        }

        var raw = element.GetRawText();
        if (raw.Length == 0 || raw[0] == '-')
        {
            throw new InvalidDataException(
                $"Token property '{property}' cannot be negative.");
        }

        foreach (var character in raw)
        {
            if (character is < '0' or > '9')
            {
                throw new InvalidDataException(
                    $"Token property '{property}' must be an integer without a fraction or exponent.");
            }
        }

        if (ulong.TryParse(
                raw,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var result))
        {
            return result;
        }

        throw new OverflowException(
            $"Token property '{property}' exceeds the UInt64 range.");
    }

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

    private static string? GetFirstNonEmptyString(
        JsonElement value,
        params string[] properties)
    {
        foreach (var property in properties)
        {
            if (TryGetString(value, property, out var result))
            {
                return result;
            }
        }

        return null;
    }

    private sealed class MutableParserState
    {
        public MutableParserState(ParserState state)
        {
            ByteOffset = state.ByteOffset;
            LastEventIndex = state.LastEventIndex;
            SessionId = state.SessionId;
            ParentSessionId = state.ParentSessionId;
            SessionStartedAt = state.SessionStartedAt;
            CurrentModel = state.CurrentModel;
            RawModel = state.RawModel;
            CumulativeTokens = state.CumulativeTokens;
            ReplayResolved = state.ReplayResolved;
        }

        public long ByteOffset { get; set; }
        public long LastEventIndex { get; set; }
        public string? SessionId { get; set; }
        public string? ParentSessionId { get; set; }
        public DateTimeOffset? SessionStartedAt { get; set; }
        public string CurrentModel { get; set; }
        public string RawModel { get; set; }
        public ParsedTokenUsage? CumulativeTokens { get; set; }
        public bool ReplayResolved { get; set; }

        public ParserState ToImmutable() =>
            new(
                ByteOffset,
                LastEventIndex,
                SessionId,
                ParentSessionId,
                SessionStartedAt,
                CurrentModel,
                RawModel,
                CumulativeTokens,
                ReplayResolved);
    }

    private enum TailRecordStatus
    {
        Complete,
        Incomplete,
        Malformed,
    }
}
