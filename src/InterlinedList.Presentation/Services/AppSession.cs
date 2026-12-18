using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Api.Auth;
using InterlinedList.Api.Clients;
using InterlinedList.Api.Http;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Models;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Services;

/// <summary>
/// What the app knows about the active account: profile, capabilities, plan, limits, settings,
/// and the realtime connection. Refreshed on sign-in, reconnect and capability events.
/// </summary>
public sealed partial class AppSession : ObservableObject
{
    private readonly ApiClient _api;
    private readonly AccountClient _account;
    private readonly IDispatcher _dispatcher;
    private readonly Func<RealtimeClient> _realtimeFactory;

    public AppSession(ApiClient api, AccountClient account, IDispatcher dispatcher, Func<RealtimeClient> realtimeFactory)
    {
        _api = api;
        _account = account;
        _dispatcher = dispatcher;
        _realtimeFactory = realtimeFactory;
        _api.SessionEnded += (_, e) => _dispatcher.Post(() => SessionEnded?.Invoke(this, e));
    }

    [ObservableProperty] private Me? _me;
    [ObservableProperty] private CapabilityGate _gate = new();
    [ObservableProperty] private PlanStatus? _plan;
    [ObservableProperty] private PublicLimits? _limits;
    [ObservableProperty] private Settings? _settings;
    [ObservableProperty] private AiStatus? _ai;
    [ObservableProperty] private RealtimeState _realtimeState = RealtimeState.Stopped;

    public RealtimeClient? Realtime { get; private set; }

    public bool IsSignedIn => _api.Sessions.Active is not null;

    public AccountSession? Account => _api.Sessions.Active;

    public SessionStore Sessions => _api.Sessions;

    public event EventHandler<SessionEndedEventArgs>? SessionEnded;

    /// <summary>Raised after realtime (re)connects: catch up over REST.</summary>
    public event EventHandler? CatchUp;

    /// <summary>Every realtime event, raised on the UI thread.</summary>
    public event EventHandler<RealtimeEvent>? RealtimeEvent;

    /// <summary>Loads everything after sign-in or an account switch and opens realtime.</summary>
    public async Task StartAsync(bool connectRealtime = true, CancellationToken ct = default)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        if (connectRealtime) await StartRealtimeAsync().ConfigureAwait(false);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var me = _account.GetMeAsync(ct);
        var caps = _account.GetCapabilitiesAsync(ct);
        var plan = _account.GetPlanAsync(ct);
        var limits = _account.GetLimitsAsync(ct);
        var settings = _account.GetSettingsAsync(ct);
        var ai = SafeAsync(_account.GetAiStatusAsync(ct));
        await Task.WhenAll(me, caps, plan, limits, settings, ai).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            Me = me.Result;
            Gate = new CapabilityGate(caps.Result);
            Plan = plan.Result;
            Limits = limits.Result;
            Settings = settings.Result;
            Ai = ai.Result;
        });
    }

    public async Task RefreshCapabilitiesAsync(CancellationToken ct = default)
    {
        var caps = await _account.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        var plan = await _account.GetPlanAsync(ct).ConfigureAwait(false);
        _dispatcher.Post(() => { Gate = new CapabilityGate(caps); Plan = plan; });
    }

    public async Task StartRealtimeAsync()
    {
        await StopRealtimeAsync().ConfigureAwait(false);
        var rt = _realtimeFactory();
        rt.StateChanged += (_, s) => _dispatcher.Post(() => RealtimeState = s);
        rt.Connected += (_, _) => _dispatcher.Post(() => CatchUp?.Invoke(this, EventArgs.Empty));
        rt.EventReceived += (_, e) => _dispatcher.Post(() => OnRealtimeEvent(e));
        rt.SessionEnded += (_, e) => _dispatcher.Post(() => OnRealtimeEnded(e));
        Realtime = rt;
        rt.Start();
    }

    public async Task StopRealtimeAsync()
    {
        var rt = Realtime;
        Realtime = null;
        if (rt is not null) await rt.StopAsync().ConfigureAwait(false);
        _dispatcher.Post(() => RealtimeState = RealtimeState.Stopped);
    }

    /// <summary>Tracks a list/doc/dm channel for as long as the result is alive.</summary>
    public IDisposable Track(string channel) => Realtime?.Track(channel) ?? NoopDisposable.Instance;

    private void OnRealtimeEvent(RealtimeEvent e)
    {
        switch (e.Type)
        {
            case "access.lapsed":
            case "capabilities.changed":
                _ = SafeAsync(RefreshCapabilitiesAsync());
                break;
        }
        RealtimeEvent?.Invoke(this, e);
    }

    private void OnRealtimeEnded(SessionRevokedEventArgs e)
    {
        var account = Account;
        if (account is null) return;
        var reason = e.Reason == "lapsed" ? SessionEndReason.AccessEnded : SessionEndReason.Revoked;
        SessionEnded?.Invoke(this, new SessionEndedEventArgs(account.AccountId, reason, e.Reason));
    }

    public void Clear()
    {
        Me = null;
        Gate = new CapabilityGate();
        Plan = null;
        Settings = null;
        Ai = null;
    }

    private static async Task<T?> SafeAsync<T>(Task<T> task) where T : class
    {
        try { return await task.ConfigureAwait(false); }
        catch (Exception) { return null; }
    }

    private static async Task SafeAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception) { }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }
}
