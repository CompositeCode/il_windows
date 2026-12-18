using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace InterlinedList.Data.Tests;

public sealed class AccountCacheTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Dispose();

    private AccountCache Open(string account = "u_ada") => new(account, _dir.Path, _time);

    public sealed record TimelinePage(string Tab, List<string> MessageIds, string? NextCursor);

    [Fact]
    public void Creates_a_per_account_database_in_wal_mode()
    {
        using var cache = Open();
        Assert.Equal(Path.Combine(_dir.Path, "u_ada", "cache.db"), cache.DatabasePath);
        Assert.True(File.Exists(cache.DatabasePath));

        using var connection = new SqliteConnection($"Data Source={cache.DatabasePath}");
        connection.Open();
        using var mode = connection.CreateCommand();
        mode.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", (string)mode.ExecuteScalar()!);
    }

    [Fact]
    public void Default_location_is_under_local_app_data()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InterlinedList", "accounts");
        Assert.Equal(expected, AccountCache.DefaultBaseDirectory);
    }

    [Fact]
    public void Records_migrations_and_reopens_without_reapplying()
    {
        using (var cache = Open()) Assert.Equal(1, cache.SchemaVersion);
        using (var again = Open()) Assert.Equal(1, again.SchemaVersion);

        using var connection = new SqliteConnection($"Data Source={Path.Combine(_dir.Path, "u_ada", "cache.db")};Pooling=False");
        connection.Open();
        using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM schema_migrations;";
        Assert.Equal(1L, (long)count.ExecuteScalar()!);
    }

    [Fact]
    public void Refuses_a_database_from_a_newer_build()
    {
        using (Open()) { }
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_dir.Path, "u_ada", "cache.db")};Pooling=False"))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO schema_migrations (version, applied_at) VALUES (99, 'later');";
            insert.ExecuteNonQuery();
        }
        var e = Assert.Throws<InvalidOperationException>(() => Open());
        Assert.Contains("newer version", e.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void Rejects_account_ids_that_arent_folder_names(string id)
    {
        Assert.Throws<ArgumentException>(() => new AccountCache(id, _dir.Path));
    }

    [Fact]
    public async Task Round_trips_typed_values_with_etags()
    {
        using var cache = Open();
        var page = new TimelinePage("home", ["m_1", "m_2"], "c_2");
        await cache.SetAsync(CacheKinds.TimelinePage, "home:first", page, etag: "W/\"3\"", ct: TestContext.Current.CancellationToken);

        var read = await cache.GetAsync<TimelinePage>(CacheKinds.TimelinePage, "home:first", TestContext.Current.CancellationToken);
        Assert.NotNull(read);
        Assert.Equal("home", read.Tab);
        Assert.Equal(["m_1", "m_2"], read.MessageIds);
        Assert.Equal("c_2", read.NextCursor);

        var entry = await cache.GetEntryAsync<TimelinePage>(CacheKinds.TimelinePage, "home:first", TestContext.Current.CancellationToken);
        Assert.Equal("W/\"3\"", entry!.ETag);
        Assert.Equal(_time.GetUtcNow(), entry.UpdatedAt);
    }

    [Fact]
    public async Task Stores_json_in_snake_case()
    {
        using var cache = Open();
        await cache.SetAsync(CacheKinds.TimelinePage, "k", new TimelinePage("home", [], "c"), ct: TestContext.Current.CancellationToken);

        using var connection = new SqliteConnection($"Data Source={cache.DatabasePath}");
        connection.Open();
        using var select = connection.CreateCommand();
        select.CommandText = "SELECT json FROM cache_entries;";
        Assert.Equal("{\"tab\":\"home\",\"message_ids\":[],\"next_cursor\":\"c\"}", (string)select.ExecuteScalar()!);
    }

    [Fact]
    public async Task Missing_and_unreadable_entries_are_misses()
    {
        using var cache = Open();
        var ct = TestContext.Current.CancellationToken;
        Assert.Null(await cache.GetAsync<TimelinePage>(CacheKinds.TimelinePage, "nope", ct));

        await cache.SetAsync(CacheKinds.Profile, "me", "just a string", ct: ct);
        Assert.Null(await cache.GetAsync<TimelinePage>(CacheKinds.Profile, "me", ct));
        // The unreadable entry was dropped.
        Assert.Null(await cache.GetAsync<string>(CacheKinds.Profile, "me", ct));
    }

    [Fact]
    public async Task Overwrites_and_removes()
    {
        using var cache = Open();
        var ct = TestContext.Current.CancellationToken;
        await cache.SetAsync(CacheKinds.Draft, "d_1", new { content = "one" }, ct: ct);
        await cache.SetAsync(CacheKinds.Draft, "d_1", new { content = "two" }, ct: ct);
        Assert.Equal("two", (await cache.GetAsync<Dictionary<string, string>>(CacheKinds.Draft, "d_1", ct))!["content"]);

        Assert.True(await cache.RemoveAsync(CacheKinds.Draft, "d_1", ct));
        Assert.False(await cache.RemoveAsync(CacheKinds.Draft, "d_1", ct));
        Assert.Null(await cache.GetAsync<Dictionary<string, string>>(CacheKinds.Draft, "d_1", ct));
    }

    [Fact]
    public async Task Lists_a_kind_newest_first_and_keeps_kinds_apart()
    {
        using var cache = Open();
        var ct = TestContext.Current.CancellationToken;
        await cache.SetAsync(CacheKinds.DocumentMarkdown, "doc_a", "# A", ct: ct);
        _time.Advance(TimeSpan.FromMinutes(1));
        await cache.SetAsync(CacheKinds.DocumentMarkdown, "doc_b", "# B", ct: ct);
        await cache.SetAsync(CacheKinds.Notifications, "page", "other", ct: ct);

        var docs = await cache.ListAsync<string>(CacheKinds.DocumentMarkdown, ct);
        Assert.Equal(["doc_b", "doc_a"], docs.Select(d => d.Key));
        Assert.Equal(["# B", "# A"], docs.Select(d => d.Value));

        Assert.Equal(2, await cache.RemoveKindAsync(CacheKinds.DocumentMarkdown, ct));
        Assert.Empty(await cache.ListAsync<string>(CacheKinds.DocumentMarkdown, ct));
        Assert.Single(await cache.ListAsync<string>(CacheKinds.Notifications, ct));
    }

    [Fact]
    public async Task Survives_a_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var cache = Open())
        {
            await cache.SetAsync(CacheKinds.DocumentTree, "tree", new[] { "f_1", "doc_1" }, ct: ct);
            await cache.Outbox.EnqueueAsync(new OutboxRequest("PATCH", "/v1/drafts/d_1", new { content = "hi" }), ct);
        }
        using (var reopened = Open())
        {
            Assert.Equal(["f_1", "doc_1"], (await reopened.GetAsync<string[]>(CacheKinds.DocumentTree, "tree", ct))!);
            Assert.Equal(1, await reopened.Outbox.CountAsync(ct: ct));
        }
    }

    [Fact]
    public async Task Accounts_are_isolated()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ada = Open("u_ada");
        using var grace = Open("u_grace");
        await ada.SetAsync(CacheKinds.Profile, "me", "ada", ct: ct);
        await ada.Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/messages", new { content = "x" }), ct);

        Assert.Null(await grace.GetAsync<string>(CacheKinds.Profile, "me", ct));
        Assert.Equal(0, await grace.Outbox.CountAsync(ct: ct));
        Assert.NotEqual(ada.DatabasePath, grace.DatabasePath);
    }

    [Fact]
    public async Task Evicts_old_entries_but_keeps_drafts()
    {
        using var cache = Open();
        var ct = TestContext.Current.CancellationToken;
        await cache.SetAsync(CacheKinds.TimelinePage, "old", "x", ct: ct);
        await cache.SetAsync(CacheKinds.Draft, "d_old", "keep me", ct: ct);
        _time.Advance(TimeSpan.FromDays(10));
        await cache.SetAsync(CacheKinds.TimelinePage, "new", "y", ct: ct);

        var removed = await cache.EvictAsync(new CacheEvictionPolicy { MaxAge = TimeSpan.FromDays(7), MaxBytes = null }, ct);

        Assert.Equal(1, removed);
        Assert.Null(await cache.GetAsync<string>(CacheKinds.TimelinePage, "old", ct));
        Assert.Equal("y", await cache.GetAsync<string>(CacheKinds.TimelinePage, "new", ct));
        Assert.Equal("keep me", await cache.GetAsync<string>(CacheKinds.Draft, "d_old", ct));
    }

    [Fact]
    public async Task Evicts_least_recently_used_entries_over_the_size_cap()
    {
        using var cache = Open();
        var ct = TestContext.Current.CancellationToken;
        var big = new string('x', 1000);
        await cache.SetAsync(CacheKinds.ListRows, "a", big, ct: ct);
        _time.Advance(TimeSpan.FromSeconds(1));
        await cache.SetAsync(CacheKinds.ListRows, "b", big, ct: ct);
        _time.Advance(TimeSpan.FromSeconds(1));
        await cache.SetAsync(CacheKinds.ListRows, "c", big, ct: ct);
        _time.Advance(TimeSpan.FromSeconds(1));
        await cache.GetAsync<string>(CacheKinds.ListRows, "a", ct); // "a" is now the most recently used

        Assert.True(await cache.SizeAsync(ct) > 3000);
        var removed = await cache.EvictAsync(new CacheEvictionPolicy { MaxAge = null, MaxBytes = 2100 }, ct);

        Assert.Equal(1, removed);
        Assert.Null(await cache.GetAsync<string>(CacheKinds.ListRows, "b", ct));
        Assert.NotNull(await cache.GetAsync<string>(CacheKinds.ListRows, "a", ct));
        Assert.NotNull(await cache.GetAsync<string>(CacheKinds.ListRows, "c", ct));
    }

    [Fact]
    public async Task Clear_all_removes_entries_and_the_outbox()
    {
        using var cache = Open();
        var ct = TestContext.Current.CancellationToken;
        await cache.SetAsync(CacheKinds.Profile, "me", "ada", ct: ct);
        await cache.Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/messages", new { content = "x" }), ct);
        var changed = 0;
        cache.Outbox.Changed += (_, _) => changed++;

        cache.ClearAll();

        Assert.Null(await cache.GetAsync<string>(CacheKinds.Profile, "me", ct));
        Assert.Equal(0, await cache.Outbox.CountAsync(ct: ct));
        Assert.Equal(0, await cache.SizeAsync(ct));
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Clear_all_can_keep_queued_writes()
    {
        using var cache = Open();
        var ct = TestContext.Current.CancellationToken;
        await cache.SetAsync(CacheKinds.Profile, "me", "ada", ct: ct);
        await cache.Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/messages", new { content = "x" }), ct);

        await cache.ClearAllAsync(keepOutbox: true, ct);

        Assert.Null(await cache.GetAsync<string>(CacheKinds.Profile, "me", ct));
        Assert.Equal(1, await cache.Outbox.CountAsync(ct: ct));
    }

    [Fact]
    public async Task Delete_account_removes_its_folder()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var cache = Open()) await cache.SetAsync(CacheKinds.Profile, "me", "ada", ct: ct);
        using (Open("u_grace")) { }

        AccountCache.DeleteAccount("u_ada", _dir.Path);

        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "u_ada")));
        Assert.True(Directory.Exists(Path.Combine(_dir.Path, "u_grace")));
    }

    [Fact]
    public void Disposed_cache_refuses_work()
    {
        var cache = Open();
        cache.Dispose();
        Assert.Throws<ObjectDisposedException>(() => cache.ClearAll());
    }
}
