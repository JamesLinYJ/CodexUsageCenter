using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CodexUsageCenter.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace CodexUsageCenter.Tests;

public sealed class SQLiteUsageRepositoryTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 7, 28, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Initialize_CreatesStrictEightByteBlobTokenColumns()
    {
        using var directory = new TestDirectory();
        string databasePath = directory.File("schema.db");
        var repository = new SQLiteUsageRepository(databasePath);
        await repository.InitializeAsync();

        await using var connection = new SqliteConnection($"Data Source={databasePath}");
        await connection.OpenAsync();

        await AssertBlobColumnsAsync(
            connection,
            "usage_events",
            "input_tokens",
            "cached_input_tokens",
            "cache_write_input_tokens",
            "output_tokens",
            "reasoning_output_tokens");
        await AssertBlobColumnsAsync(
            connection,
            "hourly_model_rollups",
            "request_count",
            "input_tokens",
            "cached_input_tokens",
            "cache_write_input_tokens",
            "output_tokens",
            "reasoning_output_tokens");
        await AssertBlobColumnsAsync(
            connection,
            "sync_files",
            "cumulative_input_tokens",
            "cumulative_cached_tokens",
            "cumulative_cache_write_tokens",
            "cumulative_output_tokens",
            "cumulative_reasoning_tokens");

        await using var invalid = connection.CreateCommand();
        invalid.CommandText = """
            INSERT INTO usage_events (
                event_key, session_id, event_index, occurred_at_utc_ms,
                model, raw_model, source_file_identity, input_tokens,
                cached_input_tokens, cache_write_input_tokens, output_tokens,
                reasoning_output_tokens, reasoning_available, imported_at_utc_ms
            ) VALUES (
                'bad', 'session', 1, 0, 'model', 'model', 'source',
                X'00', zeroblob(8), zeroblob(8), zeroblob(8), zeroblob(8), 0, 0
            );
            """;

        SqliteException error =
            await Assert.ThrowsAsync<SqliteException>(() => invalid.ExecuteNonQueryAsync());
        Assert.Equal(19, error.SqliteErrorCode);
    }

    [Fact]
    public async Task Commit_IsIdempotentAndPreservesUInt64MaxExactly()
    {
        using var directory = new TestDirectory();
        var repository = await CreateRepositoryAsync(directory);
        UsageEvent usageEvent = Event(
            key: "event-1",
            session: "session-1",
            index: 1,
            at: BaseTime.AddMinutes(5),
            model: "OpenAI/GPT-5-Codex-2026-07-28",
            tokens: new TokenUsage(ulong.MaxValue, 0, 0, 8, 3));
        ImportBatch batch = Batch(
            directory,
            "file-1",
            "session-1",
            [usageEvent],
            lastCumulative: usageEvent.Tokens);

        ImportCommitResult first = await repository.CommitImportBatchAsync(batch);
        ImportCommitResult second = await repository.CommitImportBatchAsync(batch);

        Assert.Equal(new ImportCommitResult(1, 0), first);
        Assert.Equal(new ImportCommitResult(0, 1), second);
        UsageEvent stored = Assert.Single(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(RangeAroundBase()))).Items);
        Assert.Equal(ulong.MaxValue, stored.Tokens.InputTokens);

        UsageRollup rollup = Assert.Single(
            await repository.GetRollupsAsync(RangeAroundBase()));
        Assert.Equal(1UL, rollup.CallCount);
        Assert.Equal(ulong.MaxValue, rollup.Tokens.InputTokens);

        SyncFileState cursor =
            Assert.IsType<SyncFileState>(
                await repository.GetSyncFileStateAsync("file-1"));
        Assert.Equal(ulong.MaxValue, cursor.LastCumulativeUsage.InputTokens);
    }

    [Fact]
    public async Task Commit_MaintainsHourlyModelRollupsAndQueriesPagedFilteredEvents()
    {
        using var directory = new TestDirectory();
        var repository = await CreateRepositoryAsync(directory);
        UsageEvent[] events =
        [
            Event("event-1", "session-a", 1, BaseTime.AddMinutes(1), "gpt-a",
                new TokenUsage(10, 1, 2, 3, 1)),
            Event("event-2", "session-a", 2, BaseTime.AddMinutes(2), "gpt-a",
                new TokenUsage(20, 2, 3, 4, 2)),
            Event("event-3", "session-a", 3, BaseTime.AddMinutes(3), "gpt-b",
                new TokenUsage(30, 3, 4, 5, 3)),
            Event("event-4", "session-a", 4, BaseTime.AddHours(1), "gpt-a",
                new TokenUsage(40, 4, 5, 6, 4)),
            Event("event-5", "session-a", 5, BaseTime.AddHours(1).AddMinutes(1), "gpt-b",
                new TokenUsage(50, 5, 6, 7, 5)),
        ];
        await repository.CommitImportBatchAsync(
            Batch(
                directory,
                "file-page",
                "session-a",
                events,
                new TokenUsage(150, 15, 20, 25, 15)));

        UsageEventPage page = await repository.GetUsageEventsAsync(
            new UsageEventQuery(
                RangeAroundBase(),
                Offset: 1,
                Limit: 2,
                Descending: true));

        Assert.Equal(5, page.TotalCount);
        Assert.Equal([4L, 3L], page.Items.Select(item => item.EventIndex));

        UsageEventPage filtered = await repository.GetUsageEventsAsync(
            new UsageEventQuery(
                RangeAroundBase(),
                Model: "openai/GPT-A",
                SessionId: "session-a",
                Limit: 20,
                Descending: false));
        Assert.Equal(3, filtered.TotalCount);
        Assert.All(filtered.Items, item => Assert.Equal("gpt-a", item.Model));

        IReadOnlyList<UsageRollup> rollups =
            await repository.GetRollupsAsync(RangeAroundBase());
        Assert.Equal(4, rollups.Count);
        UsageRollup firstBucketModelA = Assert.Single(
            rollups,
            item =>
                item.BucketStartUtc == BaseTime &&
                item.Model == "gpt-a");
        Assert.Equal(2UL, firstBucketModelA.CallCount);
        Assert.Equal(new TokenUsage(30, 3, 5, 7, 3), firstBucketModelA.Tokens);
        Assert.Equal(
            ["gpt-a", "gpt-b"],
            await repository.GetDetectedModelsAsync());
    }

    [Fact]
    public async Task Commit_RollsBackEventsRollupAndCursorWhenAggregationOverflows()
    {
        using var directory = new TestDirectory();
        var repository = await CreateRepositoryAsync(directory);
        UsageEvent[] events =
        [
            Event(
                "overflow-1",
                "overflow-session",
                1,
                BaseTime.AddMinutes(1),
                "gpt-overflow",
                new TokenUsage(ulong.MaxValue, 0, 0, 0, 0)),
            Event(
                "overflow-2",
                "overflow-session",
                2,
                BaseTime.AddMinutes(2),
                "gpt-overflow",
                new TokenUsage(1, 0, 0, 0, 0)),
        ];
        ImportBatch batch = Batch(
            directory,
            "overflow-file",
            "overflow-session",
            events,
            new TokenUsage(1, 0, 0, 0, 0));

        await Assert.ThrowsAsync<OverflowException>(
            () => repository.CommitImportBatchAsync(batch));

        Assert.Empty(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(RangeAroundBase()))).Items);
        Assert.Empty(await repository.GetRollupsAsync(RangeAroundBase()));
        Assert.Null(await repository.GetSyncFileStateAsync("overflow-file"));
    }

    [Fact]
    public async Task Commit_CheckConstraintFailureIsNotTreatedAsDuplicateOrCursorProgress()
    {
        using var directory = new TestDirectory();
        var repository = await CreateRepositoryAsync(directory);
        UsageEvent invalid = Event(
            "invalid-index",
            "invalid-session",
            index: 0,
            BaseTime,
            "gpt-invalid",
            new TokenUsage(1, 0, 0, 0, 0));
        ImportBatch batch = Batch(
            directory,
            "invalid-file",
            "invalid-session",
            [invalid],
            invalid.Tokens);

        SqliteException error = await Assert.ThrowsAsync<SqliteException>(
            () => repository.CommitImportBatchAsync(batch));

        Assert.Equal(19, error.SqliteErrorCode);
        Assert.Empty(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(RangeAroundBase()))).Items);
        Assert.Empty(await repository.GetRollupsAsync(RangeAroundBase()));
        Assert.Null(await repository.GetSyncFileStateAsync("invalid-file"));
    }

    [Fact]
    public async Task Clear_RemovesEventsRollupsAndCursorsAtomically()
    {
        using var directory = new TestDirectory();
        var repository = await CreateRepositoryAsync(directory);
        UsageEvent usageEvent = Event(
            "clear-event",
            "clear-session",
            1,
            BaseTime,
            "gpt",
            new TokenUsage(1, 2, 3, 4, 1));
        await repository.CommitImportBatchAsync(
            Batch(
                directory,
                "clear-file",
                "clear-session",
                [usageEvent],
                usageEvent.Tokens));

        await repository.ClearAsync();

        Assert.Empty(
            (await repository.GetUsageEventsAsync(
                new UsageEventQuery(RangeAroundBase()))).Items);
        Assert.Empty(await repository.GetRollupsAsync(RangeAroundBase()));
        Assert.Null(await repository.GetSyncFileStateAsync("clear-file"));
    }

    private static async Task<SQLiteUsageRepository> CreateRepositoryAsync(
        TestDirectory directory)
    {
        var repository = new SQLiteUsageRepository(directory.File("usage.db"));
        await repository.InitializeAsync();
        return repository;
    }

    private static UsageEvent Event(
        string key,
        string session,
        long index,
        DateTimeOffset at,
        string model,
        TokenUsage tokens) =>
        new(
            key,
            session,
            ParentSessionId: null,
            index,
            at,
            model,
            model,
            tokens,
            SourceFileIdentity: "source");

    private static ImportBatch Batch(
        TestDirectory directory,
        string fileIdentity,
        string session,
        IReadOnlyList<UsageEvent> events,
        TokenUsage lastCumulative) =>
        new(
            new SyncFileState(
                fileIdentity,
                directory.File($"{fileIdentity}.jsonl"),
                ByteOffset: 1_024,
                LastEventIndex: events.Count,
                lastCumulative,
                LastWriteTimeUtc: BaseTime,
                SessionId: session,
                Model: events.FirstOrDefault()?.Model,
                IsArchived: false),
            events);

    private static DateRange RangeAroundBase() =>
        new(BaseTime.AddHours(-1), BaseTime.AddHours(3));

    private static async Task AssertBlobColumnsAsync(
        SqliteConnection connection,
        string table,
        params string[] expectedColumns)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info('{table}');";
        var actual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            actual[reader.GetString(1)] = reader.GetString(2);
        }

        foreach (string expected in expectedColumns)
        {
            Assert.True(actual.TryGetValue(expected, out string? type));
            Assert.Equal("BLOB", type);
        }

        await using var schema = connection.CreateCommand();
        schema.CommandText =
            "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $table;";
        schema.Parameters.AddWithValue("$table", table);
        string sql = Assert.IsType<string>(await schema.ExecuteScalarAsync());
        foreach (string expected in expectedColumns)
        {
            Assert.Contains(
                $"length({expected}) = 8",
                sql,
                StringComparison.OrdinalIgnoreCase);
        }
    }
}
