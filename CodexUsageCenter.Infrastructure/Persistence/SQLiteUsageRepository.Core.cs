using CodexUsageCenter.Infrastructure.Importing;
using Microsoft.Data.Sqlite;

namespace CodexUsageCenter.Infrastructure.Persistence;

public sealed partial class SQLiteUsageRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SQLiteUsageRepository(string databasePath)
        : this(new SqliteConnectionFactory(databasePath))
    {
    }

    internal SQLiteUsageRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory =
            connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public string DatabasePath => _connectionFactory.DatabasePath;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await SqliteSchema.InitializeAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<StoredSyncCursor?> GetStoredCursorAsync(
        string fileIdentity,
        CancellationToken cancellationToken)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CursorSelectSql + " WHERE file_identity = $identity LIMIT 1;";
        command.Parameters.AddWithValue("$identity", fileIdentity);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadCursor(reader)
            : null;
    }

    internal async Task<StoredSyncCursor?> FindStoredCursorByRolloutAsync(
        string rolloutId,
        string exceptFileIdentity,
        CancellationToken cancellationToken)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CursorSelectSql + """
             WHERE rollout_id = $rollout
               AND file_identity <> $identity
              ORDER BY byte_offset DESC, updated_at_utc_ms DESC
             LIMIT 1;
            """;
        command.Parameters.AddWithValue("$rollout", rolloutId);
        command.Parameters.AddWithValue("$identity", exceptFileIdentity);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadCursor(reader)
            : null;
    }

    internal async Task<IReadOnlyList<string>> GetStoredPathsByRolloutAsync(
        string rolloutId,
        CancellationToken cancellationToken)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT source_path
            FROM sync_files
            WHERE rollout_id = $rollout
            ORDER BY byte_offset DESC, updated_at_utc_ms DESC;
            """;
        command.Parameters.AddWithValue("$rollout", rolloutId);

        var result = new List<string>();
        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var path = reader.GetString(0);
            if (File.Exists(path))
            {
                result.Add(path);
            }
        }

        return result;
    }

    internal async Task<StoredCommitResult> CommitParsedChunkAsync(
        StoredSyncCursor cursor,
        IReadOnlyList<StoredUsageEvent> events,
        CancellationToken cancellationToken,
        string? inheritedIdentityToRetire = null,
        bool replaceInheritedData = false)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);

        var inserted = 0;
        var duplicate = 0;
        try
        {
            if (!string.IsNullOrWhiteSpace(inheritedIdentityToRetire) &&
                !string.Equals(
                    inheritedIdentityToRetire,
                    cursor.FileIdentity,
                    StringComparison.OrdinalIgnoreCase))
            {
                if (replaceInheritedData)
                {
                    await DeleteEventsForSourceAsync(
                        connection,
                        transaction,
                        inheritedIdentityToRetire,
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ReassignEventSourceAsync(
                        connection,
                        transaction,
                        inheritedIdentityToRetire,
                        cursor.FileIdentity,
                        cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var usageEvent in events)
            {
                var didInsert = await InsertEventAsync(
                    connection,
                    transaction,
                    usageEvent,
                    cancellationToken).ConfigureAwait(false);
                if (!didInsert)
                {
                    duplicate = checked(duplicate + 1);
                    continue;
                }

                inserted = checked(inserted + 1);
                await AddToRollupAsync(
                    connection,
                    transaction,
                    usageEvent,
                    cancellationToken).ConfigureAwait(false);
            }

            await UpsertCursorAsync(
                connection,
                transaction,
                cursor,
                cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(inheritedIdentityToRetire) &&
                !string.Equals(
                    inheritedIdentityToRetire,
                    cursor.FileIdentity,
                    StringComparison.OrdinalIgnoreCase))
            {
                await DeleteCursorAsync(
                    connection,
                    transaction,
                    inheritedIdentityToRetire,
                    cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new StoredCommitResult(inserted, duplicate);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    internal async Task ResetFileAsync(
        string fileIdentity,
        CancellationToken cancellationToken)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);

        try
        {
            string? aliasIdentity;
            await using (var findAlias = connection.CreateCommand())
            {
                findAlias.Transaction = transaction;
                findAlias.CommandText = """
                    SELECT alias.file_identity
                    FROM sync_files AS current
                    JOIN sync_files AS alias
                      ON alias.rollout_id IS current.rollout_id
                     AND alias.session_id IS current.session_id
                     AND alias.file_identity <> current.file_identity
                    WHERE current.file_identity = $identity
                    ORDER BY alias.updated_at_utc_ms DESC
                    LIMIT 1;
                    """;
                findAlias.Parameters.AddWithValue("$identity", fileIdentity);
                aliasIdentity = await findAlias.ExecuteScalarAsync(cancellationToken)
                    .ConfigureAwait(false) as string;
            }

            if (!string.IsNullOrWhiteSpace(aliasIdentity))
            {
                await ReassignEventSourceAsync(
                    connection,
                    transaction,
                    fileIdentity,
                    aliasIdentity,
                    cancellationToken).ConfigureAwait(false);
                await DeleteCursorAsync(
                    connection,
                    transaction,
                    fileIdentity,
                    cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            await DeleteEventsForSourceAsync(
                connection,
                transaction,
                fileIdentity,
                cancellationToken).ConfigureAwait(false);

            await using (var deleteCursor = connection.CreateCommand())
            {
                deleteCursor.Transaction = transaction;
                deleteCursor.CommandText =
                    "DELETE FROM sync_files WHERE file_identity = $identity;";
                deleteCursor.Parameters.AddWithValue("$identity", fileIdentity);
                await deleteCursor.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    internal async Task MarkFileErrorAsync(
        string fileIdentity,
        string path,
        string? rolloutId,
        Exception error,
        CancellationToken cancellationToken)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sync_files (
                file_identity, source_path, rollout_id, last_write_utc_ticks,
                file_length, byte_offset, last_event_index, current_model, raw_model,
                cumulative_input_tokens, cumulative_cached_tokens,
                cumulative_cache_write_tokens, cumulative_output_tokens,
                cumulative_reasoning_tokens, replay_resolved, status, error,
                updated_at_utc_ms
            ) VALUES (
                $identity, $path, $rollout, 0, 0, 0, 0, 'unknown', 'unknown',
                $zero, $zero, $zero, $zero, $zero, 0, 'error', $error, $now
            )
            ON CONFLICT(file_identity) DO UPDATE SET
                status = 'error',
                error = excluded.error,
                updated_at_utc_ms = excluded.updated_at_utc_ms;
            """;
        command.Parameters.AddWithValue("$identity", fileIdentity);
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$rollout", (object?)rolloutId ?? DBNull.Value);
        AddBlob(command, "$zero", 0);
        command.Parameters.AddWithValue("$error", error.Message);
        command.Parameters.AddWithValue(
            "$now",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<StoredRollup>> GetStoredRollupsAsync(
        DateTimeOffset start,
        DateTimeOffset endExclusive,
        CancellationToken cancellationToken)
    {
        if (endExclusive <= start)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endExclusive),
                "The range end must be later than its start.");
        }

        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT bucket_utc_ms, model, request_count, input_tokens,
                   cached_input_tokens, cache_write_input_tokens, output_tokens,
                   reasoning_output_tokens
            FROM hourly_model_rollups
            WHERE bucket_utc_ms >= $startBucket AND bucket_utc_ms < $end
            ORDER BY bucket_utc_ms, model;
            """;
        var startBucket = StartOfUtcHour(start);
        command.Parameters.AddWithValue(
            "$startBucket",
            startBucket.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", endExclusive.ToUnixTimeMilliseconds());

        var result = new Dictionary<(long Bucket, string Model), StoredRollup>();
        await using (var reader =
                     await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var bucket = reader.GetInt64(0);
                var model = reader.GetString(1);
                result[(bucket, model)] = new StoredRollup(
                    DateTimeOffset.FromUnixTimeMilliseconds(bucket),
                    model,
                    ReadUInt64(reader, 2),
                    ReadTokenUsage(reader, 3));
            }
        }

        var endBucket = StartOfUtcHour(endExclusive);
        var partialBuckets = new HashSet<long>();
        if (start > startBucket)
        {
            partialBuckets.Add(startBucket.ToUnixTimeMilliseconds());
        }

        if (endExclusive > endBucket)
        {
            partialBuckets.Add(endBucket.ToUnixTimeMilliseconds());
        }

        foreach (var bucketMilliseconds in partialBuckets)
        {
            foreach (var key in result.Keys
                         .Where(key => key.Bucket == bucketMilliseconds)
                         .ToArray())
            {
                result.Remove(key);
            }

            var bucketStart =
                DateTimeOffset.FromUnixTimeMilliseconds(bucketMilliseconds);
            var bucketEnd = AddOneHourWithoutOverflow(bucketStart);
            var partialStart = start > bucketStart ? start : bucketStart;
            var partialEnd = endExclusive < bucketEnd ? endExclusive : bucketEnd;
            if (partialEnd <= partialStart)
            {
                continue;
            }

            await AddExactEventRollupsAsync(
                connection,
                transaction,
                partialStart,
                partialEnd,
                result,
                cancellationToken).ConfigureAwait(false);
        }

        var ordered = result.Values
            .OrderBy(item => item.BucketStartUtc)
            .ThenBy(item => item.Model, StringComparer.Ordinal)
            .ToArray();
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ordered;
    }

    internal async Task<(IReadOnlyList<StoredUsageEvent> Items, long Total)> QueryStoredEventsAsync(
        DateTimeOffset start,
        DateTimeOffset endExclusive,
        string? model,
        string? sessionId,
        int offset,
        int limit,
        bool descending,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        var where = """
            occurred_at_utc_ms >= $start AND occurred_at_utc_ms < $end
            AND ($model IS NULL OR model = $model)
            AND ($session IS NULL OR session_id = $session)
            """;

        long total;
        await using (var count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = $"SELECT COUNT(*) FROM usage_events WHERE {where};";
            AddQueryParameters(count, start, endExclusive, model, sessionId);
            total = Convert.ToInt64(
                await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                System.Globalization.CultureInfo.InvariantCulture);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = EventSelectSql + $"""
             WHERE {where}
             ORDER BY occurred_at_utc_ms {(descending ? "DESC" : "ASC")},
                      event_index {(descending ? "DESC" : "ASC")}
             LIMIT $limit OFFSET $offset;
            """;
        AddQueryParameters(command, start, endExclusive, model, sessionId);
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);

        var events = new List<StoredUsageEvent>(Math.Min(limit, 1024));
        await using (var reader =
                     await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                events.Add(ReadEvent(reader));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (events, total);
    }

    internal async Task ClearCoreAsync(CancellationToken cancellationToken)
    {
        await using var connection =
            await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        try
        {
            foreach (var table in new[]
                     {
                         "usage_events",
                         "hourly_model_rollups",
                         "sync_files",
                     })
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table};";
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task ReassignEventSourceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string fromIdentity,
        string toIdentity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE usage_events
            SET source_file_identity = $to
            WHERE source_file_identity = $from;
            """;
        command.Parameters.AddWithValue("$from", fromIdentity);
        command.Parameters.AddWithValue("$to", toIdentity);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task DeleteEventsForSourceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string fileIdentity,
        CancellationToken cancellationToken)
    {
        var events = new List<StoredUsageEvent>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = EventSelectSql + """
                 WHERE source_file_identity = $identity
                 ORDER BY occurred_at_utc_ms, event_index;
                """;
            select.Parameters.AddWithValue("$identity", fileIdentity);
            await using var reader =
                await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                events.Add(ReadEvent(reader));
            }
        }

        foreach (var usageEvent in events)
        {
            await SubtractFromRollupAsync(
                connection,
                transaction,
                usageEvent,
                cancellationToken).ConfigureAwait(false);
        }

        await using var deleteEvents = connection.CreateCommand();
        deleteEvents.Transaction = transaction;
        deleteEvents.CommandText =
            "DELETE FROM usage_events WHERE source_file_identity = $identity;";
        deleteEvents.Parameters.AddWithValue("$identity", fileIdentity);
        await deleteEvents.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task DeleteCursorAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string fileIdentity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "DELETE FROM sync_files WHERE file_identity = $identity;";
        command.Parameters.AddWithValue("$identity", fileIdentity);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> InsertEventAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredUsageEvent value,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO usage_events (
                event_key, session_id, parent_session_id, event_index,
                occurred_at_utc_ms, model, raw_model, source_file_identity,
                input_tokens, cached_input_tokens, cache_write_input_tokens,
                output_tokens, reasoning_output_tokens, reasoning_available,
                imported_at_utc_ms
            ) VALUES (
                $key, $session, $parent, $index, $occurred, $model, $rawModel,
                $source, $input, $cached, $cacheWrite, $output, $reasoning,
                $reasoningAvailable, $imported
            )
            ON CONFLICT DO NOTHING;
            """;
        command.Parameters.AddWithValue("$key", value.EventKey);
        command.Parameters.AddWithValue("$session", value.SessionId);
        command.Parameters.AddWithValue(
            "$parent",
            (object?)value.ParentSessionId ?? DBNull.Value);
        command.Parameters.AddWithValue("$index", value.EventIndex);
        command.Parameters.AddWithValue(
            "$occurred",
            value.OccurredAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$model", value.Model);
        command.Parameters.AddWithValue("$rawModel", value.RawModel);
        command.Parameters.AddWithValue("$source", value.SourceFileIdentity);
        AddTokenParameters(command, value.Tokens);
        command.Parameters.AddWithValue(
            "$reasoningAvailable",
            value.ReasoningAvailable ? 1 : 0);
        command.Parameters.AddWithValue(
            "$imported",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static async Task AddExactEventRollupsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DateTimeOffset start,
        DateTimeOffset endExclusive,
        IDictionary<(long Bucket, string Model), StoredRollup> destination,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = EventSelectSql + """
             WHERE occurred_at_utc_ms >= $start AND occurred_at_utc_ms < $end
             ORDER BY occurred_at_utc_ms, event_index;
            """;
        command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", endExclusive.ToUnixTimeMilliseconds());
        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var usageEvent = ReadEvent(reader);
            var bucket = StartOfUtcHour(usageEvent.OccurredAt);
            var key = (bucket.ToUnixTimeMilliseconds(), usageEvent.Model);
            if (destination.TryGetValue(key, out var current))
            {
                destination[key] = current with
                {
                    CallCount = checked(current.CallCount + 1),
                    Tokens = current.Tokens.CheckedAdd(usageEvent.Tokens),
                };
            }
            else
            {
                destination[key] = new StoredRollup(
                    bucket,
                    usageEvent.Model,
                    1,
                    usageEvent.Tokens);
            }
        }
    }

    private static async Task AddToRollupAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredUsageEvent value,
        CancellationToken cancellationToken)
    {
        var bucket = StartOfUtcHour(value.OccurredAt).ToUnixTimeMilliseconds();
        var existing = await ReadRollupAsync(
            connection,
            transaction,
            bucket,
            value.Model,
            cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (existing is null)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO hourly_model_rollups (
                    bucket_utc_ms, model, request_count, input_tokens,
                    cached_input_tokens, cache_write_input_tokens, output_tokens,
                    reasoning_output_tokens, updated_at_utc_ms
                ) VALUES (
                    $bucket, $model, $count, $input, $cached, $cacheWrite,
                    $output, $reasoning, $updated
                );
                """;
            insert.Parameters.AddWithValue("$bucket", bucket);
            insert.Parameters.AddWithValue("$model", value.Model);
            AddBlob(insert, "$count", 1);
            AddTokenParameters(insert, value.Tokens);
            insert.Parameters.AddWithValue("$updated", now);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var combinedCount = UInt64BlobCodec.CheckedAdd(existing.CallCount, 1);
        var combinedTokens = existing.Tokens.CheckedAdd(value.Tokens);
        await UpdateRollupAsync(
            connection,
            transaction,
            bucket,
            value.Model,
            combinedCount,
            combinedTokens,
            now,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task SubtractFromRollupAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredUsageEvent value,
        CancellationToken cancellationToken)
    {
        var bucket = StartOfUtcHour(value.OccurredAt).ToUnixTimeMilliseconds();
        var existing = await ReadRollupAsync(
            connection,
            transaction,
            bucket,
            value.Model,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException(
                $"Missing rollup for usage event {value.EventKey}.");

        var count = UInt64BlobCodec.CheckedSubtract(existing.CallCount, 1);
        var tokens = new ParsedTokenUsage(
            UInt64BlobCodec.CheckedSubtract(
                existing.Tokens.InputTokens,
                value.Tokens.InputTokens),
            UInt64BlobCodec.CheckedSubtract(
                existing.Tokens.CachedInputTokens,
                value.Tokens.CachedInputTokens),
            UInt64BlobCodec.CheckedSubtract(
                existing.Tokens.CacheWriteInputTokens,
                value.Tokens.CacheWriteInputTokens),
            UInt64BlobCodec.CheckedSubtract(
                existing.Tokens.OutputTokens,
                value.Tokens.OutputTokens),
            UInt64BlobCodec.CheckedSubtract(
                existing.Tokens.ReasoningOutputTokens,
                value.Tokens.ReasoningOutputTokens));

        if (count == 0)
        {
            if (!tokens.IsZero)
            {
                throw new InvalidDataException(
                    $"Rollup {bucket}/{value.Model} has tokens but no calls.");
            }

            await using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM hourly_model_rollups
                WHERE bucket_utc_ms = $bucket AND model = $model;
                """;
            delete.Parameters.AddWithValue("$bucket", bucket);
            delete.Parameters.AddWithValue("$model", value.Model);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        await UpdateRollupAsync(
            connection,
            transaction,
            bucket,
            value.Model,
            count,
            tokens,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<StoredRollup?> ReadRollupAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long bucket,
        string model,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT request_count, input_tokens, cached_input_tokens,
                   cache_write_input_tokens, output_tokens, reasoning_output_tokens
            FROM hourly_model_rollups
            WHERE bucket_utc_ms = $bucket AND model = $model;
            """;
        command.Parameters.AddWithValue("$bucket", bucket);
        command.Parameters.AddWithValue("$model", model);
        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new StoredRollup(
            DateTimeOffset.FromUnixTimeMilliseconds(bucket),
            model,
            ReadUInt64(reader, 0),
            ReadTokenUsage(reader, 1));
    }

    private static async Task UpdateRollupAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long bucket,
        string model,
        ulong count,
        ParsedTokenUsage tokens,
        long updatedAt,
        CancellationToken cancellationToken)
    {
        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE hourly_model_rollups SET
                request_count = $count,
                input_tokens = $input,
                cached_input_tokens = $cached,
                cache_write_input_tokens = $cacheWrite,
                output_tokens = $output,
                reasoning_output_tokens = $reasoning,
                updated_at_utc_ms = $updated
            WHERE bucket_utc_ms = $bucket AND model = $model;
            """;
        AddBlob(update, "$count", count);
        AddTokenParameters(update, tokens);
        update.Parameters.AddWithValue("$updated", updatedAt);
        update.Parameters.AddWithValue("$bucket", bucket);
        update.Parameters.AddWithValue("$model", model);
        if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            throw new InvalidDataException(
                $"Rollup {bucket}/{model} disappeared during an import transaction.");
        }
    }

    private static async Task UpsertCursorAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredSyncCursor value,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO sync_files (
                file_identity, source_path, rollout_id, last_write_utc_ticks,
                file_length, byte_offset, last_event_index, session_id,
                parent_session_id, session_started_utc_ms, current_model, raw_model,
                cumulative_input_tokens, cumulative_cached_tokens,
                cumulative_cache_write_tokens, cumulative_output_tokens,
                cumulative_reasoning_tokens, replay_resolved, status, error,
                updated_at_utc_ms, prefix_length, prefix_fingerprint
            ) VALUES (
                $identity, $path, $rollout, $lastWrite, $length, $offset,
                $eventIndex, $session, $parent, $started, $model, $rawModel,
                $input, $cached, $cacheWrite, $output, $reasoning, $replay,
                $status, $error, $updated, $prefixLength, $prefixFingerprint
            )
            ON CONFLICT(file_identity) DO UPDATE SET
                source_path = excluded.source_path,
                rollout_id = excluded.rollout_id,
                last_write_utc_ticks = excluded.last_write_utc_ticks,
                file_length = excluded.file_length,
                byte_offset = excluded.byte_offset,
                last_event_index = excluded.last_event_index,
                session_id = excluded.session_id,
                parent_session_id = excluded.parent_session_id,
                session_started_utc_ms = excluded.session_started_utc_ms,
                current_model = excluded.current_model,
                raw_model = excluded.raw_model,
                cumulative_input_tokens = excluded.cumulative_input_tokens,
                cumulative_cached_tokens = excluded.cumulative_cached_tokens,
                cumulative_cache_write_tokens = excluded.cumulative_cache_write_tokens,
                cumulative_output_tokens = excluded.cumulative_output_tokens,
                cumulative_reasoning_tokens = excluded.cumulative_reasoning_tokens,
                replay_resolved = excluded.replay_resolved,
                status = excluded.status,
                error = excluded.error,
                prefix_length = excluded.prefix_length,
                prefix_fingerprint = excluded.prefix_fingerprint,
                updated_at_utc_ms = excluded.updated_at_utc_ms;
            """;
        command.Parameters.AddWithValue("$identity", value.FileIdentity);
        command.Parameters.AddWithValue("$path", value.FilePath);
        command.Parameters.AddWithValue(
            "$rollout",
            (object?)value.RolloutId ?? DBNull.Value);
        command.Parameters.AddWithValue("$lastWrite", value.LastWriteTimeUtc.UtcTicks);
        command.Parameters.AddWithValue("$length", value.FileLength);
        command.Parameters.AddWithValue("$offset", value.ByteOffset);
        command.Parameters.AddWithValue("$eventIndex", value.LastEventIndex);
        command.Parameters.AddWithValue(
            "$session",
            (object?)value.SessionId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$parent",
            (object?)value.ParentSessionId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$started",
            value.SessionStartedAt is null
                ? DBNull.Value
                : value.SessionStartedAt.Value.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$model", value.Model);
        command.Parameters.AddWithValue("$rawModel", value.RawModel);
        AddTokenParameters(command, value.LastCumulativeUsage);
        command.Parameters.AddWithValue("$replay", value.ReplayResolved ? 1 : 0);
        command.Parameters.AddWithValue("$status", value.Status);
        command.Parameters.AddWithValue(
            "$error",
            (object?)value.Error ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$updated",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$prefixLength", value.PrefixLength);
        var fingerprint = command.Parameters.Add(
            "$prefixFingerprint",
            SqliteType.Blob);
        fingerprint.Value =
            (object?)value.PrefixFingerprint ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static StoredSyncCursor ReadCursor(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetInt64(5),
            reader.GetInt64(6),
            ReadTokenUsage(reader, 13),
            new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero),
            reader.GetInt64(4),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9)
                ? null
                : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)),
            reader.GetString(10),
            reader.GetString(11),
            reader.GetInt64(18) != 0,
            IsArchivedPath(reader.GetString(1)),
            reader.GetString(19),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.GetInt32(21),
            reader.IsDBNull(22)
                ? null
                : reader.GetFieldValue<byte[]>(22));

    private static StoredUsageEvent ReadEvent(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetInt64(3),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
            reader.GetString(5),
            reader.GetString(6),
            ReadTokenUsage(reader, 8),
            reader.GetInt64(13) != 0,
            reader.GetString(7));

    private static ParsedTokenUsage ReadTokenUsage(
        SqliteDataReader reader,
        int startOrdinal) =>
        new(
            ReadUInt64(reader, startOrdinal),
            ReadUInt64(reader, startOrdinal + 1),
            ReadUInt64(reader, startOrdinal + 2),
            ReadUInt64(reader, startOrdinal + 3),
            ReadUInt64(reader, startOrdinal + 4));

    private static ulong ReadUInt64(SqliteDataReader reader, int ordinal) =>
        UInt64BlobCodec.Decode(reader.GetFieldValue<byte[]>(ordinal));

    private static void AddTokenParameters(
        SqliteCommand command,
        ParsedTokenUsage tokens)
    {
        AddBlob(command, "$input", tokens.InputTokens);
        AddBlob(command, "$cached", tokens.CachedInputTokens);
        AddBlob(command, "$cacheWrite", tokens.CacheWriteInputTokens);
        AddBlob(command, "$output", tokens.OutputTokens);
        AddBlob(command, "$reasoning", tokens.ReasoningOutputTokens);
    }

    private static void AddBlob(SqliteCommand command, string name, ulong value)
    {
        var parameter = command.Parameters.Add(name, SqliteType.Blob);
        parameter.Value = UInt64BlobCodec.Encode(value);
    }

    private static void AddQueryParameters(
        SqliteCommand command,
        DateTimeOffset start,
        DateTimeOffset endExclusive,
        string? model,
        string? sessionId)
    {
        command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", endExclusive.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$model", (object?)model ?? DBNull.Value);
        command.Parameters.AddWithValue("$session", (object?)sessionId ?? DBNull.Value);
    }

    private static DateTimeOffset StartOfUtcHour(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        return new DateTimeOffset(
            utc.Year,
            utc.Month,
            utc.Day,
            utc.Hour,
            0,
            0,
            TimeSpan.Zero);
    }

    private static DateTimeOffset AddOneHourWithoutOverflow(DateTimeOffset value) =>
        value.Year == DateTimeOffset.MaxValue.Year &&
        value.Month == DateTimeOffset.MaxValue.Month &&
        value.Day == DateTimeOffset.MaxValue.Day &&
        value.Hour == 23
            ? DateTimeOffset.MaxValue
            : value.AddHours(1);

    private static bool IsArchivedPath(string path) =>
        path.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries)
            .Any(segment =>
                string.Equals(
                    segment,
                    "archived_sessions",
                    StringComparison.OrdinalIgnoreCase));

    private const string CursorSelectSql = """
        SELECT file_identity, source_path, rollout_id, last_write_utc_ticks,
               file_length, byte_offset, last_event_index, session_id,
               parent_session_id, session_started_utc_ms, current_model, raw_model,
               updated_at_utc_ms, cumulative_input_tokens,
               cumulative_cached_tokens, cumulative_cache_write_tokens,
               cumulative_output_tokens, cumulative_reasoning_tokens,
               replay_resolved, status, error, prefix_length,
               prefix_fingerprint
        FROM sync_files
        """;

    private const string EventSelectSql = """
        SELECT event_key, session_id, parent_session_id, event_index,
               occurred_at_utc_ms, model, raw_model, source_file_identity,
               input_tokens, cached_input_tokens, cache_write_input_tokens,
               output_tokens, reasoning_output_tokens, reasoning_available
        FROM usage_events
        """;
}
