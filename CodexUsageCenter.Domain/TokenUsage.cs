namespace CodexUsageCenter.Domain;

/// <summary>
/// Exact unsigned token counters reported by Codex.
/// </summary>
public sealed record TokenUsage(
    ulong InputTokens,
    ulong CachedInputTokens,
    ulong CacheWriteInputTokens,
    ulong OutputTokens,
    ulong ReasoningOutputTokens)
{
    public static TokenUsage Empty { get; } = new(0, 0, 0, 0, 0);

    public ulong FreshInputTokens
    {
        get
        {
            var cachedTokens = checked(CachedInputTokens + CacheWriteInputTokens);
            return InputTokens > cachedTokens ? InputTokens - cachedTokens : 0;
        }
    }

    public ulong TotalTokens => checked(InputTokens + OutputTokens);

    public double? CacheHitRate =>
        InputTokens == 0 ? null : (double)CachedInputTokens / InputTokens;

    public TokenUsage Add(TokenUsage other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return new TokenUsage(
            checked(InputTokens + other.InputTokens),
            checked(CachedInputTokens + other.CachedInputTokens),
            checked(CacheWriteInputTokens + other.CacheWriteInputTokens),
            checked(OutputTokens + other.OutputTokens),
            checked(ReasoningOutputTokens + other.ReasoningOutputTokens));
    }

    /// <summary>
    /// Computes a delta between cumulative counters. If any counter moved
    /// backwards, Codex is assumed to have reset its cumulative counters and
    /// the current value becomes the complete delta.
    /// </summary>
    public TokenDeltaResult DeltaFrom(TokenUsage previous)
    {
        ArgumentNullException.ThrowIfNull(previous);

        var wasReset =
            InputTokens < previous.InputTokens ||
            CachedInputTokens < previous.CachedInputTokens ||
            CacheWriteInputTokens < previous.CacheWriteInputTokens ||
            OutputTokens < previous.OutputTokens ||
            ReasoningOutputTokens < previous.ReasoningOutputTokens;

        if (wasReset)
        {
            return new TokenDeltaResult(this, true);
        }

        return new TokenDeltaResult(
            new TokenUsage(
                checked(InputTokens - previous.InputTokens),
                checked(CachedInputTokens - previous.CachedInputTokens),
                checked(CacheWriteInputTokens - previous.CacheWriteInputTokens),
                checked(OutputTokens - previous.OutputTokens),
                checked(ReasoningOutputTokens - previous.ReasoningOutputTokens)),
            false);
    }

    public static TokenUsage operator +(TokenUsage left, TokenUsage right) =>
        left.Add(right);
}

public readonly record struct TokenDeltaResult(TokenUsage Delta, bool WasReset);
