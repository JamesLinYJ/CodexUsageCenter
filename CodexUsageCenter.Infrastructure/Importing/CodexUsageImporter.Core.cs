using CodexUsageCenter.Application;
using CodexUsageCenter.Infrastructure.Persistence;
using System.Text.Json;

namespace CodexUsageCenter.Infrastructure.Importing;

public sealed partial class CodexUsageImporter : IAsyncDisposable
{
    private const string EventKeyPrefix = "codex:thread-v1";

    private readonly SQLiteUsageRepository _repository;
    private readonly CodexJsonlParser _parser;
    private readonly IUsageChangeNotifier? _changeNotifier;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _healthGate = new();
    private string _sessionsDirectory;
    private string _archiveDirectory;

    private CodexUsageFileMonitor? _monitor;
    private bool _initialized;
    private int _disposeState;
    private ImporterHealthSnapshot _health = ImporterHealthSnapshot.NotStarted;

    public CodexUsageImporter(
        SQLiteUsageRepository repository,
        string? codexHome = null,
        IUsageChangeNotifier? changeNotifier = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _parser = new CodexJsonlParser();
        _changeNotifier = changeNotifier;

        var root = NormalizeCodexHome(codexHome);
        CodexHome = root;
        _sessionsDirectory = Path.Combine(root, "sessions");
        _archiveDirectory = Path.Combine(root, "archived_sessions");
    }

    public string CodexHome { get; private set; }

    internal async Task<bool> ConfigureDataPathCoreAsync(
        string codexDataPath,
        CancellationToken cancellationToken)
    {
        var normalizedRoot = NormalizeCodexHome(codexDataPath);
        EnsureDataRootAvailable(normalizedRoot);
        if (string.Equals(
                normalizedRoot,
                CodexHome,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposeState) != 0,
            this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopMonitorLockedAsync(cancellationToken).ConfigureAwait(false);
            await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                CodexHome = normalizedRoot;
                _sessionsDirectory = Path.Combine(normalizedRoot, "sessions");
                _archiveDirectory = Path.Combine(normalizedRoot, "archived_sessions");
            }
            finally
            {
                _scanGate.Release();
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        return true;
    }

    internal ImporterHealthSnapshot GetHealthSnapshot()
    {
        lock (_healthGate)
        {
            return _health;
        }
    }

    internal async Task<ImporterScanResult> ScanCoreAsync(
        IProgress<ImporterProgressSnapshot>? progress,
        CancellationToken cancellationToken,
        bool rebuild = false)
    {
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureDataRootAvailable(CodexHome);
            if (!_initialized)
            {
                await _repository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }

            var previousHealth = GetHealthSnapshot();
            SetHealth(new ImporterHealthSnapshot(
                ImporterHealthState.Syncing,
                previousHealth.LastSuccessfulSyncAt,
                previousHealth.PendingFiles,
                previousHealth.SkippedFiles,
                null));
            var warnings = new List<string>();
            var files = CollectFiles(warnings);
            if (rebuild && warnings.Count > 0)
            {
                throw new IOException(
                    "The Codex data root could not be enumerated completely; " +
                    "the existing index was preserved. " +
                    string.Join(" | ", warnings.Take(3)));
            }

            if (rebuild)
            {
                await _repository.ClearCoreAsync(cancellationToken).ConfigureAwait(false);
            }

            var rolloutIndex = BuildRolloutIndex(files);
            var replayContext = new ReplayResolutionContext(
                _repository,
                rolloutIndex,
                BuildMaximumReplayCutoffs(files, warnings));
            var totalBytes = SumFileLengths(files);
            var processedBytes = 0L;
            var inserted = 0;
            var duplicates = 0;
            var skipped = 0;
            var pending = 0;

            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = files[index];
                long currentLength = 0;
                progress?.Report(new ImporterProgressSnapshot(
                    index,
                    files.Count,
                    processedBytes,
                    totalBytes,
                    path));

                try
                {
                    var info = new FileInfo(path);
                    currentLength = info.Length;
                    var outcome = await ImportFileAsync(
                        path,
                        info,
                        replayContext,
                        cancellationToken).ConfigureAwait(false);
                    inserted = checked(inserted + outcome.InsertedEvents);
                    duplicates = checked(duplicates + outcome.DuplicateEvents);
                    if (outcome.Skipped)
                    {
                        skipped = checked(skipped + 1);
                    }

                    if (outcome.Pending)
                    {
                        pending = checked(pending + 1);
                    }

                    warnings.AddRange(outcome.Warnings);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error)
                {
                    skipped = checked(skipped + 1);
                    var warning = $"Unable to import {path}: {error.Message}";
                    warnings.Add(warning);
                    await TryMarkFileErrorAsync(path, error, cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    processedBytes = checked(processedBytes + currentLength);
                    progress?.Report(new ImporterProgressSnapshot(
                        index + 1,
                        files.Count,
                        processedBytes,
                        totalBytes,
                        path));
                }
            }

            var completed = DateTimeOffset.UtcNow;
            SetHealth(new ImporterHealthSnapshot(
                warnings.Count == 0
                    ? ImporterHealthState.Healthy
                    : ImporterHealthState.Degraded,
                completed,
                pending,
                skipped,
                warnings.Count == 0
                    ? null
                    : $"{warnings.Count} file warning(s); imported data remains available."));

            return new ImporterScanResult(
                files.Count,
                inserted,
                duplicates,
                skipped,
                warnings,
                completed);
        }
        catch (OperationCanceledException)
        {
            SetHealth(new ImporterHealthSnapshot(
                ImporterHealthState.Degraded,
                GetHealthSnapshot().LastSuccessfulSyncAt,
                GetHealthSnapshot().PendingFiles,
                GetHealthSnapshot().SkippedFiles,
                "Synchronization was cancelled."));
            throw;
        }
        catch (Exception error)
        {
            SetHealth(new ImporterHealthSnapshot(
                ImporterHealthState.Failed,
                GetHealthSnapshot().LastSuccessfulSyncAt,
                GetHealthSnapshot().PendingFiles,
                GetHealthSnapshot().SkippedFiles,
                error.Message));
            throw;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private async Task<ImporterScanResult> ImportChangedPathsCoreAsync(
        IReadOnlyCollection<string> changedPaths,
        CancellationToken cancellationToken)
    {
        var files = changedPaths
            .Where(path =>
                string.Equals(
                    Path.GetExtension(path),
                    ".jsonl",
                    StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .Where(IsPathInsideConfiguredDataRoots)
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialized)
            {
                await _repository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }

            var previousHealth = GetHealthSnapshot();
            SetHealth(new ImporterHealthSnapshot(
                ImporterHealthState.Syncing,
                previousHealth.LastSuccessfulSyncAt,
                previousHealth.PendingFiles,
                previousHealth.SkippedFiles,
                null));

            var warnings = new List<string>();
            var replayContext = new ReplayResolutionContext(
                _repository,
                BuildRolloutIndex(files),
                BuildMaximumReplayCutoffs(files, warnings));
            var inserted = 0;
            var duplicates = 0;
            var skipped = 0;
            var pending = 0;

            foreach (var path in files)
            {
                try
                {
                    var info = new FileInfo(path);
                    var outcome = await ImportFileAsync(
                        path,
                        info,
                        replayContext,
                        cancellationToken).ConfigureAwait(false);
                    inserted = checked(inserted + outcome.InsertedEvents);
                    duplicates = checked(duplicates + outcome.DuplicateEvents);
                    if (outcome.Skipped)
                    {
                        skipped = checked(skipped + 1);
                    }

                    if (outcome.Pending)
                    {
                        pending = checked(pending + 1);
                    }

                    warnings.AddRange(outcome.Warnings);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error)
                {
                    skipped = checked(skipped + 1);
                    warnings.Add($"Unable to import {path}: {error.Message}");
                    await TryMarkFileErrorAsync(path, error, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            var completed = DateTimeOffset.UtcNow;
            SetHealth(new ImporterHealthSnapshot(
                warnings.Count == 0
                    ? ImporterHealthState.Healthy
                    : ImporterHealthState.Degraded,
                completed,
                pending,
                skipped,
                warnings.Count == 0
                    ? null
                    : $"{warnings.Count} file warning(s); imported data remains available."));
            return new ImporterScanResult(
                files.Length,
                inserted,
                duplicates,
                skipped,
                warnings,
                completed);
        }
        catch (OperationCanceledException)
        {
            SetHealth(new ImporterHealthSnapshot(
                ImporterHealthState.Degraded,
                GetHealthSnapshot().LastSuccessfulSyncAt,
                GetHealthSnapshot().PendingFiles,
                GetHealthSnapshot().SkippedFiles,
                "Synchronization was cancelled."));
            throw;
        }
        catch (Exception error)
        {
            SetHealth(new ImporterHealthSnapshot(
                ImporterHealthState.Failed,
                GetHealthSnapshot().LastSuccessfulSyncAt,
                GetHealthSnapshot().PendingFiles,
                GetHealthSnapshot().SkippedFiles,
                error.Message));
            throw;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    internal async Task StartWatchingCoreAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposeState) != 0,
            this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_monitor is not null)
            {
                return;
            }

            var monitor = new CodexUsageFileMonitor(
                _sessionsDirectory,
                _archiveDirectory,
                async (paths, token) =>
                {
                    var result = await ImportChangedPathsCoreAsync(paths, token)
                        .ConfigureAwait(false);
                    PublishChange(result);
                },
                async token =>
                {
                    var result = await ScanCoreAsync(progress: null, token)
                        .ConfigureAwait(false);
                    PublishChange(result);
                });
            try
            {
                await monitor.StartAsync(cancellationToken).ConfigureAwait(false);
                _monitor = monitor;
            }
            catch
            {
                await monitor.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    internal async Task StopWatchingCoreAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposeState) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopMonitorLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopMonitorLockedAsync(CancellationToken.None).ConfigureAwait(false);
            await _scanGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            _scanGate.Release();
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
            _scanGate.Dispose();
        }
    }

    private async Task StopMonitorLockedAsync(CancellationToken cancellationToken)
    {
        var monitor = Interlocked.Exchange(ref _monitor, null);
        if (monitor is not null)
        {
            await monitor.StopAsync(cancellationToken).ConfigureAwait(false);
            await monitor.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string NormalizeCodexHome(string? codexHome) =>
        string.IsNullOrWhiteSpace(codexHome)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".codex")
            : Path.GetFullPath(
                Environment.ExpandEnvironmentVariables(codexHome.Trim()));

    private static void EnsureDataRootAvailable(string codexHome)
    {
        if (!Directory.Exists(codexHome))
        {
            throw new DirectoryNotFoundException(
                $"The Codex data root does not exist: {codexHome}");
        }

        try
        {
            using var entries = Directory
                .EnumerateFileSystemEntries(codexHome)
                .GetEnumerator();
            _ = entries.MoveNext();
        }
        catch (UnauthorizedAccessException error)
        {
            throw new IOException(
                $"Access to the Codex data root was denied: {codexHome}",
                error);
        }
        catch (IOException error)
        {
            throw new IOException(
                $"The Codex data root could not be read: {codexHome}",
                error);
        }
    }

    private void PublishChange(ImporterScanResult result, bool indexRebuilt = false) =>
        _changeNotifier?.Publish(result.InsertedEvents, indexRebuilt);

    private async Task<FileImportOutcome> ImportFileAsync(
        string path,
        FileInfo info,
        ReplayResolutionContext replayContext,
        CancellationToken cancellationToken)
    {
        var identity = NormalizeFileIdentity(path);
        var rolloutId = CodexJsonlParser.GetRolloutId(path);
        var stored = await _repository.GetStoredCursorAsync(identity, cancellationToken)
            .ConfigureAwait(false);
        var inherited = false;
        string? inheritedIdentityToRetire = null;
        var replaceInheritedData = false;

        if (stored is null && rolloutId is not null)
        {
            stored = await _repository.FindStoredCursorByRolloutAsync(
                rolloutId,
                identity,
                cancellationToken).ConfigureAwait(false);
            inherited = stored is not null;
        }

        if (stored is not null && info.Length < stored.ByteOffset)
        {
            if (inherited)
            {
                if (File.Exists(stored.FilePath))
                {
                    return FileImportOutcome.Deferred(
                        $"{path}: rollout copies disagree; both source files still exist.");
                }

                inheritedIdentityToRetire = stored.FileIdentity;
                replaceInheritedData = true;
            }
            else
            {
                await _repository.ResetFileAsync(identity, cancellationToken)
                    .ConfigureAwait(false);
            }

            stored = null;
            inherited = false;
        }

        var markerValidated = false;
        FilePrefixMarker currentMarker;
        if (stored is not null &&
            stored.PrefixLength > 0 &&
            stored.PrefixFingerprint is { Length: 32 })
        {
            currentMarker = await FilePrefixFingerprint.CaptureAsync(
                path,
                stored.PrefixLength,
                cancellationToken).ConfigureAwait(false);
            markerValidated = FilePrefixFingerprint.Matches(
                currentMarker,
                stored.PrefixLength,
                stored.PrefixFingerprint);
            if (!markerValidated)
            {
                if (inherited)
                {
                    if (File.Exists(stored.FilePath))
                    {
                        return FileImportOutcome.Deferred(
                            $"{path}: rollout copies disagree; both source files still exist.");
                    }

                    inheritedIdentityToRetire = stored.FileIdentity;
                    replaceInheritedData = true;
                }
                else
                {
                    await _repository.ResetFileAsync(identity, cancellationToken)
                        .ConfigureAwait(false);
                }

                stored = null;
                inherited = false;
                currentMarker = await FilePrefixFingerprint.CaptureAsync(
                    path,
                    prefixLength: null,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            if (inherited)
            {
                if (File.Exists(stored!.FilePath))
                {
                    return FileImportOutcome.Deferred(
                        $"{path}: rollout copies cannot be compared because the stored cursor has no prefix marker.");
                }

                // A cursor created before marker support cannot safely be
                // inherited across paths. Re-read from byte zero and replace
                // the old source atomically after parsing succeeds.
                inheritedIdentityToRetire = stored.FileIdentity;
                replaceInheritedData = true;
                stored = null;
                inherited = false;
            }

            currentMarker = await FilePrefixFingerprint.CaptureAsync(
                path,
                prefixLength: null,
                cancellationToken).ConfigureAwait(false);
        }

        if (inherited &&
            stored is not null &&
            !File.Exists(stored.FilePath))
        {
            inheritedIdentityToRetire = stored.FileIdentity;
        }

        if (stored is not null &&
            !inherited &&
            markerValidated &&
            info.Length == stored.FileLength &&
            info.LastWriteTimeUtc <= stored.LastWriteTimeUtc.UtcDateTime &&
            stored.Status is "ready")
        {
            return FileImportOutcome.SkippedFile;
        }

        var seed = stored?.ToParserState() ?? ParserState.Empty;
        var parsed = await _parser.ParseIncrementalAsync(
            path,
            seed,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            cancellationToken).ConfigureAwait(false);

        if (parsed.State.SessionId is null)
        {
            return FileImportOutcome.Deferred(
                $"{path}: token data is waiting for valid session_meta.");
        }

        if (rolloutId is not null &&
            !string.Equals(
                rolloutId,
                parsed.State.SessionId,
                StringComparison.OrdinalIgnoreCase))
        {
            return FileImportOutcome.Deferred(
                $"{path}: rollout UUID and session metadata ID do not match.");
        }

        var replayPrefix = 0;
        var replayResolved = parsed.State.ReplayResolved;
        if (!replayResolved)
        {
            if (parsed.State.ParentSessionId is null)
            {
                replayResolved = true;
            }
            else
            {
                var resolution = await ResolveReplayPrefixAsync(
                    parsed,
                    parsed.State.ParentSessionId,
                    replayContext,
                    cancellationToken).ConfigureAwait(false);
                if (!resolution.Resolved)
                {
                    return FileImportOutcome.Deferred(
                        $"{path}: {resolution.Warning}");
                }

                replayPrefix = resolution.Prefix;
                replayResolved = true;
            }
        }

        var storedEvents = parsed.TokenEvents
            .Skip(replayPrefix)
            .Where(item => item.EventIndex > 0)
            .Select(item => new StoredUsageEvent(
                $"{EventKeyPrefix}:{parsed.State.SessionId}:{item.EventIndex}",
                parsed.State.SessionId,
                parsed.State.ParentSessionId,
                item.EventIndex,
                item.OccurredAt,
                item.Model,
                item.RawModel,
                item.Tokens,
                item.ReasoningAvailable,
                identity))
            .ToArray();

        var status = parsed.HasPartialTail ? "partial_tail" : "ready";
        var warnings = parsed.Diagnostics
            .Concat(
                parsed.MalformedRelevantLines == 0
                    ? []
                    : new[]
                    {
                        $"{path}: skipped {parsed.MalformedRelevantLines} malformed relevant JSONL line(s).",
                    })
            .ToArray();
        var cursor = new StoredSyncCursor(
            identity,
            Path.GetFullPath(path),
            rolloutId,
            parsed.State.ByteOffset,
            parsed.State.LastEventIndex,
            parsed.State.CumulativeTokens ?? ParsedTokenUsage.Zero,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            parsed.FileLength,
            parsed.State.SessionId,
            parsed.State.ParentSessionId,
            parsed.State.SessionStartedAt,
            parsed.State.CurrentModel,
            parsed.State.RawModel,
            replayResolved,
            IsArchivedPath(path),
            status,
            warnings.Length == 0 ? null : string.Join(Environment.NewLine, warnings),
            currentMarker.Length,
            currentMarker.Fingerprint);

        var committed = await _repository.CommitParsedChunkAsync(
            cursor,
            storedEvents,
            cancellationToken,
            inheritedIdentityToRetire,
            replaceInheritedData).ConfigureAwait(false);
        return new FileImportOutcome(
            committed.InsertedEvents,
            committed.DuplicateEvents,
            false,
            false,
            warnings);
    }

    private async Task<ReplayResolution> ResolveReplayPrefixAsync(
        ParsedCodexChunk child,
        string parentSessionId,
        ReplayResolutionContext replayContext,
        CancellationToken cancellationToken)
    {
        if (child.State.SessionStartedAt is null)
        {
            return ReplayResolution.Deferred(
                "parented rollout has no valid root timestamp.");
        }

        var candidates = await replayContext.GetCandidatesAsync(
            parentSessionId,
            cancellationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return ReplayResolution.Deferred(
                $"parent rollout {parentSessionId} was not found.");
        }

        IReadOnlyList<TokenUsageSignature>? first = null;
        foreach (var candidate in candidates)
        {
            IReadOnlyList<TokenUsageSignature> signatures;
            try
            {
                signatures = await replayContext.GetSignaturesBeforeAsync(
                    parentSessionId,
                    candidate,
                    child.State.SessionStartedAt.Value,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (
                error is IOException or
                InvalidDataException or
                UnauthorizedAccessException)
            {
                return ReplayResolution.Deferred(error.Message);
            }

            if (first is null)
            {
                first = signatures;
            }
            else if (!first.SequenceEqual(signatures))
            {
                return ReplayResolution.Deferred(
                    $"multiple parent rollouts for {parentSessionId} disagree.");
            }
        }

        return ReplayResolution.Success(
            CodexJsonlParser.MatchingReplayPrefix(
                child.TokenEvents,
                first ?? Array.Empty<TokenUsageSignature>()));
    }

    private async Task TryMarkFileErrorAsync(
        string path,
        Exception error,
        CancellationToken cancellationToken)
    {
        try
        {
            await _repository.MarkFileErrorAsync(
                NormalizeFileIdentity(path),
                Path.GetFullPath(path),
                CodexJsonlParser.GetRolloutId(path),
                error,
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The original importer failure is the useful diagnostic.
        }
    }

    private List<string> CollectFiles(ICollection<string> warnings)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectSessionFiles(_sessionsDirectory, files, warnings, 0);

        if (Directory.Exists(_archiveDirectory))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(
                             _archiveDirectory,
                             "*.jsonl",
                             SearchOption.TopDirectoryOnly))
                {
                    files.Add(Path.GetFullPath(path));
                }
            }
            catch (IOException error)
            {
                warnings.Add(
                    $"Unable to enumerate archive directory {_archiveDirectory}: {error.Message}");
            }
            catch (UnauthorizedAccessException error)
            {
                warnings.Add(
                    $"Access denied while enumerating archive directory {_archiveDirectory}: {error.Message}");
            }
        }

        return files.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectSessionFiles(
        string directory,
        ISet<string> files,
        ICollection<string> warnings,
        int depth)
    {
        if (depth > 3 || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            foreach (var path in Directory.EnumerateFiles(
                         directory,
                         "*.jsonl",
                         SearchOption.TopDirectoryOnly))
            {
                files.Add(Path.GetFullPath(path));
            }

            if (depth == 3)
            {
                return;
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                var info = new DirectoryInfo(child);
                if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    CollectSessionFiles(child, files, warnings, depth + 1);
                }
            }
        }
        catch (IOException error)
        {
            warnings.Add(
                $"Unable to enumerate Codex session directory {directory}: {error.Message}");
        }
        catch (UnauthorizedAccessException error)
        {
            warnings.Add(
                $"Access denied while enumerating Codex session directory {directory}: {error.Message}");
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildRolloutIndex(
        IEnumerable<string> files)
    {
        var result = new Dictionary<string, List<string>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var rollout = CodexJsonlParser.GetRolloutId(file);
            if (rollout is null)
            {
                continue;
            }

            if (!result.TryGetValue(rollout, out var values))
            {
                values = [];
                result.Add(rollout, values);
            }

            values.Add(file);
        }

        return result.ToDictionary(
            item => item.Key,
            item => (IReadOnlyList<string>)item.Value
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyDictionary<string, DateTimeOffset>
        BuildMaximumReplayCutoffs(
            IEnumerable<string> files,
            ICollection<string> warnings)
    {
        var result = new Dictionary<string, DateTimeOffset>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            try
            {
                var metadata = ReadReplayMetadata(path);
                if (metadata is null)
                {
                    continue;
                }

                if (!result.TryGetValue(metadata.Value.ParentSessionId, out var current) ||
                    metadata.Value.StartedAt > current)
                {
                    result[metadata.Value.ParentSessionId] = metadata.Value.StartedAt;
                }
            }
            catch (IOException error)
            {
                warnings.Add(
                    $"Unable to inspect replay metadata for {path}: {error.Message}");
            }
            catch (UnauthorizedAccessException error)
            {
                warnings.Add(
                    $"Access denied while inspecting replay metadata for {path}: {error.Message}");
            }
            catch (JsonException error)
            {
                warnings.Add(
                    $"Invalid session metadata in {path}: {error.Message}");
            }
        }

        return result;
    }

    private static (string ParentSessionId, DateTimeOffset StartedAt)?
        ReadReplayMetadata(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 16 * 1024,
            FileOptions.SequentialScan);
        using var reader = new StreamReader(stream);
        var line = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (!root.TryGetProperty("payload", out var payload) ||
            payload.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("timestamp", out var timestampElement) ||
            timestampElement.ValueKind != JsonValueKind.String ||
            !DateTimeOffset.TryParse(
                timestampElement.GetString(),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal |
                System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var startedAt))
        {
            return null;
        }

        var parentSessionId = TryGetNonEmptyString(payload, "forked_from_id");
        if (parentSessionId is null &&
            payload.TryGetProperty("source", out var source) &&
            source.ValueKind == JsonValueKind.Object &&
            source.TryGetProperty("subagent", out var subagent) &&
            subagent.ValueKind == JsonValueKind.Object &&
            subagent.TryGetProperty("thread_spawn", out var spawn) &&
            spawn.ValueKind == JsonValueKind.Object)
        {
            parentSessionId = TryGetNonEmptyString(spawn, "parent_thread_id");
        }

        return parentSessionId is not null &&
               Guid.TryParse(parentSessionId, out var parentId)
            ? (parentId.ToString("D"), startedAt.ToUniversalTime())
            : null;
    }

    private static string? TryGetNonEmptyString(
        JsonElement value,
        string property) =>
        value.TryGetProperty(property, out var element) &&
        element.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(element.GetString())
            ? element.GetString()
            : null;

    private static long SumFileLengths(IEnumerable<string> files)
    {
        var result = 0L;
        foreach (var path in files)
        {
            try
            {
                result = checked(result + new FileInfo(path).Length);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return result;
    }

    private bool IsPathInsideConfiguredDataRoots(string path) =>
        IsPathInside(path, _sessionsDirectory) ||
        IsPathInside(path, _archiveDirectory);

    private static bool IsPathInside(string path, string directory)
    {
        var relative = Path.GetRelativePath(
            Path.GetFullPath(directory),
            Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) &&
               !relative.Equals("..", StringComparison.Ordinal) &&
               !relative.StartsWith(
                   $"..{Path.DirectorySeparatorChar}",
                   StringComparison.Ordinal) &&
               !relative.StartsWith(
                   $"..{Path.AltDirectorySeparatorChar}",
                   StringComparison.Ordinal);
    }

    private static string NormalizeFileIdentity(string path) =>
        Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();

    private static bool IsArchivedPath(string path) =>
        path.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries)
            .Any(segment =>
                string.Equals(
                    segment,
                    "archived_sessions",
                    StringComparison.OrdinalIgnoreCase));

    private void SetHealth(ImporterHealthSnapshot value)
    {
        lock (_healthGate)
        {
            _health = value;
        }
    }
}

internal enum ImporterHealthState
{
    NotStarted,
    Syncing,
    Healthy,
    Degraded,
    Failed,
}

internal sealed record ImporterHealthSnapshot(
    ImporterHealthState State,
    DateTimeOffset? LastSuccessfulSyncAt,
    int PendingFiles,
    int SkippedFiles,
    string? Message)
{
    public static ImporterHealthSnapshot NotStarted { get; } =
        new(ImporterHealthState.NotStarted, null, 0, 0, null);

    public static ImporterHealthSnapshot Syncing { get; } =
        new(ImporterHealthState.Syncing, null, 0, 0, null);
}

internal sealed record ImporterProgressSnapshot(
    int FilesProcessed,
    int TotalFiles,
    long BytesProcessed,
    long TotalBytes,
    string? CurrentFile);

internal sealed record ImporterScanResult(
    int FilesScanned,
    int InsertedEvents,
    int DuplicateEvents,
    int SkippedFiles,
    IReadOnlyList<string> Warnings,
    DateTimeOffset CompletedAt);

internal sealed record FileImportOutcome(
    int InsertedEvents,
    int DuplicateEvents,
    bool Skipped,
    bool Pending,
    IReadOnlyList<string> Warnings)
{
    public static FileImportOutcome SkippedFile { get; } =
        new(0, 0, true, false, Array.Empty<string>());

    public static FileImportOutcome Deferred(string warning) =>
        new(0, 0, true, true, new[] { warning });
}

internal readonly record struct ReplayResolution(
    bool Resolved,
    int Prefix,
    string? Warning)
{
    public static ReplayResolution Success(int prefix) => new(true, prefix, null);

    public static ReplayResolution Deferred(string warning) => new(false, 0, warning);
}
