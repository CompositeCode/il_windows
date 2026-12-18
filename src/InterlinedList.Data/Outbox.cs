using System.Text.Json;
using System.Text.RegularExpressions;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Json;
using Microsoft.Data.Sqlite;

namespace InterlinedList.Data;

public enum OutboxStatus
{
    /// <summary>Waiting to be sent (or retried after a transient failure).</summary>
    Pending,
    /// <summary>The server refused it; it blocks the queue until retried or discarded.</summary>
    Failed,
}

/// <summary>A write to queue while offline.</summary>
/// <param name="Method">HTTP method (<c>POST</c>, <c>PATCH</c>, <c>PUT</c>, <c>DELETE</c>).</param>
/// <param name="Path">Request path including <c>/v1</c>, and any query.</param>
/// <param name="Body">Request body: a JSON string, a <see cref="JsonElement"/>, or an object serialised with the API's settings.</param>
/// <param name="IdempotencyKey">The action's key, reused on every replay. One is generated when omitted.</param>
/// <param name="IfMatch">The <c>If-Match</c> value the edit was based on.</param>
/// <param name="Label">Short description for the UI ("Edit row in Reading list").</param>
public sealed record OutboxRequest(
    string Method,
    string Path,
    object? Body = null,
    string? IdempotencyKey = null,
    string? IfMatch = null,
    string? Label = null);

/// <summary>A queued write.</summary>
public sealed record OutboxOperation(
    long Id,
    string Method,
    string Path,
    string? Body,
    string IdempotencyKey,
    string? IfMatch,
    string? Label,
    DateTimeOffset CreatedAt,
    int Attempts,
    OutboxStatus Status,
    string? LastError,
    DateTimeOffset? LastAttemptAt);

/// <summary>
/// Writes made offline (draft edits, row edits, comments), kept in SQLite with their idempotency
/// keys and <c>If-Match</c> values and replayed in order (spec §5.6). Survives restarts.
/// </summary>
public sealed partial class Outbox
{
    private readonly AccountCache _cache;

    internal Outbox(AccountCache cache) => _cache = cache;

    /// <summary>Raised after the queue changes (enqueue, done, failed, retry, discard, clear).</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// True for writes that replace a document's content. Offline document edits are Yjs updates
    /// held by the editor; replaying a Markdown write could silently replace text others typed.
    /// </summary>
    public static bool IsDocumentContentWrite(string method, string path)
    {
        if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) return false;
        var q = path.IndexOf('?');
        return DocumentContentPath().IsMatch(q >= 0 ? path[..q] : path);
    }

    public Task<OutboxOperation> EnqueueAsync(OutboxRequest request, CancellationToken ct = default) => Task.Run(() =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Method);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Path);
        var method = request.Method.ToUpperInvariant();
        if (method == "GET") throw new ArgumentException("Only writes are queued.", nameof(request));
        if (IsDocumentContentWrite(method, request.Path))
            throw new InvalidOperationException("Document content isn't queued offline; the editor keeps Yjs updates instead.");

        var body = request.Body switch
        {
            null => null,
            string s => s,
            JsonElement e => e.GetRawText(),
            var o => JsonSerializer.Serialize(o, o.GetType(), IlJson.Options),
        };
        var key = request.IdempotencyKey ?? IdempotencyKey.New();
        var now = _cache.NowMs();

        long id;
        using (var connection = _cache.Open())
        {
            id = Convert.ToInt64(AccountCache.Scalar(connection, """
                INSERT INTO outbox (method, path, body, idempotency_key, if_match, label, created_at)
                VALUES ($method, $path, $body, $key, $ifMatch, $label, $now)
                RETURNING id;
                """,
                ("$method", method), ("$path", request.Path), ("$body", body), ("$key", key),
                ("$ifMatch", request.IfMatch), ("$label", request.Label), ("$now", now)));
        }
        RaiseChanged();
        return new OutboxOperation(id, method, request.Path, body, key, request.IfMatch, request.Label,
            DateTimeOffset.FromUnixTimeMilliseconds(now), 0, OutboxStatus.Pending, null, null);
    }, ct);

    /// <summary>The operation at the head of the queue (pending or failed), or null when empty.</summary>
    public Task<OutboxOperation?> PeekAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = _cache.Open();
        return Read(connection, "SELECT * FROM outbox ORDER BY id LIMIT 1;").FirstOrDefault();
    }, ct);

    /// <summary>Every queued operation in replay order.</summary>
    public Task<IReadOnlyList<OutboxOperation>> ListAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = _cache.Open();
        return (IReadOnlyList<OutboxOperation>)Read(connection, "SELECT * FROM outbox ORDER BY id;");
    }, ct);

    public Task<OutboxOperation?> GetAsync(long id, CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = _cache.Open();
        return Read(connection, "SELECT * FROM outbox WHERE id = $id;", ("$id", id)).FirstOrDefault();
    }, ct);

    public Task<int> CountAsync(OutboxStatus? status = null, CancellationToken ct = default) => Task.Run(() =>
    {
        using var connection = _cache.Open();
        return status is null
            ? Convert.ToInt32(AccountCache.Scalar(connection, "SELECT COUNT(*) FROM outbox;"))
            : Convert.ToInt32(AccountCache.Scalar(connection, "SELECT COUNT(*) FROM outbox WHERE status = $s;", ("$s", StatusText(status.Value))));
    }, ct);

    /// <summary>The server accepted it: remove it from the queue.</summary>
    public Task MarkDoneAsync(long id, CancellationToken ct = default) => Change(
        "DELETE FROM outbox WHERE id = $id;", ct, ("$id", id));

    /// <summary>The server refused it for good; it stays at the head until retried or discarded.</summary>
    public Task MarkFailedAsync(long id, string error, CancellationToken ct = default) => Change(
        "UPDATE outbox SET status = 'failed', last_error = $error, attempts = attempts + 1, last_attempt_at = $now WHERE id = $id;",
        ct, ("$id", id), ("$error", error), ("$now", _cache.NowMs()));

    /// <summary>A transient failure (offline, 5xx, rate limited): count the attempt and keep it pending.</summary>
    public Task RecordAttemptAsync(long id, string? error, CancellationToken ct = default) => Change(
        "UPDATE outbox SET attempts = attempts + 1, last_error = $error, last_attempt_at = $now WHERE id = $id;",
        ct, ("$id", id), ("$error", error), ("$now", _cache.NowMs()));

    /// <summary>Puts a failed operation back in the queue (for example after the person resolved a conflict).</summary>
    public Task RetryAsync(long id, string? ifMatch = null, CancellationToken ct = default) => ifMatch is null
        ? Change("UPDATE outbox SET status = 'pending', last_error = NULL WHERE id = $id;", ct, ("$id", id))
        : Change("UPDATE outbox SET status = 'pending', last_error = NULL, if_match = $ifMatch WHERE id = $id;", ct, ("$id", id), ("$ifMatch", ifMatch));

    /// <summary>Drops an operation without sending it.</summary>
    public Task DiscardAsync(long id, CancellationToken ct = default) => Change(
        "DELETE FROM outbox WHERE id = $id;", ct, ("$id", id));

    public Task ClearAsync(CancellationToken ct = default) => Change("DELETE FROM outbox;", ct);

    internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private Task Change(string sql, CancellationToken ct, params (string Name, object? Value)[] parameters) => Task.Run(() =>
    {
        int changed;
        using (var connection = _cache.Open()) changed = AccountCache.Execute(connection, sql, parameters);
        if (changed > 0) RaiseChanged();
    }, ct);

    private static List<OutboxOperation> Read(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = AccountCache.Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var result = new List<OutboxOperation>();
        while (reader.Read())
        {
            string? Str(string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetString(reader.GetOrdinal(column));
            var lastAttempt = reader.IsDBNull(reader.GetOrdinal("last_attempt_at"))
                ? (DateTimeOffset?)null
                : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(reader.GetOrdinal("last_attempt_at")));
            result.Add(new OutboxOperation(
                reader.GetInt64(reader.GetOrdinal("id")),
                reader.GetString(reader.GetOrdinal("method")),
                reader.GetString(reader.GetOrdinal("path")),
                Str("body"),
                reader.GetString(reader.GetOrdinal("idempotency_key")),
                Str("if_match"),
                Str("label"),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(reader.GetOrdinal("created_at"))),
                reader.GetInt32(reader.GetOrdinal("attempts")),
                reader.GetString(reader.GetOrdinal("status")) == "failed" ? OutboxStatus.Failed : OutboxStatus.Pending,
                Str("last_error"),
                lastAttempt));
        }
        return result;
    }

    private static string StatusText(OutboxStatus status) => status == OutboxStatus.Failed ? "failed" : "pending";

    [GeneratedRegex(@"^/v1/documents/[^/]+/content/?$", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentContentPath();
}
