using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Infrastructure.Importing;

public sealed partial class CodexUsageImporter : ICodexUsageImporter
{
    public Task<bool> ConfigureDataPathAsync(
        string codexDataPath,
        CancellationToken cancellationToken = default) =>
        ConfigureDataPathCoreAsync(codexDataPath, cancellationToken);

    public async Task<ImportResult> ScanAsync(
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = await ScanCoreAsync(
            progress is null
                ? null
                : new ProgressAdapter(progress),
            cancellationToken).ConfigureAwait(false);
        PublishChange(result);
        return ToDomain(result);
    }

    public async Task<ImportResult> RebuildAsync(
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = await ScanCoreAsync(
            progress is null
                ? null
                : new ProgressAdapter(progress),
            cancellationToken,
            rebuild: true).ConfigureAwait(false);
        PublishChange(result, indexRebuilt: true);
        return ToDomain(result);
    }

    public Task<SyncHealth> GetHealthAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var health = GetHealthSnapshot();
        var state = health.State switch
        {
            ImporterHealthState.NotStarted => SyncState.Idle,
            ImporterHealthState.Syncing => SyncState.Scanning,
            ImporterHealthState.Healthy when _monitor is not null => SyncState.Watching,
            ImporterHealthState.Healthy => SyncState.Idle,
            ImporterHealthState.Degraded => SyncState.Degraded,
            ImporterHealthState.Failed => SyncState.Failed,
            _ => SyncState.Failed,
        };
        return Task.FromResult(new SyncHealth(
            state,
            health.LastSuccessfulSyncAt,
            health.PendingFiles,
            health.SkippedFiles,
            health.Message));
    }

    public Task StartWatchingAsync(CancellationToken cancellationToken = default) =>
        StartWatchingCoreAsync(cancellationToken);

    public Task StopWatchingAsync(CancellationToken cancellationToken = default) =>
        StopWatchingCoreAsync(cancellationToken);

    private static ImportResult ToDomain(ImporterScanResult result) =>
        new(
            result.FilesScanned,
            result.InsertedEvents,
            result.DuplicateEvents,
            result.SkippedFiles,
            result.Warnings,
            result.CompletedAt);

    private sealed class ProgressAdapter(
        IProgress<ImportProgress> target)
        : IProgress<ImporterProgressSnapshot>
    {
        public void Report(ImporterProgressSnapshot value) =>
            target.Report(new ImportProgress(
                value.FilesProcessed,
                value.TotalFiles,
                value.BytesProcessed,
                value.TotalBytes,
                value.CurrentFile));
    }
}
