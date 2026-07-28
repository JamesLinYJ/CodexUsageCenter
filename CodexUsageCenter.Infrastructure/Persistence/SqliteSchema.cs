using Microsoft.Data.Sqlite;

namespace CodexUsageCenter.Infrastructure.Persistence;

internal static class SqliteSchema
{
    private const int CurrentVersion = 3;

    private static readonly IReadOnlyDictionary<int, string> Migrations =
        new Dictionary<int, string>
        {
            [1] = """
                CREATE TABLE usage_events (
                    event_key                  TEXT    NOT NULL PRIMARY KEY,
                    session_id                 TEXT    NOT NULL,
                    parent_session_id          TEXT,
                    event_index                INTEGER NOT NULL CHECK(event_index > 0),
                    occurred_at_utc_ms          INTEGER NOT NULL,
                    model                      TEXT    NOT NULL,
                    raw_model                  TEXT    NOT NULL,
                    source_file_identity        TEXT    NOT NULL,
                    input_tokens                BLOB    NOT NULL CHECK(typeof(input_tokens) = 'blob' AND length(input_tokens) = 8),
                    cached_input_tokens         BLOB    NOT NULL CHECK(typeof(cached_input_tokens) = 'blob' AND length(cached_input_tokens) = 8),
                    cache_write_input_tokens    BLOB    NOT NULL CHECK(typeof(cache_write_input_tokens) = 'blob' AND length(cache_write_input_tokens) = 8),
                    output_tokens               BLOB    NOT NULL CHECK(typeof(output_tokens) = 'blob' AND length(output_tokens) = 8),
                    reasoning_output_tokens     BLOB    NOT NULL CHECK(typeof(reasoning_output_tokens) = 'blob' AND length(reasoning_output_tokens) = 8),
                    reasoning_available         INTEGER NOT NULL DEFAULT 0 CHECK(reasoning_available IN (0, 1)),
                    imported_at_utc_ms          INTEGER NOT NULL,
                    UNIQUE(session_id, event_index)
                ) STRICT;

                CREATE INDEX ix_usage_events_occurred
                    ON usage_events(occurred_at_utc_ms DESC);
                CREATE INDEX ix_usage_events_model_occurred
                    ON usage_events(model, occurred_at_utc_ms DESC);
                CREATE INDEX ix_usage_events_session_occurred
                    ON usage_events(session_id, occurred_at_utc_ms DESC);
                CREATE INDEX ix_usage_events_source
                    ON usage_events(source_file_identity);

                CREATE TABLE hourly_model_rollups (
                    bucket_utc_ms               INTEGER NOT NULL,
                    model                       TEXT    NOT NULL,
                    request_count               BLOB    NOT NULL CHECK(typeof(request_count) = 'blob' AND length(request_count) = 8),
                    input_tokens                BLOB    NOT NULL CHECK(typeof(input_tokens) = 'blob' AND length(input_tokens) = 8),
                    cached_input_tokens         BLOB    NOT NULL CHECK(typeof(cached_input_tokens) = 'blob' AND length(cached_input_tokens) = 8),
                    cache_write_input_tokens    BLOB    NOT NULL CHECK(typeof(cache_write_input_tokens) = 'blob' AND length(cache_write_input_tokens) = 8),
                    output_tokens               BLOB    NOT NULL CHECK(typeof(output_tokens) = 'blob' AND length(output_tokens) = 8),
                    reasoning_output_tokens     BLOB    NOT NULL CHECK(typeof(reasoning_output_tokens) = 'blob' AND length(reasoning_output_tokens) = 8),
                    updated_at_utc_ms            INTEGER NOT NULL,
                    PRIMARY KEY(bucket_utc_ms, model)
                ) STRICT;

                CREATE TABLE sync_files (
                    file_identity               TEXT    NOT NULL PRIMARY KEY,
                    source_path                 TEXT    NOT NULL,
                    rollout_id                  TEXT,
                    last_write_utc_ticks         INTEGER NOT NULL CHECK(last_write_utc_ticks >= 0),
                    file_length                 INTEGER NOT NULL CHECK(file_length >= 0),
                    byte_offset                 INTEGER NOT NULL CHECK(byte_offset >= 0),
                    last_event_index             INTEGER NOT NULL CHECK(last_event_index >= 0),
                    session_id                  TEXT,
                    parent_session_id           TEXT,
                    session_started_utc_ms       INTEGER,
                    current_model               TEXT    NOT NULL DEFAULT 'unknown',
                    raw_model                   TEXT    NOT NULL DEFAULT 'unknown',
                    cumulative_input_tokens      BLOB    NOT NULL CHECK(typeof(cumulative_input_tokens) = 'blob' AND length(cumulative_input_tokens) = 8),
                    cumulative_cached_tokens     BLOB    NOT NULL CHECK(typeof(cumulative_cached_tokens) = 'blob' AND length(cumulative_cached_tokens) = 8),
                    cumulative_cache_write_tokens BLOB   NOT NULL CHECK(typeof(cumulative_cache_write_tokens) = 'blob' AND length(cumulative_cache_write_tokens) = 8),
                    cumulative_output_tokens     BLOB    NOT NULL CHECK(typeof(cumulative_output_tokens) = 'blob' AND length(cumulative_output_tokens) = 8),
                    cumulative_reasoning_tokens  BLOB    NOT NULL CHECK(typeof(cumulative_reasoning_tokens) = 'blob' AND length(cumulative_reasoning_tokens) = 8),
                    replay_resolved              INTEGER NOT NULL DEFAULT 0 CHECK(replay_resolved IN (0, 1)),
                    status                       TEXT    NOT NULL DEFAULT 'ready',
                    error                        TEXT,
                    updated_at_utc_ms             INTEGER NOT NULL
                ) STRICT;

                CREATE INDEX ix_sync_files_rollout
                    ON sync_files(rollout_id, byte_offset DESC);

                CREATE TABLE model_pricing (
                    model                       TEXT NOT NULL PRIMARY KEY,
                    input_usd_per_million       TEXT NOT NULL,
                    cached_input_usd_per_million TEXT NOT NULL,
                    cache_write_usd_per_million TEXT NOT NULL,
                    output_usd_per_million      TEXT NOT NULL,
                    updated_at_utc_ms            INTEGER NOT NULL
                ) STRICT;

                CREATE TABLE exchange_rates (
                    currency                    TEXT NOT NULL PRIMARY KEY,
                    units_per_usd                TEXT NOT NULL,
                    source                      TEXT NOT NULL,
                    observed_at_utc_ms           INTEGER NOT NULL,
                    fetched_at_utc_ms            INTEGER NOT NULL
                ) STRICT;

                CREATE TABLE app_settings (
                    key                         TEXT NOT NULL PRIMARY KEY,
                    value                       TEXT NOT NULL,
                    updated_at_utc_ms            INTEGER NOT NULL
                ) STRICT;
                """,
            [2] = """
                ALTER TABLE sync_files
                    ADD COLUMN prefix_length INTEGER NOT NULL DEFAULT 0
                    CHECK(prefix_length >= 0 AND prefix_length <= 65536);

                ALTER TABLE sync_files
                    ADD COLUMN prefix_fingerprint BLOB
                    CHECK(prefix_fingerprint IS NULL OR
                          (typeof(prefix_fingerprint) = 'blob' AND
                           length(prefix_fingerprint) = 32));
                """,
            // Replay-prefix resolution scans the complete parent rollout, uses
            // only the first root session_meta, and defers until the parent
            // reaches the fork time.
            // Existing rows were produced with incompatible event indexes, so
            // a one-time rebuild is required instead of mixing both schemes.
            [3] = """
                DELETE FROM hourly_model_rollups;
                DELETE FROM usage_events;
                DELETE FROM sync_files;
                """,
        };

    public static async Task InitializeAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using (var pragmas = connection.CreateCommand())
        {
            pragmas.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA temp_store = MEMORY;
                PRAGMA wal_autocheckpoint = 1000;
                """;
            await pragmas.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var createVersionTable = connection.CreateCommand())
        {
            createVersionTable.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version          INTEGER NOT NULL PRIMARY KEY,
                    applied_at_utc_ms INTEGER NOT NULL
                ) STRICT;
                """;
            await createVersionTable.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var version = await GetVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        if (version > CurrentVersion)
        {
            throw new InvalidOperationException(
                $"Database schema version {version} is newer than supported version {CurrentVersion}.");
        }

        for (var next = version + 1; next <= CurrentVersion; next++)
        {
            await using var transaction =
                await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await using var migration = connection.CreateCommand();
                migration.Transaction = (SqliteTransaction)transaction;
                migration.CommandText = Migrations[next];
                await migration.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await using var markApplied = connection.CreateCommand();
                markApplied.Transaction = (SqliteTransaction)transaction;
                markApplied.CommandText = """
                    INSERT INTO schema_migrations(version, applied_at_utc_ms)
                    VALUES ($version, $now);
                    """;
                markApplied.Parameters.AddWithValue("$version", next);
                markApplied.Parameters.AddWithValue(
                    "$now",
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                await markApplied.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
    }

    private static async Task<int> GetVersionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
    }
}
