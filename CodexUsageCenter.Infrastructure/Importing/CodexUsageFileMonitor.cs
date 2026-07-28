using System.Collections.Concurrent;
using System.Threading.Channels;

namespace CodexUsageCenter.Infrastructure.Importing;

/// <summary>
/// FileSystemWatcher is intentionally treated only as a refresh hint. A
/// periodic reconciliation repairs dropped, duplicated, or reordered events.
/// </summary>
internal sealed class CodexUsageFileMonitor : IAsyncDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(60);

    private readonly Func<IReadOnlyCollection<string>, CancellationToken, Task>
        _importChangedPaths;
    private readonly Func<CancellationToken, Task> _reconcile;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, byte> _pendingPaths =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<bool> _signals = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false,
        });

    private CancellationTokenSource? _cancellation;
    private Task? _signalLoop;
    private Task? _periodicLoop;
    private int _fullReconcileRequested;

    public CodexUsageFileMonitor(
        string sessionsDirectory,
        string archiveDirectory,
        Func<IReadOnlyCollection<string>, CancellationToken, Task> importChangedPaths,
        Func<CancellationToken, Task> reconcile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveDirectory);
        _importChangedPaths =
            importChangedPaths ?? throw new ArgumentNullException(nameof(importChangedPaths));
        _reconcile = reconcile ?? throw new ArgumentNullException(nameof(reconcile));

        if (Directory.Exists(sessionsDirectory))
        {
            _watchers.Add(CreateWatcher(sessionsDirectory, includeSubdirectories: true));
        }

        if (Directory.Exists(archiveDirectory))
        {
            _watchers.Add(CreateWatcher(archiveDirectory, includeSubdirectories: false));
        }

        // A Codex home can exist before its first session or archive directory.
        // Watch the common root in that case so JSONL files created in a future
        // child directory are still imported immediately instead of waiting for
        // the periodic reconciliation.
        if (!Directory.Exists(sessionsDirectory) ||
            !Directory.Exists(archiveDirectory))
        {
            string? codexHome = Path.GetDirectoryName(
                Path.TrimEndingDirectorySeparator(sessionsDirectory));
            if (!string.IsNullOrWhiteSpace(codexHome) &&
                Directory.Exists(codexHome))
            {
                _watchers.Add(CreateWatcher(codexHome, includeSubdirectories: true));
            }
        }
    }

    public bool IsRunning => _cancellation is not null;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_cancellation is not null)
        {
            return Task.CompletedTask;
        }

        _cancellation = new CancellationTokenSource();
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = true;
        }

        _signalLoop = RunSignalLoopAsync(_cancellation.Token);
        _periodicLoop = RunPeriodicLoopAsync(_cancellation.Token);
        RequestFullReconcile();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var cancellation = Interlocked.Exchange(ref _cancellation, null);
        if (cancellation is null)
        {
            return;
        }

        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
        }

        cancellation.Cancel();
        var tasks = new[] { _signalLoop, _periodicLoop }
            .Where(task => task is not null)
            .Cast<Task>()
            .ToArray();
        try
        {
            await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Normal monitor shutdown.
        }
        finally
        {
            cancellation.Dispose();
            _signalLoop = null;
            _periodicLoop = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }

        _watchers.Clear();
    }

    private FileSystemWatcher CreateWatcher(string directory, bool includeSubdirectories)
    {
        var watcher = new FileSystemWatcher(directory, "*.jsonl")
        {
            IncludeSubdirectories = includeSubdirectories,
            NotifyFilter =
                NotifyFilters.FileName |
                NotifyFilters.CreationTime |
                NotifyFilters.LastWrite |
                NotifyFilters.Size,
            InternalBufferSize = 16 * 1024,
            EnableRaisingEvents = false,
        };
        watcher.Created += OnChanged;
        watcher.Changed += OnChanged;
        watcher.Deleted += OnChanged;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;
        return watcher;
    }

    private void OnChanged(object sender, FileSystemEventArgs args) =>
        QueuePath(args.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs args)
    {
        QueuePath(args.OldFullPath);
        QueuePath(args.FullPath);
    }

    private void OnError(object sender, ErrorEventArgs args) =>
        RequestFullReconcile();

    private void Signal() => _signals.Writer.TryWrite(true);

    private void QueuePath(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _pendingPaths.TryAdd(Path.GetFullPath(path), 0);
        }

        Signal();
    }

    private void RequestFullReconcile()
    {
        Interlocked.Exchange(ref _fullReconcileRequested, 1);
        Signal();
    }

    private async Task RunSignalLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _signals.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (_signals.Reader.TryRead(out _))
                {
                }

                await Task.Delay(Debounce, cancellationToken).ConfigureAwait(false);
                while (_signals.Reader.TryRead(out _))
                {
                }

                var paths = TakePendingPaths();
                if (Interlocked.Exchange(ref _fullReconcileRequested, 0) != 0)
                {
                    await ReconcileSafelyAsync(cancellationToken).ConfigureAwait(false);
                }
                else if (paths.Count > 0)
                {
                    await ImportChangedPathsSafelyAsync(paths, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private IReadOnlyCollection<string> TakePendingPaths()
    {
        var result = new List<string>(_pendingPaths.Count);
        foreach (var path in _pendingPaths.Keys)
        {
            if (_pendingPaths.TryRemove(path, out _))
            {
                result.Add(path);
            }
        }

        return result;
    }

    private async Task ImportChangedPathsSafelyAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken)
    {
        try
        {
            await _importChangedPaths(paths, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // The importer records its own health state. Watcher callbacks must
            // never tear down the long-running reconciliation loops.
        }
    }

    private async Task RunPeriodicLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(ReconcileInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await ReconcileSafelyAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ReconcileSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _reconcile(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // The importer records its own health state. Watcher callbacks must
            // never tear down the long-running reconciliation loops.
        }
    }
}
