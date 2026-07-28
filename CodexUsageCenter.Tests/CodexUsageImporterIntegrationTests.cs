using System.Text.Json;
using System.Diagnostics;
using CodexUsageCenter.Domain;
using CodexUsageCenter.Application;
using CodexUsageCenter.Infrastructure.Importing;
using CodexUsageCenter.Infrastructure.Persistence;

namespace CodexUsageCenter.Tests;

public sealed class CodexUsageImporterIntegrationTests
{
    private const string ParentId = "11111111-1111-4111-8111-111111111111";
    private const string ChildId = "22222222-2222-4222-8222-222222222222";
    private const string DirectChildId = "33333333-3333-4333-8333-333333333333";
    private const string MoveId = "44444444-4444-4444-8444-444444444444";
    private const string RestartId = "55555555-5555-4555-8555-555555555555";
    private const string ReplacementId = "88888888-8888-4888-8888-888888888888";
    private const string WatcherAId = "99999999-9999-4999-8999-999999999999";
    private const string WatcherBId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string LateDirectoryId = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string ArchivedReplacementId = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
    private const string SharedPlainId = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";

    [Fact]
    public async Task DirectParentThreadId_PreservesLineageWithoutSkippingChildUsage()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string childPath = SessionPath(codexHome, DirectChildId);
        Directory.CreateDirectory(Path.GetDirectoryName(childPath)!);
        await File.WriteAllTextAsync(
            childPath,
            SessionMetaWithDirectParent(
                DirectChildId,
                ParentId,
                "2026-07-28T10:00:00Z") +
            TurnContext("gpt-5-codex") +
            TotalTokenEvent(25, 5, 2, 8, 3, "2026-07-28T10:01:00Z"));
        var repository = new SQLiteUsageRepository(directory.File("direct-parent.db"));

        await using (var importer = new CodexUsageImporter(repository, codexHome))
        {
            ImportResult result = await importer.ScanAsync();
            Assert.True(
                result.InsertedEvents == 1,
                $"Expected one child event. {string.Join(" | ", result.Warnings)}");
            Assert.Empty(result.Warnings);
        }

        UsageEvent usageEvent = Assert.Single(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(AllTestDates()))).Items);
        Assert.Equal(DirectChildId, usageEvent.SessionId);
        Assert.Equal(ParentId, usageEvent.ParentSessionId);
        Assert.Equal(new TokenUsage(25, 5, 2, 8, 3), usageEvent.Tokens);
    }

    [Fact]
    public async Task ForkedFromId_ReplayedParentPrefixIsNotInsertedForChild()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string parentPath = SessionPath(codexHome, ParentId, "01-parent");
        string childPath = SessionPath(codexHome, ChildId, "02-child");
        Directory.CreateDirectory(Path.GetDirectoryName(parentPath)!);
        await File.WriteAllTextAsync(
            parentPath,
            SessionMeta(ParentId, "2026-07-28T10:00:00Z") +
            TurnContext("gpt-5-codex") +
            TotalTokenEvent(100, 20, 5, 40, 10, "2026-07-28T10:01:00Z") +
            TotalTokenEvent(150, 30, 7, 60, 15, "2026-07-28T10:02:00Z") +
            TurnContext("gpt-5-codex", "2026-07-28T10:02:31Z"));
        await File.WriteAllTextAsync(
            childPath,
            SessionMetaWithFork(
                ChildId,
                ParentId,
                "2026-07-28T10:02:30Z") +
            TurnContext("gpt-5-codex") +
            TotalTokenEvent(100, 20, 5, 40, 10, "2026-07-28T10:01:00Z") +
            TotalTokenEvent(150, 30, 7, 60, 15, "2026-07-28T10:02:00Z") +
            TotalTokenEvent(180, 36, 8, 72, 18, "2026-07-28T10:03:00Z"));
        var repository = new SQLiteUsageRepository(directory.File("fork.db"));

        await using (var importer = new CodexUsageImporter(repository, codexHome))
        {
            ImportResult first = await importer.ScanAsync();
            Assert.True(
                first.InsertedEvents == 3,
                $"Expected parent events plus one fork event. {string.Join(" | ", first.Warnings)}");
            Assert.Empty(first.Warnings);

            ImportResult second = await importer.ScanAsync();
            Assert.Equal(0, second.InsertedEvents);
        }

        UsageEventPage page = await repository.GetUsageEventsAsync(
            new UsageEventQuery(AllTestDates(), Limit: 20));
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(2, page.Items.Count(item => item.SessionId == ParentId));
        UsageEvent childEvent = Assert.Single(
            page.Items,
            item => item.SessionId == ChildId);
        Assert.Equal(3, childEvent.EventIndex);
        Assert.Equal(ParentId, childEvent.ParentSessionId);
        Assert.Equal(new TokenUsage(30, 6, 1, 12, 3), childEvent.Tokens);
    }

    [Fact]
    public async Task MovingActiveRolloutToArchive_InheritsCursorWithoutDuplicates()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string activePath = SessionPath(codexHome, MoveId);
        string archiveDirectory = Path.Combine(codexHome, "archived_sessions");
        string archivedPath = Path.Combine(archiveDirectory, Path.GetFileName(activePath));
        Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
        Directory.CreateDirectory(archiveDirectory);
        await File.WriteAllTextAsync(
            activePath,
            SessionMeta(MoveId, "2026-07-28T11:00:00Z") +
            TurnContext("gpt-5-codex") +
            TotalTokenEvent(40, 10, 2, 12, 3, "2026-07-28T11:01:00Z"));
        var repository = new SQLiteUsageRepository(directory.File("archive.db"));

        await using (var importer = new CodexUsageImporter(repository, codexHome))
        {
            Assert.Equal(1, (await importer.ScanAsync()).InsertedEvents);

            File.Move(activePath, archivedPath);
            ImportResult moved = await importer.ScanAsync();
            Assert.Equal(0, moved.InsertedEvents);

            await File.AppendAllTextAsync(
                archivedPath,
                TotalTokenEvent(70, 16, 3, 20, 5, "2026-07-28T11:02:00Z"));
            ImportResult appended = await importer.ScanAsync();
            Assert.Equal(1, appended.InsertedEvents);
        }

        UsageEventPage page = await repository.GetUsageEventsAsync(
            new UsageEventQuery(AllTestDates(), Limit: 20));
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.Items.Select(item => item.EventKey).Distinct().Count());
        Assert.Equal(
            new TokenUsage(30, 6, 1, 8, 2),
            Assert.Single(page.Items, item => item.EventIndex == 2).Tokens);

        SyncFileState archivedCursor = Assert.IsType<SyncFileState>(
            await repository.GetSyncFileStateAsync(FileIdentity(archivedPath)));
        Assert.True(archivedCursor.IsArchived);
        Assert.Equal(new FileInfo(archivedPath).Length, archivedCursor.ByteOffset);
        Assert.Equal(2, archivedCursor.LastEventIndex);
    }

    [Fact]
    public async Task PartialTail_IsRetriedFromPersistedOffsetAfterImporterRestart()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string activePath = SessionPath(codexHome, RestartId);
        Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
        string completePrefix =
            SessionMeta(RestartId, "2026-07-28T12:00:00Z") +
            TurnContext("gpt-5-codex") +
            TotalTokenEvent(20, 4, 1, 8, 2, "2026-07-28T12:01:00Z");
        string pendingLine =
            TotalTokenEvent(35, 7, 2, 14, 4, "2026-07-28T12:02:00Z")
                .TrimEnd('\n');
        int split = pendingLine.Length / 2;
        await File.WriteAllTextAsync(activePath, completePrefix + pendingLine[..split]);
        string databasePath = directory.File("restart.db");

        var firstRepository = new SQLiteUsageRepository(databasePath);
        long persistedOffset;
        await using (var firstImporter =
                     new CodexUsageImporter(firstRepository, codexHome))
        {
            ImportResult first = await firstImporter.ScanAsync();
            Assert.Equal(1, first.InsertedEvents);
            SyncFileState cursor = Assert.IsType<SyncFileState>(
                await firstRepository.GetSyncFileStateAsync(FileIdentity(activePath)));
            persistedOffset = cursor.ByteOffset;
            Assert.Equal(
                System.Text.Encoding.UTF8.GetByteCount(completePrefix),
                persistedOffset);
            Assert.Equal(1, cursor.LastEventIndex);
        }

        await File.AppendAllTextAsync(activePath, pendingLine[split..] + "\n");

        var restartedRepository = new SQLiteUsageRepository(databasePath);
        await using (var restartedImporter =
                     new CodexUsageImporter(restartedRepository, codexHome))
        {
            ImportResult resumed = await restartedImporter.ScanAsync();
            Assert.Equal(1, resumed.InsertedEvents);
            Assert.Equal(0, resumed.DuplicateEvents);

            ImportResult idempotent = await restartedImporter.ScanAsync();
            Assert.Equal(0, idempotent.InsertedEvents);
        }

        UsageEventPage page = await restartedRepository.GetUsageEventsAsync(
            new UsageEventQuery(AllTestDates(), Limit: 20, Descending: false));
        Assert.Equal(2, page.TotalCount);
        Assert.Equal([1L, 2L], page.Items.Select(item => item.EventIndex));
        Assert.Equal(
            new TokenUsage(15, 3, 1, 6, 2),
            page.Items[1].Tokens);
        SyncFileState resumedCursor = Assert.IsType<SyncFileState>(
            await restartedRepository.GetSyncFileStateAsync(FileIdentity(activePath)));
        Assert.True(resumedCursor.ByteOffset > persistedOffset);
        Assert.Equal(new FileInfo(activePath).Length, resumedCursor.ByteOffset);
    }

    [Fact]
    public async Task SamePathReplacementWithLongerFile_ResetsByPrefixFingerprint()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string path = PlainSessionPath(codexHome, "replace-in-place.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string oldContent =
            SessionMeta(RestartId, "2026-07-28T13:00:00Z") +
            TurnContext("gpt-old") +
            TotalTokenEvent(100, 20, 5, 40, 10, "2026-07-28T13:01:00Z");
        await File.WriteAllTextAsync(path, oldContent);
        var repository = new SQLiteUsageRepository(directory.File("replace.db"));

        await using var importer = new CodexUsageImporter(repository, codexHome);
        Assert.Equal(1, (await importer.ScanAsync()).InsertedEvents);
        StoredSyncCursor before = Assert.IsType<StoredSyncCursor>(
            await repository.GetStoredCursorAsync(
                FileIdentity(path),
                CancellationToken.None));
        byte[] oldFingerprint = Assert.IsType<byte[]>(before.PrefixFingerprint).ToArray();

        string replacement =
            SessionMeta(ReplacementId, "2026-07-28T13:10:00Z") +
            TurnContext("gpt-new") +
            TotalTokenEvent(7, 2, 1, 3, 1, "2026-07-28T13:11:00Z") +
            new string(' ', checked(oldContent.Length + 128));
        await File.WriteAllTextAsync(path, replacement);
        Assert.True(new FileInfo(path).Length >= before.ByteOffset);

        ImportResult replaced = await importer.ScanAsync();

        Assert.Equal(1, replaced.InsertedEvents);
        UsageEventPage page = await repository.GetUsageEventsAsync(
            new UsageEventQuery(AllTestDates(), Limit: 20));
        UsageEvent current = Assert.Single(page.Items);
        Assert.Equal(ReplacementId, current.SessionId);
        Assert.Equal("gpt-new", current.Model);
        Assert.Equal(new TokenUsage(7, 2, 1, 3, 1), current.Tokens);
        Assert.DoesNotContain(page.Items, item => item.SessionId == RestartId);

        UsageRollup rollup = Assert.Single(
            await repository.GetRollupsAsync(AllTestDates()));
        Assert.Equal(1UL, rollup.CallCount);
        Assert.Equal(current.Tokens, rollup.Tokens);
        StoredSyncCursor after = Assert.IsType<StoredSyncCursor>(
            await repository.GetStoredCursorAsync(
                FileIdentity(path),
                CancellationToken.None));
        Assert.Equal(ReplacementId, after.SessionId);
        Assert.False(oldFingerprint.SequenceEqual(after.PrefixFingerprint ?? []));
        Assert.Equal(new FileInfo(path).Length, after.ByteOffset);

        Assert.Equal(0, (await importer.ScanAsync()).InsertedEvents);
    }

    [Fact]
    public async Task Watcher_AppendedFileImportsWithinTwoSecondsWithoutTouchingOtherFile()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string firstPath = PlainSessionPath(codexHome, "watch-a.jsonl");
        string secondPath = PlainSessionPath(codexHome, "watch-b.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(firstPath)!);
        await File.WriteAllTextAsync(
            firstPath,
            SessionMeta(WatcherAId, "2026-07-28T14:00:00Z") +
            TurnContext("gpt-watch") +
            TotalTokenEvent(10, 2, 1, 4, 1, "2026-07-28T14:01:00Z"));
        await File.WriteAllTextAsync(
            secondPath,
            SessionMeta(WatcherBId, "2026-07-28T14:00:00Z") +
            TurnContext("gpt-watch") +
            TotalTokenEvent(20, 4, 2, 8, 2, "2026-07-28T14:01:30Z"));
        var repository = new SQLiteUsageRepository(directory.File("watcher.db"));
        var notifier = new UsageChangeNotifier();
        await using var importer =
            new CodexUsageImporter(repository, codexHome, notifier);

        ImportResult initial = await importer.ScanAsync();
        Assert.Equal(2, initial.InsertedEvents);
        await importer.StartWatchingAsync();
        bool initialReconcileCompleted = await PollUntilAsync(
            async () =>
                (await importer.GetHealthAsync()).LastSuccessfulSyncAt >
                initial.CompletedAt,
            TimeSpan.FromSeconds(3));
        Assert.True(
            initialReconcileCompleted,
            "The watcher's startup reconciliation did not complete.");

        StoredSyncCursor unchangedBefore = Assert.IsType<StoredSyncCursor>(
            await repository.GetStoredCursorAsync(
                FileIdentity(secondPath),
                CancellationToken.None));
        int notifiedInserts = 0;
        notifier.UsageDataChanged += (_, args) =>
            Interlocked.Add(ref notifiedInserts, args.InsertedEvents);

        var stopwatch = Stopwatch.StartNew();
        await File.AppendAllTextAsync(
            firstPath,
            TotalTokenEvent(16, 3, 1, 7, 2, "2026-07-28T14:02:00Z"));
        bool imported = await PollUntilAsync(
            async () =>
                (await repository.GetUsageEventsAsync(
                    new UsageEventQuery(AllTestDates(), Limit: 20))).TotalCount == 3,
            TimeSpan.FromSeconds(2));
        stopwatch.Stop();

        Assert.True(
            imported,
            $"Watcher import exceeded two seconds; elapsed {stopwatch.Elapsed}.");
        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref notifiedInserts));
        UsageEventPage page = await repository.GetUsageEventsAsync(
            new UsageEventQuery(AllTestDates(), Limit: 20));
        Assert.Equal(2, page.Items.Count(item => item.SessionId == WatcherAId));
        Assert.Equal(1, page.Items.Count(item => item.SessionId == WatcherBId));
        Assert.Equal(3, page.Items.Select(item => item.EventKey).Distinct().Count());
        Assert.Equal(
            new TokenUsage(6, 1, 0, 3, 1),
            Assert.Single(
                page.Items,
                item => item.SessionId == WatcherAId && item.EventIndex == 2).Tokens);

        StoredSyncCursor unchangedAfter = Assert.IsType<StoredSyncCursor>(
            await repository.GetStoredCursorAsync(
                FileIdentity(secondPath),
                CancellationToken.None));
        Assert.Equal(unchangedBefore.ByteOffset, unchangedAfter.ByteOffset);
        Assert.Equal(unchangedBefore.FileLength, unchangedAfter.FileLength);
        Assert.Equal(
            unchangedBefore.PrefixFingerprint,
            unchangedAfter.PrefixFingerprint);
        await importer.StopWatchingAsync();
    }

    [Fact]
    public async Task ConfigureMissingRoot_PreservesActivePathAndExistingIndex()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string path = SessionPath(codexHome, WatcherAId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(
            path,
            SessionMeta(WatcherAId, "2026-07-28T15:00:00Z") +
            TurnContext("gpt-path-guard") +
            TotalTokenEvent(12, 3, 1, 5, 1, "2026-07-28T15:01:00Z"));
        var repository = new SQLiteUsageRepository(directory.File("path-guard.db"));
        await using var importer = new CodexUsageImporter(repository, codexHome);
        Assert.Equal(1, (await importer.ScanAsync()).InsertedEvents);

        string missingRoot = directory.File("missing-codex");
        var error = await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => importer.ConfigureDataPathAsync(missingRoot));

        Assert.Contains(missingRoot, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.GetFullPath(codexHome), importer.CodexHome);
        UsageEventPage page = await repository.GetUsageEventsAsync(
            new UsageEventQuery(AllTestDates(), Limit: 20));
        UsageEvent existing = Assert.Single(page.Items);
        Assert.Equal(WatcherAId, existing.SessionId);
        Assert.Equal(new TokenUsage(12, 3, 1, 5, 1), existing.Tokens);
    }

    [Fact]
    public async Task Watcher_SessionsDirectoryCreatedAfterStart_ImportsWithinTwoSeconds()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        Directory.CreateDirectory(codexHome);
        var repository = new SQLiteUsageRepository(directory.File("late-directory.db"));
        await using var importer = new CodexUsageImporter(repository, codexHome);

        Assert.Equal(0, (await importer.ScanAsync()).InsertedEvents);
        await importer.StartWatchingAsync();

        string path = SessionPath(codexHome, LateDirectoryId);
        var stopwatch = Stopwatch.StartNew();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(
            path,
            SessionMeta(LateDirectoryId, "2026-07-28T16:00:00Z") +
            TurnContext("gpt-late-directory") +
            TotalTokenEvent(18, 4, 1, 7, 2, "2026-07-28T16:01:00Z"));

        bool imported = await PollUntilAsync(
            async () =>
                (await repository.GetUsageEventsAsync(
                    new UsageEventQuery(AllTestDates(), Limit: 20))).TotalCount == 1,
            TimeSpan.FromSeconds(2));
        stopwatch.Stop();

        Assert.True(
            imported,
            $"Watcher did not observe a newly created sessions directory within two seconds; elapsed {stopwatch.Elapsed}.");
        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(2));
        UsageEvent usageEvent = Assert.Single(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(AllTestDates(), Limit: 20))).Items);
        Assert.Equal(LateDirectoryId, usageEvent.SessionId);
        Assert.Equal(new TokenUsage(18, 4, 1, 7, 2), usageEvent.Tokens);
        await importer.StopWatchingAsync();
    }

    [Fact]
    public async Task ArchivedReplacementWithChangedPrefix_AtomicallyReplacesInheritedUsage()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string activePath = SessionPath(codexHome, ArchivedReplacementId);
        string archiveDirectory = Path.Combine(codexHome, "archived_sessions");
        string archivedPath = Path.Combine(
            archiveDirectory,
            Path.GetFileName(activePath));
        Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
        await File.WriteAllTextAsync(
            activePath,
            SessionMeta(ArchivedReplacementId, "2026-07-28T17:00:00Z") +
            TurnContext("gpt-before-archive-replacement") +
            TotalTokenEvent(1_000, 200, 50, 400, 100, "2026-07-28T17:01:00Z") +
            new string(' ', 2_048));
        var repository = new SQLiteUsageRepository(
            directory.File("archive-replacement.db"));
        await using var importer = new CodexUsageImporter(repository, codexHome);
        Assert.Equal(1, (await importer.ScanAsync()).InsertedEvents);

        Directory.CreateDirectory(archiveDirectory);
        File.Move(activePath, archivedPath);
        await File.WriteAllTextAsync(
            archivedPath,
            SessionMeta(ArchivedReplacementId, "2026-07-28T17:10:00Z") +
            TurnContext("gpt-after-archive-replacement") +
            TotalTokenEvent(9, 2, 1, 4, 1, "2026-07-28T17:11:00Z"));

        ImportResult replacement = await importer.ScanAsync();

        Assert.Equal(1, replacement.InsertedEvents);
        Assert.Equal(0, replacement.DuplicateEvents);
        UsageEvent current = Assert.Single(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(AllTestDates(), Limit: 20))).Items);
        Assert.Equal("gpt-after-archive-replacement", current.Model);
        Assert.Equal(new TokenUsage(9, 2, 1, 4, 1), current.Tokens);
        UsageRollup rollup = Assert.Single(
            await repository.GetRollupsAsync(AllTestDates()));
        Assert.Equal(1UL, rollup.CallCount);
        Assert.Equal(current.Tokens, rollup.Tokens);
        Assert.Null(
            await repository.GetSyncFileStateAsync(FileIdentity(activePath)));
        SyncFileState archived = Assert.IsType<SyncFileState>(
            await repository.GetSyncFileStateAsync(FileIdentity(archivedPath)));
        Assert.Equal(ArchivedReplacementId, archived.SessionId);
        Assert.Equal(new FileInfo(archivedPath).Length, archived.ByteOffset);
    }

    [Fact]
    public async Task ResetPlainNamedDuplicate_ReassignsSharedSessionEventToRemainingSource()
    {
        using var directory = new TestDirectory();
        string codexHome = directory.File("codex");
        string firstPath = PlainSessionPath(codexHome, "01-shared.jsonl");
        string secondPath = PlainSessionPath(codexHome, "02-shared.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(firstPath)!);
        string content =
            SessionMeta(SharedPlainId, "2026-07-28T18:00:00Z") +
            TurnContext("gpt-shared-source") +
            TotalTokenEvent(30, 6, 2, 12, 3, "2026-07-28T18:01:00Z");
        await File.WriteAllTextAsync(firstPath, content);
        await File.WriteAllTextAsync(secondPath, content);
        var repository = new SQLiteUsageRepository(
            directory.File("shared-source.db"));
        await using var importer = new CodexUsageImporter(repository, codexHome);

        ImportResult imported = await importer.ScanAsync();
        Assert.Equal(1, imported.InsertedEvents);
        Assert.Equal(1, imported.DuplicateEvents);
        Assert.NotNull(
            await repository.GetSyncFileStateAsync(FileIdentity(firstPath)));
        Assert.NotNull(
            await repository.GetSyncFileStateAsync(FileIdentity(secondPath)));

        await repository.ResetFileAsync(
            FileIdentity(firstPath),
            CancellationToken.None);

        Assert.Null(
            await repository.GetSyncFileStateAsync(FileIdentity(firstPath)));
        Assert.NotNull(
            await repository.GetSyncFileStateAsync(FileIdentity(secondPath)));
        UsageEvent remaining = Assert.Single(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(AllTestDates(), Limit: 20))).Items);
        Assert.Equal(FileIdentity(secondPath), remaining.SourceFileIdentity);
        Assert.Equal(new TokenUsage(30, 6, 2, 12, 3), remaining.Tokens);
        UsageRollup rollup = Assert.Single(
            await repository.GetRollupsAsync(AllTestDates()));
        Assert.Equal(1UL, rollup.CallCount);
        Assert.Equal(remaining.Tokens, rollup.Tokens);
    }

    private static DateRange AllTestDates() =>
        new(
            new DateTimeOffset(2026, 7, 27, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 7, 30, 0, 0, 0, TimeSpan.Zero));

    private static string SessionPath(
        string codexHome,
        string rolloutId,
        string prefix = "test") =>
        Path.Combine(
            codexHome,
            "sessions",
            "2026",
            "07",
            "28",
            $"rollout-{prefix}-{rolloutId}.jsonl");

    private static string PlainSessionPath(string codexHome, string fileName) =>
        Path.Combine(
            codexHome,
            "sessions",
            "2026",
            "07",
            "28",
            fileName);

    private static string FileIdentity(string path) =>
        Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();

    private static string SessionMeta(string id, string timestamp) =>
        Line(new
        {
            type = "session_meta",
            timestamp,
            payload = new { id },
        });

    private static string SessionMetaWithDirectParent(
        string id,
        string parentId,
        string timestamp) =>
        Line(new
        {
            type = "session_meta",
            timestamp,
            payload = new
            {
                id,
                parent_thread_id = parentId,
            },
        });

    private static string SessionMetaWithFork(
        string id,
        string parentId,
        string timestamp) =>
        Line(new
        {
            type = "session_meta",
            timestamp,
            payload = new
            {
                id,
                forked_from_id = parentId,
            },
        });

    private static string TurnContext(
        string model,
        string timestamp = "2026-07-28T10:00:01Z") =>
        Line(new
        {
            type = "turn_context",
            timestamp,
            payload = new { model },
        });

    private static string TotalTokenEvent(
        ulong input,
        ulong cached,
        ulong cacheWrite,
        ulong output,
        ulong reasoning,
        string timestamp) =>
        Line(new
        {
            type = "event_msg",
            timestamp,
            payload = new
            {
                type = "token_count",
                info = new
                {
                    total_token_usage = new
                    {
                        input_tokens = input,
                        cached_input_tokens = cached,
                        cache_write_input_tokens = cacheWrite,
                        output_tokens = output,
                        reasoning_output_tokens = reasoning,
                    },
                },
            },
        });

    private static string Line<T>(T value) => JsonSerializer.Serialize(value) + "\n";

    private static async Task<bool> PollUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (await condition())
            {
                return true;
            }

            TimeSpan remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            await Task.Delay(
                remaining < TimeSpan.FromMilliseconds(25)
                    ? remaining
                    : TimeSpan.FromMilliseconds(25));
        }

        return await condition();
    }
}
