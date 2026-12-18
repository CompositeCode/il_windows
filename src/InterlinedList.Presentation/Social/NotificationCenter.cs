using System.ComponentModel;
using System.Text.Json;
using InterlinedList.Api.Clients;
using InterlinedList.Presentation.Services;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Social;

/// <summary>A <c>notification.created</c> hint (partial: fetch the item over REST).</summary>
public sealed record NotificationHint(string Id, string Category, string Title, string Route);

/// <summary>
/// Listens for notification events from the moment the app starts (spec §5.4, §13): keeps the
/// unread and follow-request badges current, raises Windows toasts (subject to
/// <see cref="IToastPolicy"/>) and tells the inbox when something new arrives.
/// </summary>
public sealed class NotificationCenter
{
    private readonly AppSession _session;
    private readonly NotificationsClient _notifications;
    private readonly UsersClient _users;
    private readonly Badges _badges;
    private readonly INotifier _notifier;
    private readonly IToastPolicy _policy;
    private readonly IDispatcher _dispatcher;

    public NotificationCenter(AppSession session, NotificationsClient notifications, UsersClient users, Badges badges,
        INotifier notifier, IToastPolicy policy, IDispatcher dispatcher)
    {
        _session = session;
        _notifications = notifications;
        _users = users;
        _badges = badges;
        _notifier = notifier;
        _policy = policy;
        _dispatcher = dispatcher;
        _session.RealtimeEvent += OnRealtimeEvent;
        _session.CatchUp += (_, _) => _ = RefreshCountsAsync();
        _session.PropertyChanged += OnSessionChanged;
    }

    /// <summary>Raised on the UI thread for each new notification.</summary>
    public event EventHandler<NotificationHint>? Created;

    /// <summary>Re-fetches the unread notification count and incoming follow requests.</summary>
    public async Task RefreshCountsAsync()
    {
        if (!_session.IsSignedIn) return;
        var unread = TryAsync(_notifications.GetUnreadCountAsync());
        var requests = TryAsync(_users.GetFollowRequestCountsAsync());
        await Task.WhenAll(unread, requests).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            if (unread.Result is { } u) _badges.UnreadNotifications = (int)Math.Min(int.MaxValue, u.Unread);
            if (requests.Result is { } r) _badges.FollowRequests = (int)Math.Min(int.MaxValue, r.Incoming);
        });
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSession.Me)) return;
        if (_session.Me is null)
        {
            _badges.UnreadNotifications = 0;
            _badges.FollowRequests = 0;
        }
        else
        {
            _ = RefreshCountsAsync();
        }
    }

    private void OnRealtimeEvent(object? sender, RealtimeEvent e)
    {
        switch (e.Type)
        {
            case "notification.unread_count":
                _ = RefreshCountsAsync();
                break;
            case "notification.created":
                var hint = Parse(e.Data);
                if (hint is null) return;
                if (_policy.ShouldShow(hint.Category))
                    _notifier.Show(hint.Title, SocialText.CategoryLabel(hint.Category), hint.Route);
                Created?.Invoke(this, hint);
                if (hint.Category.StartsWith("social.", StringComparison.Ordinal)) _ = RefreshCountsAsync();
                break;
        }
    }

    private static NotificationHint? Parse(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        string Str(string name) => data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var id = Str("id");
        return id.Length == 0 ? null : new NotificationHint(id, Str("category"), Str("title"), Str("route"));
    }

    private static async Task<T?> TryAsync<T>(Task<T> task) where T : class
    {
        try { return await task.ConfigureAwait(false); }
        catch (Exception) { return null; }
    }
}
