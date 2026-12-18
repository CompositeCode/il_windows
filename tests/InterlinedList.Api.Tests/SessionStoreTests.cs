using InterlinedList.Api.Auth;
using InterlinedList.Core.Abstractions;

namespace InterlinedList.Api.Tests;

public sealed class SessionStoreTests
{
    private readonly InMemorySecureStore _secrets = new();
    private readonly SessionStore _store;
    private readonly List<AccountSession?> _changes = new();
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public SessionStoreTests()
    {
        _store = new SessionStore(_secrets);
        _store.ActiveChanged += (_, s) => _changes.Add(s);
    }

    private static AccountSession Session(string id, int minute = 0) =>
        new(id, "h" + id, "Name " + id, "ilt_" + id, "ilr_" + id, T0.AddDays(30), T0.AddMinutes(minute));

    [Fact]
    public void Starts_empty()
    {
        Assert.Null(_store.Active);
        Assert.Empty(_store.Accounts);
        Assert.Null(_store.Get("u_1"));
    }

    [Fact]
    public void Save_stores_the_pair_under_the_account_key_and_activates_it()
    {
        var s = Session("u_1");
        _store.Save(s);

        Assert.Equal(s, _store.Active);
        Assert.Equal(s, _store.Get("u_1"));
        Assert.Contains("InterlinedList:u_1", _secrets.Keys("InterlinedList:"));
        Assert.Equal("u_1", _secrets.Read("InterlinedList-active"));
        Assert.Equal([s], _changes);
    }

    [Fact]
    public void Save_without_activating_keeps_the_current_account()
    {
        _store.Save(Session("u_1"));
        _store.Save(Session("u_2"), activate: false);
        Assert.Equal("u_1", _store.Active!.AccountId);
        Assert.Single(_changes);
    }

    [Fact]
    public void Lists_accounts_in_sign_in_order()
    {
        _store.Save(Session("u_b", 2));
        _store.Save(Session("u_a", 1));
        _store.Save(Session("u_c", 3));
        Assert.Equal(["u_a", "u_b", "u_c"], _store.Accounts.Select(a => a.AccountId));
    }

    [Fact]
    public void Allows_at_most_five_accounts()
    {
        for (var i = 1; i <= SessionStore.MaxAccounts; i++) _store.Save(Session("u_" + i, i));

        var e = Assert.Throws<InvalidOperationException>(() => _store.Save(Session("u_6")));
        Assert.Contains("5 accounts", e.Message);
        Assert.Equal(5, _store.Accounts.Count);

        // Signing in again to an existing account is still fine.
        _store.Save(Session("u_3") with { AccessToken = "ilt_again" });
        Assert.Equal("ilt_again", _store.Get("u_3")!.AccessToken);
    }

    [Fact]
    public void Update_tokens_replaces_the_pair_without_changing_the_active_account()
    {
        _store.Save(Session("u_1"));
        _store.Save(Session("u_2"));
        _changes.Clear();

        _store.UpdateTokens("u_1", "ilt_x", "ilr_x", T0.AddDays(60));

        var updated = _store.Get("u_1")!;
        Assert.Equal(("ilt_x", "ilr_x", T0.AddDays(60)), (updated.AccessToken, updated.RefreshToken, updated.ExpiresAt));
        Assert.Equal("hu_1", updated.Handle);
        Assert.Equal("u_2", _store.Active!.AccountId);
        Assert.Empty(_changes);
        Assert.Throws<InvalidOperationException>(() => _store.UpdateTokens("u_404", "a", "b", T0));
    }

    [Fact]
    public void Activate_switches_accounts()
    {
        _store.Save(Session("u_1"));
        _store.Save(Session("u_2"));
        _changes.Clear();

        _store.Activate("u_1");

        Assert.Equal("u_1", _store.Active!.AccountId);
        Assert.Equal("u_1", Assert.Single(_changes)!.AccountId);
        Assert.Throws<InvalidOperationException>(() => _store.Activate("u_404"));
    }

    [Fact]
    public void Removing_the_active_account_activates_another()
    {
        _store.Save(Session("u_1", 1));
        _store.Save(Session("u_2", 2));
        _changes.Clear();

        _store.Remove("u_2");

        Assert.Equal("u_1", _store.Active!.AccountId);
        Assert.Equal("u_1", Assert.Single(_changes)!.AccountId);
        Assert.Null(_store.Get("u_2"));
    }

    [Fact]
    public void Removing_the_last_account_clears_the_active_account()
    {
        _store.Save(Session("u_1"));
        _changes.Clear();

        _store.Remove("u_1");

        Assert.Null(_store.Active);
        Assert.Null(_secrets.Read("InterlinedList-active"));
        Assert.Equal([null], _changes);
    }

    [Fact]
    public void Removing_another_account_leaves_the_active_one_alone()
    {
        _store.Save(Session("u_1"));
        _store.Save(Session("u_2"));
        _changes.Clear();

        _store.Remove("u_1");

        Assert.Equal("u_2", _store.Active!.AccountId);
        Assert.Empty(_changes);
    }

    [Fact]
    public void Unreadable_entries_are_ignored()
    {
        _secrets.Write("InterlinedList:u_bad", "not json");
        _store.Save(Session("u_1"));
        Assert.Null(_store.Get("u_bad"));
        Assert.Equal(["u_1"], _store.Accounts.Select(a => a.AccountId));
    }
}
