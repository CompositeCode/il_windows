using System.Text;
using System.Text.Json;
using InterlinedList.Core.Json;
using Microsoft.Data.Sqlite;

namespace InterlinedList.Data;

/// <summary>One cached value with its bookkeeping.</summary>
public sealed record CacheEntry<T>(string Kind, string Key, T Value, string? ETag, DateTimeOffset UpdatedAt);

/// <summary>Limits for <see cref="AccountCache.EvictAsync"/>.</summary>
public sealed record CacheEvictionPolicy
{
    /// <summary>Entries not written for longer than this are removed. Null keeps entries of any age.</summary>
    public TimeSpan? MaxAge { get; init; } = TimeSpan.FromDays(30);

    /// <summary>When the cached JSON totals more than this, least recently used entries go first. Null means no cap.</summary>
    public long? MaxBytes { get; init; } = 200L * 1024 * 1024;

    /// <summary>Kinds never evicted automatically (drafts are the person's work).</summary>
    public IReadOnlySet<string> ProtectedKinds { get; init; } = new HashSet<string>(StringComparer.Ordinal) { CacheKinds.Draft };

    public static CacheEvictionPolicy Default { get; } = new();
}

/// <summary>
/// The per-account local cache (spec §5.6): a SQLite database in WAL mode at
/// <c>{baseDirectory}\{accountId}\cache.db</c> holding typed JSON entries and the offline
/// <see cref="Outbox"/>.
/// </summary>
public sealed class AccountCache : IDisposable
{
    public const string FileName = "cache.db";

    private readonly string _connectionString;
    private readonly TimeProvider _time;
    private bool _disposed;

    /// <param name="accountId">The account's id; one database per account.</param>
    /// <param name="baseDirectory">Folder holding every account's folder. Defaults to <see cref="DefaultBaseDirectory"/>.</param>
    /// <param name="time">Clock for timestamps and eviction (tests pass a fake).</param>
    public AccountCache(string accountId, string? baseDirectory = null, TimeProvider? time = null)
    {
        AccountId = ValidateAccountId(accountId);
        _time = time ?? TimeProvider.System;
        Directory = Path.Combine(baseDirectory ?? DefaultBaseDirectory, AccountId);
        System.IO.Directory.CreateDirectory(Directory);
        DatabasePath = Path.Combine(Directory, FileName);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 30,
        }.ToString();

        using (var connection = new SqliteConnection(_connectionString))
        {
            connection.Open();
            Execute(connection, "PRAGMA journal_mode=WAL;");
            Migrations.Apply(connection);
        }
        Outbox = new Outbox(this);
    }

    /// <summary><c>%LOCALAPPDATA%\InterlinedList\accounts</c>.</summary>
    public static string DefaultBaseDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InterlinedList", "accounts");

    public string AccountId { get; }

    /// <summary>This account's folder.</summary>
    public string Directory { get; }

    public string DatabasePath { get; }

    public Outbox Outbox { get; }

    internal TimeProvider Time => _time;

    /// <summary>The schema version the database is at.</summary>
    public int SchemaVersion
    {
        get
        {
            using var connection = Open();
            return Convert.ToInt32(Scalar(connection, "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;"));
        }
    }

    // ── Typed key-value cache ──

    public async Task<T?> GetAsync<T>(string kind, string key, CancellationToken ct = default) =>
        (await GetEntryAsync<T>(kind, key, ct).ConfigureAwait(false)) is { } e ? e.Value : default;

    public Task<CacheEntry<T>?> GetEntryAsync<T>(string kind, string key, CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = Open();
        using var select = Command(connection, "SELECT json, etag, updated_at FROM cache_entries WHERE kind = $kind AND key = $key;",
            ("$kind", kind), ("$key", key));
        using var reader = select.ExecuteReader();
        if (!reader.Read()) return null;
        var json = reader.GetString(0);
        var etag = reader.IsDBNull(1) ? null : reader.GetString(1);
        var updated = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2));
        reader.Close();

        T? value;
        try { value = IlJson.Deserialize<T>(json); }
        catch (JsonException)
        {
            // Written by an older build with a different shape: treat as a miss.
            Execute(connection, "DELETE FROM cache_entries WHERE kind = $kind AND key = $key;", ("$kind", kind), ("$key", key));
            return null;
        }
        if (value is null) return null;
        Execute(connection, "UPDATE cache_entries SET accessed_at = $now WHERE kind = $kind AND key = $key;",
            ("$now", NowMs()), ("$kind", kind), ("$key", key));
        return new CacheEntry<T>(kind, key, value, etag, updated);
    }, ct);

    public Task SetAsync<T>(string kind, string key, T value, string? etag = null, CancellationToken ct = default) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(value);
        var json = JsonSerializer.Serialize(value, value.GetType(), IlJson.Options);
        var now = NowMs();
        using var connection = Open();
        Execute(connection, """
            INSERT INTO cache_entries (kind, key, json, etag, size, updated_at, accessed_at)
            VALUES ($kind, $key, $json, $etag, $size, $now, $now)
            ON CONFLICT (kind, key) DO UPDATE SET json = excluded.json, etag = excluded.etag, size = excluded.size,
                updated_at = excluded.updated_at, accessed_at = excluded.accessed_at;
            """,
            ("$kind", kind), ("$key", key), ("$json", json), ("$etag", etag), ("$size", (long)Encoding.UTF8.GetByteCount(json)), ("$now", now));
    }, ct);

    public Task<bool> RemoveAsync(string kind, string key, CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = Open();
        return Execute(connection, "DELETE FROM cache_entries WHERE kind = $kind AND key = $key;", ("$kind", kind), ("$key", key)) > 0;
    }, ct);

    /// <summary>Removes every entry of a kind (for example all timeline pages after a sign-out of a tab).</summary>
    public Task<int> RemoveKindAsync(string kind, CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = Open();
        return Execute(connection, "DELETE FROM cache_entries WHERE kind = $kind;", ("$kind", kind));
    }, ct);

    /// <summary>Every entry of a kind, most recently written first. Entries that no longer parse are skipped.</summary>
    public Task<IReadOnlyList<CacheEntry<T>>> ListAsync<T>(string kind, CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = Open();
        using var select = Command(connection,
            "SELECT key, json, etag, updated_at FROM cache_entries WHERE kind = $kind ORDER BY updated_at DESC, key;", ("$kind", kind));
        using var reader = select.ExecuteReader();
        var result = new List<CacheEntry<T>>();
        while (reader.Read())
        {
            T? value;
            try { value = IlJson.Deserialize<T>(reader.GetString(1)); }
            catch (JsonException) { continue; }
            if (value is null) continue;
            result.Add(new CacheEntry<T>(kind, reader.GetString(0), value, reader.IsDBNull(2) ? null : reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3))));
        }
        return (IReadOnlyList<CacheEntry<T>>)result;
    }, ct);

    /// <summary>Total size of the cached JSON in bytes.</summary>
    public Task<long> SizeAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = Open();
        return Convert.ToInt64(Scalar(connection, "SELECT COALESCE(SUM(size), 0) FROM cache_entries;"));
    }, ct);

    /// <summary>Drops entries older than <see cref="CacheEvictionPolicy.MaxAge"/>, then least recently used ones over <see cref="CacheEvictionPolicy.MaxBytes"/>.</summary>
    /// <returns>How many entries were removed.</returns>
    public Task<int> EvictAsync(CacheEvictionPolicy? policy = null, CancellationToken ct = default) => Task.Run(() =>
    {
        policy ??= CacheEvictionPolicy.Default;
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var protectedKinds = policy.ProtectedKinds.ToList();
        var notProtected = protectedKinds.Count == 0
            ? "1 = 1"
            : "kind NOT IN (" + string.Join(", ", protectedKinds.Select((_, i) => "$p" + i)) + ")";
        var protectedParams = protectedKinds.Select((k, i) => ("$p" + i, (object?)k)).ToArray();
        var removed = 0;

        if (policy.MaxAge is { } maxAge)
        {
            var cutoff = NowMs() - (long)maxAge.TotalMilliseconds;
            removed += Execute(connection, tx, $"DELETE FROM cache_entries WHERE updated_at < $cutoff AND {notProtected};",
                [("$cutoff", cutoff), .. protectedParams]);
        }

        if (policy.MaxBytes is { } maxBytes)
        {
            var total = Convert.ToInt64(Scalar(connection, tx, "SELECT COALESCE(SUM(size), 0) FROM cache_entries;"));
            if (total > maxBytes)
            {
                var victims = new List<(string Kind, string Key)>();
                using (var select = Command(connection, tx,
                    $"SELECT kind, key, size FROM cache_entries WHERE {notProtected} ORDER BY accessed_at ASC, updated_at ASC;", protectedParams))
                using (var reader = select.ExecuteReader())
                {
                    while (total > maxBytes && reader.Read())
                    {
                        victims.Add((reader.GetString(0), reader.GetString(1)));
                        total -= reader.GetInt64(2);
                    }
                }
                foreach (var (kind, key) in victims)
                    removed += Execute(connection, tx, "DELETE FROM cache_entries WHERE kind = $kind AND key = $key;", [("$kind", kind), ("$key", key)]);
            }
        }

        tx.Commit();
        return removed;
    }, ct);

    /// <summary>
    /// "Clear local cache" (Settings → App): removes every cached entry and, unless
    /// <paramref name="keepOutbox"/> is set, every queued offline write.
    /// </summary>
    public void ClearAll(bool keepOutbox = false)
    {
        using var connection = Open();
        using (var tx = connection.BeginTransaction())
        {
            Execute(connection, tx, "DELETE FROM cache_entries;", []);
            if (!keepOutbox) Execute(connection, tx, "DELETE FROM outbox;", []);
            tx.Commit();
        }
        Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
        Execute(connection, "VACUUM;");
        if (!keepOutbox) Outbox.RaiseChanged();
    }

    public Task ClearAllAsync(bool keepOutbox = false, CancellationToken ct = default) => Task.Run(() => ClearAll(keepOutbox), ct);

    /// <summary>Deletes an account's whole cache folder (sign-out with "remove local data").</summary>
    public static void DeleteAccount(string accountId, string? baseDirectory = null)
    {
        var dir = Path.Combine(baseDirectory ?? DefaultBaseDirectory, ValidateAccountId(accountId));
        SqliteConnection.ClearAllPools();
        if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, recursive: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Release pooled handles so the files can be deleted or reopened by another instance.
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    // ── Plumbing shared with Outbox ──

    internal SqliteConnection Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    internal long NowMs() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    internal static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters) =>
        Command(connection, null, sql, parameters);

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    internal static int Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, null, sql, parameters);
        return command.ExecuteNonQuery();
    }

    internal static int Execute(SqliteConnection connection, SqliteTransaction? tx, string sql, (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, tx, sql, parameters);
        return command.ExecuteNonQuery();
    }

    internal static object? Scalar(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, null, sql, parameters);
        return command.ExecuteScalar();
    }

    internal static object? Scalar(SqliteConnection connection, SqliteTransaction? tx, string sql)
    {
        using var command = Command(connection, tx, sql);
        return command.ExecuteScalar();
    }

    private static string ValidateAccountId(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId) || accountId is "." or ".." ||
            accountId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || accountId.Contains('/') || accountId.Contains('\\'))
            throw new ArgumentException("Not a valid account id for a cache folder.", nameof(accountId));
        return accountId;
    }
}
