using CodexUsageCenter.Infrastructure.Importing;

namespace CodexUsageCenter.Infrastructure.Persistence;

internal sealed record StoredUsageEvent(
    string EventKey,
    string SessionId,
    string? ParentSessionId,
    long EventIndex,
    DateTimeOffset OccurredAt,
    string Model,
    string RawModel,
    ParsedTokenUsage Tokens,
    bool ReasoningAvailable,
    string SourceFileIdentity);

internal sealed record StoredSyncCursor(
    string FileIdentity,
    string FilePath,
    string? RolloutId,
    long ByteOffset,
    long LastEventIndex,
    ParsedTokenUsage LastCumulativeUsage,
    DateTimeOffset LastWriteTimeUtc,
    long FileLength,
    string? SessionId,
    string? ParentSessionId,
    DateTimeOffset? SessionStartedAt,
    string Model,
    string RawModel,
    bool ReplayResolved,
    bool IsArchived,
    string Status,
    string? Error,
    int PrefixLength,
    byte[]? PrefixFingerprint)
{
    public ParserState ToParserState() =>
        new(
            ByteOffset,
            LastEventIndex,
            SessionId,
            ParentSessionId,
            SessionStartedAt,
            Model,
            RawModel,
            LastCumulativeUsage,
            ReplayResolved);
}

internal readonly record struct StoredCommitResult(int InsertedEvents, int DuplicateEvents);

internal sealed record StoredRollup(
    DateTimeOffset BucketStartUtc,
    string Model,
    ulong CallCount,
    ParsedTokenUsage Tokens);
