using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Application;

public sealed record ImportBatch(
    SyncFileState File,
    IReadOnlyList<UsageEvent> Events);

public readonly record struct ImportCommitResult(
    int InsertedEvents,
    int DuplicateEvents);

public interface IUsageRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<SyncFileState?> GetSyncFileStateAsync(
        string fileIdentity,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically persists the file cursor, inserts new events with stable-key
    /// deduplication, and updates hourly/model rollups.
    /// </summary>
    Task<ImportCommitResult> CommitImportBatchAsync(
        ImportBatch batch,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UsageRollup>> GetRollupsAsync(
        DateRange range,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetDetectedModelsAsync(
        CancellationToken cancellationToken = default);

    Task<UsageEventPage> GetUsageEventsAsync(
        UsageEventQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UsageEvent>> GetRecentUsageEventsAsync(
        DateRange range,
        int limit,
        CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}
