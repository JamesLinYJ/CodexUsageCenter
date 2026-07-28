namespace CodexUsageCenter.Infrastructure.Importing;

internal readonly record struct ParsedTokenUsage(
    ulong InputTokens,
    ulong CachedInputTokens,
    ulong CacheWriteInputTokens,
    ulong OutputTokens,
    ulong ReasoningOutputTokens)
{
    public static ParsedTokenUsage Zero => default;

    public bool IsZero =>
        InputTokens == 0 &&
        CachedInputTokens == 0 &&
        CacheWriteInputTokens == 0 &&
        OutputTokens == 0 &&
        ReasoningOutputTokens == 0;

    public ParsedTokenUsage CheckedAdd(ParsedTokenUsage other) =>
        checked(new(
            InputTokens + other.InputTokens,
            CachedInputTokens + other.CachedInputTokens,
            CacheWriteInputTokens + other.CacheWriteInputTokens,
            OutputTokens + other.OutputTokens,
            ReasoningOutputTokens + other.ReasoningOutputTokens));

    public ParsedTokenUsage DeltaFrom(ParsedTokenUsage? previous, out bool reset)
    {
        reset = previous is { } prior &&
            (InputTokens < prior.InputTokens ||
             CachedInputTokens < prior.CachedInputTokens ||
             CacheWriteInputTokens < prior.CacheWriteInputTokens ||
             OutputTokens < prior.OutputTokens ||
             ReasoningOutputTokens < prior.ReasoningOutputTokens);

        if (previous is null || reset)
        {
            return this;
        }

        var value = previous.Value;
        return checked(new(
            InputTokens - value.InputTokens,
            CachedInputTokens - value.CachedInputTokens,
            CacheWriteInputTokens - value.CacheWriteInputTokens,
            OutputTokens - value.OutputTokens,
            ReasoningOutputTokens - value.ReasoningOutputTokens));
    }
}

internal sealed record TokenCountersSignature(
    ulong? InputTokens,
    ulong? CachedInputTokens,
    ulong? CacheWriteInputTokens,
    ulong? OutputTokens,
    ulong? ReasoningOutputTokens,
    ulong? TotalTokens);

internal sealed record TokenUsageSignature(
    TokenCountersSignature? Total,
    TokenCountersSignature? Last);

internal sealed record ParsedUsageEvent(
    long LineEndByteOffset,
    long EventIndex,
    DateTimeOffset OccurredAt,
    string Model,
    string RawModel,
    ParsedTokenUsage Tokens,
    bool ReasoningAvailable,
    TokenUsageSignature Signature,
    bool CounterReset);

internal sealed record ParserState(
    long ByteOffset,
    long LastEventIndex,
    string? SessionId,
    string? ParentSessionId,
    DateTimeOffset? SessionStartedAt,
    string CurrentModel,
    string RawModel,
    ParsedTokenUsage? CumulativeTokens,
    bool ReplayResolved)
{
    public static ParserState Empty { get; } =
        new(0, 0, null, null, null, "unknown", "unknown", null, false);
}

internal sealed record ParsedCodexChunk(
    ParserState State,
    IReadOnlyList<ParsedUsageEvent> TokenEvents,
    long FileLength,
    bool HasPartialTail,
    int MalformedRelevantLines,
    IReadOnlyList<string> Diagnostics);
