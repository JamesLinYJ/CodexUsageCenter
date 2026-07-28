using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CodexUsageCenter.Infrastructure.Importing;

namespace CodexUsageCenter.Infrastructure.Persistence;

public sealed partial class SQLiteUsageRepository : IUsageRepository
{
    public async Task<SyncFileState?> GetSyncFileStateAsync(
        string fileIdentity,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileIdentity);
        var stored = await GetStoredCursorAsync(fileIdentity, cancellationToken)
            .ConfigureAwait(false);
        return stored is null ? null : ToDomain(stored);
    }

    public async Task<ImportCommitResult> CommitImportBatchAsync(
        ImportBatch batch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(batch.File);
        ArgumentNullException.ThrowIfNull(batch.Events);

        var previous = await GetStoredCursorAsync(
            batch.File.FileIdentity,
            cancellationToken).ConfigureAwait(false);
        var fileLength = TryGetFileLength(batch.File.FilePath, batch.File.ByteOffset);
        var rolloutId = CodexJsonlParser.GetRolloutId(batch.File.FilePath);
        var firstEvent = batch.Events.FirstOrDefault();

        var cursor = new StoredSyncCursor(
            batch.File.FileIdentity,
            batch.File.FilePath,
            rolloutId,
            batch.File.ByteOffset,
            batch.File.LastEventIndex,
            ToStored(batch.File.LastCumulativeUsage),
            batch.File.LastWriteTimeUtc,
            fileLength,
            batch.File.SessionId,
            firstEvent?.ParentSessionId ?? previous?.ParentSessionId,
            previous?.SessionStartedAt ?? firstEvent?.OccurredAt,
            batch.File.Model ?? previous?.Model ?? "unknown",
            previous?.RawModel ?? firstEvent?.RawModel ?? batch.File.Model ?? "unknown",
            previous?.ReplayResolved ?? true,
            batch.File.IsArchived,
            "ready",
            null,
            0,
            null);
        var events = batch.Events.Select(ToStored).ToArray();
        var result = await CommitParsedChunkAsync(cursor, events, cancellationToken)
            .ConfigureAwait(false);
        return new ImportCommitResult(result.InsertedEvents, result.DuplicateEvents);
    }

    public async Task<IReadOnlyList<UsageRollup>> GetRollupsAsync(
        DateRange range,
        CancellationToken cancellationToken = default)
    {
        var result = await GetStoredRollupsAsync(
            range.Start,
            range.EndExclusive,
            cancellationToken).ConfigureAwait(false);
        return result.Select(ToDomain).ToArray();
    }

    public async Task<IReadOnlyList<string>> GetDetectedModelsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT model
            FROM hourly_model_rollups
            WHERE model <> 'unknown'
            ORDER BY model COLLATE NOCASE;
            """;

        var models = new List<string>();
        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            models.Add(reader.GetString(0));
        }

        return models;
    }

    public async Task<UsageEventPage> GetUsageEventsAsync(
        UsageEventQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var model = string.IsNullOrWhiteSpace(query.Model)
            ? null
            : ModelNameNormalizer.Normalize(query.Model);
        var result = await QueryStoredEventsAsync(
            query.Range.Start,
            query.Range.EndExclusive,
            model,
            string.IsNullOrWhiteSpace(query.SessionId) ? null : query.SessionId,
            query.SafeOffset,
            query.SafeLimit,
            query.Descending,
            cancellationToken).ConfigureAwait(false);
        return new UsageEventPage(
            result.Items.Select(ToDomain).ToArray(),
            result.Total,
            query.SafeOffset,
            query.SafeLimit);
    }

    public async Task<IReadOnlyList<UsageEvent>> GetRecentUsageEventsAsync(
        DateRange range,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var safeLimit = Math.Clamp(limit, 1, 500);
        var result = await QueryStoredEventsAsync(
            range.Start,
            range.EndExclusive,
            model: null,
            sessionId: null,
            offset: 0,
            safeLimit,
            descending: true,
            cancellationToken).ConfigureAwait(false);
        return result.Items.Select(ToDomain).ToArray();
    }

    public Task ClearAsync(CancellationToken cancellationToken = default) =>
        ClearCoreAsync(cancellationToken);

    private static StoredUsageEvent ToStored(UsageEvent value) =>
        new(
            value.EventKey,
            value.SessionId,
            value.ParentSessionId,
            value.EventIndex,
            value.OccurredAt,
            ModelNameNormalizer.Normalize(value.Model),
            value.RawModel,
            ToStored(value.Tokens),
            value.Tokens.ReasoningOutputTokens > 0,
            value.SourceFileIdentity);

    private static UsageEvent ToDomain(StoredUsageEvent value) =>
        new(
            value.EventKey,
            value.SessionId,
            value.ParentSessionId,
            value.EventIndex,
            value.OccurredAt,
            value.Model,
            value.RawModel,
            ToDomain(value.Tokens),
            value.SourceFileIdentity);

    private static UsageRollup ToDomain(StoredRollup value) =>
        new(
            value.BucketStartUtc,
            value.Model,
            value.CallCount,
            ToDomain(value.Tokens));

    private static SyncFileState ToDomain(StoredSyncCursor value) =>
        new(
            value.FileIdentity,
            value.FilePath,
            value.ByteOffset,
            value.LastEventIndex,
            ToDomain(value.LastCumulativeUsage),
            value.LastWriteTimeUtc,
            value.SessionId,
            value.Model,
            value.IsArchived);

    private static ParsedTokenUsage ToStored(TokenUsage value) =>
        new(
            value.InputTokens,
            value.CachedInputTokens,
            value.CacheWriteInputTokens,
            value.OutputTokens,
            value.ReasoningOutputTokens);

    private static TokenUsage ToDomain(ParsedTokenUsage value) =>
        new(
            value.InputTokens,
            value.CachedInputTokens,
            value.CacheWriteInputTokens,
            value.OutputTokens,
            value.ReasoningOutputTokens);

    private static long TryGetFileLength(string path, long fallback)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : fallback;
        }
        catch (IOException)
        {
            return fallback;
        }
        catch (UnauthorizedAccessException)
        {
            return fallback;
        }
    }
}
