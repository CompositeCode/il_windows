using Microsoft.Data.Sqlite;

namespace InterlinedList.Data;

/// <summary>Forward-only schema migrations, recorded in <c>schema_migrations</c>.</summary>
internal static class Migrations
{
    /// <summary>Every migration in order. Append new ones; never edit an applied one.</summary>
    public static readonly IReadOnlyList<(int Version, string Sql)> All =
    [
        (1, """
            CREATE TABLE cache_entries (
                kind        TEXT    NOT NULL,
                key         TEXT    NOT NULL,
                json        TEXT    NOT NULL,
                etag        TEXT,
                size        INTEGER NOT NULL,
                updated_at  INTEGER NOT NULL,
                accessed_at INTEGER NOT NULL,
                PRIMARY KEY (kind, key)
            ) WITHOUT ROWID;
            CREATE INDEX ix_cache_entries_updated ON cache_entries (updated_at);
            CREATE INDEX ix_cache_entries_accessed ON cache_entries (accessed_at);

            CREATE TABLE outbox (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                method          TEXT    NOT NULL,
                path            TEXT    NOT NULL,
                body            TEXT,
                idempotency_key TEXT    NOT NULL,
                if_match        TEXT,
                label           TEXT,
                created_at      INTEGER NOT NULL,
                attempts        INTEGER NOT NULL DEFAULT 0,
                status          TEXT    NOT NULL DEFAULT 'pending',
                last_error      TEXT,
                last_attempt_at INTEGER
            );
            CREATE INDEX ix_outbox_status ON outbox (status, id);
            """),
    ];

    public static int Latest => All[^1].Version;

    public static void Apply(SqliteConnection connection)
    {
        using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL);";
            create.ExecuteNonQuery();
        }

        int current;
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
            current = Convert.ToInt32(read.ExecuteScalar());
        }
        if (current > Latest)
            throw new InvalidOperationException(
                $"The local cache was created by a newer version of InterlinedList (schema {current}, this build knows {Latest}).");

        foreach (var (version, sql) in All.Where(m => m.Version > current))
        {
            using var tx = connection.BeginTransaction();
            using (var apply = connection.CreateCommand())
            {
                apply.Transaction = tx;
                apply.CommandText = sql;
                apply.ExecuteNonQuery();
            }
            using (var record = connection.CreateCommand())
            {
                record.Transaction = tx;
                record.CommandText = "INSERT INTO schema_migrations (version, applied_at) VALUES ($v, $at);";
                record.Parameters.AddWithValue("$v", version);
                record.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
                record.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
