namespace CodexUsageCenter.Domain;

public enum SyncState
{
    Idle,
    Scanning,
    Watching,
    Degraded,
    Failed
}

public sealed record SyncHealth(
    SyncState State,
    DateTimeOffset? LastSuccessfulSyncAt,
    int PendingFiles,
    int SkippedFiles,
    string? Message);

public sealed record ImportProgress(
    int FilesProcessed,
    int TotalFiles,
    long BytesProcessed,
    long TotalBytes,
    string? CurrentFile);

public sealed record ImportResult(
    int FilesScanned,
    int InsertedEvents,
    int DuplicateEvents,
    int SkippedFiles,
    IReadOnlyList<string> Warnings,
    DateTimeOffset CompletedAt);

public sealed record SyncFileState(
    string FileIdentity,
    string FilePath,
    long ByteOffset,
    long LastEventIndex,
    TokenUsage LastCumulativeUsage,
    DateTimeOffset LastWriteTimeUtc,
    string? SessionId,
    string? Model,
    bool IsArchived);
