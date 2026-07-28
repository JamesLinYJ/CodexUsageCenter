using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Application;

public interface ICodexUsageImporter
{
    /// <summary>
    /// Switches the importer to a different Codex data root. An active watcher is
    /// stopped before the current scan gate is crossed, so no file is read from two
    /// roots concurrently.
    /// </summary>
    Task<bool> ConfigureDataPathAsync(
        string codexDataPath,
        CancellationToken cancellationToken = default);

    Task<ImportResult> ScanAsync(
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<ImportResult> RebuildAsync(
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<SyncHealth> GetHealthAsync(
        CancellationToken cancellationToken = default);

    Task StartWatchingAsync(CancellationToken cancellationToken = default);

    Task StopWatchingAsync(CancellationToken cancellationToken = default);
}
