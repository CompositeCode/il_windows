using System.Text.Json;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Json;

namespace InterlinedList.Api.Auth;

/// <summary>
/// Device tokens for up to five accounts, kept in secure storage (Credential Manager on Windows)
/// under <c>InterlinedList:{accountId}</c>, plus which account is active.
/// </summary>
public sealed class SessionStore
{
    public const string Prefix = "InterlinedList:";
    private const string ActiveKey = "InterlinedList-active";
    public const int MaxAccounts = 5;

    private readonly ISecureStore _store;
    private readonly object _gate = new();

    public SessionStore(ISecureStore store) => _store = store;

    public event EventHandler<AccountSession?>? ActiveChanged;

    public AccountSession? Active
    {
        get
        {
            lock (_gate)
            {
                var id = _store.Read(ActiveKey);
                return id is null ? null : Load(id);
            }
        }
    }

    public IReadOnlyList<AccountSession> Accounts
    {
        get
        {
            lock (_gate)
            {
                return _store.Keys(Prefix).Select(k => Load(k[Prefix.Length..])).OfType<AccountSession>()
                    .OrderBy(a => a.SignedInAt).ToList();
            }
        }
    }

    public AccountSession? Get(string accountId) { lock (_gate) return Load(accountId); }

    /// <summary>Saves a session and makes it active.</summary>
    public void Save(AccountSession session, bool activate = true)
    {
        lock (_gate)
        {
            var existing = _store.Keys(Prefix).Select(k => k[Prefix.Length..]).ToList();
            if (!existing.Contains(session.AccountId) && existing.Count >= MaxAccounts)
                throw new InvalidOperationException($"You can stay signed in to up to {MaxAccounts} accounts on this device.");
            _store.Write(Prefix + session.AccountId, JsonSerializer.Serialize(session, IlJson.Options));
            if (activate) _store.Write(ActiveKey, session.AccountId);
        }
        if (activate) ActiveChanged?.Invoke(this, session);
    }

    /// <summary>Replaces the token pair for an account without changing which account is active.</summary>
    public void UpdateTokens(string accountId, string access, string refresh, DateTimeOffset expiresAt)
    {
        lock (_gate)
        {
            var current = Load(accountId) ?? throw new InvalidOperationException("Unknown account.");
            var updated = current with { AccessToken = access, RefreshToken = refresh, ExpiresAt = expiresAt };
            _store.Write(Prefix + accountId, JsonSerializer.Serialize(updated, IlJson.Options));
        }
    }

    public void Activate(string accountId)
    {
        AccountSession? session;
        lock (_gate)
        {
            session = Load(accountId) ?? throw new InvalidOperationException("Unknown account.");
            _store.Write(ActiveKey, accountId);
        }
        ActiveChanged?.Invoke(this, session);
    }

    public void Remove(string accountId)
    {
        AccountSession? next = null;
        bool wasActive;
        lock (_gate)
        {
            wasActive = _store.Read(ActiveKey) == accountId;
            _store.Delete(Prefix + accountId);
            if (wasActive)
            {
                next = _store.Keys(Prefix).Select(k => Load(k[Prefix.Length..])).OfType<AccountSession>().FirstOrDefault();
                if (next is null) _store.Delete(ActiveKey);
                else _store.Write(ActiveKey, next.AccountId);
            }
        }
        if (wasActive) ActiveChanged?.Invoke(this, next);
    }

    private AccountSession? Load(string accountId)
    {
        var json = _store.Read(Prefix + accountId);
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<AccountSession>(json, IlJson.Options); }
        catch (JsonException) { return null; }
    }
}
