namespace CodexUsageCenter.Domain;

public sealed record UsageEvent(
    string EventKey,
    string SessionId,
    string? ParentSessionId,
    long EventIndex,
    DateTimeOffset OccurredAt,
    string Model,
    string RawModel,
    TokenUsage Tokens,
    string SourceFileIdentity);

public sealed record UsageRollup(
    DateTimeOffset BucketStartUtc,
    string Model,
    ulong CallCount,
    TokenUsage Tokens)
{
    public UsageRollup Add(UsageRollup other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (BucketStartUtc != other.BucketStartUtc ||
            !string.Equals(Model, other.Model, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Only rollups for the same bucket and model can be combined.",
                nameof(other));
        }

        return this with
        {
            CallCount = checked(CallCount + other.CallCount),
            Tokens = Tokens.Add(other.Tokens)
        };
    }
}

public sealed record UsageEventQuery(
    DateRange Range,
    string? Model = null,
    string? SessionId = null,
    int Offset = 0,
    int Limit = 100,
    bool Descending = true)
{
    public int SafeOffset => Math.Max(0, Offset);

    public int SafeLimit => Math.Clamp(Limit, 1, 500);
}

public sealed record UsageEventPage(
    IReadOnlyList<UsageEvent> Items,
    long TotalCount,
    int Offset,
    int Limit);
