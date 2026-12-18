using InterlinedList.FakeServer.Endpoints.Social;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace InterlinedList.FakeServer.Endpoints;

/// <summary>
/// Fake Social endpoints: blog, people and the follow graph, safety, search, notifications and
/// sharing (for all four resource types, keyed by type and id).
/// </summary>
public static class SocialEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        SocialSeed.Seed(host);
        BlogEndpoints.Map(app, host);
        PeopleEndpoints.Map(app, host);
        SearchEndpoints.Map(app, host);
        NotificationEndpoints.Map(app, host);
        SharingEndpoints.Map(app, host);
    }

    public static SocialStore Social(this FakeState state) => state.Store<SocialStore>();

    /// <summary>
    /// Adds an in-app notification for <paramref name="user"/> and publishes
    /// <c>notification.created</c> and <c>notification.unread_count</c> on their user channel.
    /// </summary>
    public static FakeNotification AddNotification(this FakeServerHost host, FakeUser user, string category, string title, string route,
        FakeUser? actor = null, string? body = null)
    {
        var n = new FakeNotification
        {
            Id = FakeIds.New("nt_"),
            UserId = user.Id,
            Category = category,
            Title = title,
            Body = body,
            Route = route,
            Actor = actor,
        };
        lock (host.State.Gate) host.State.Social().Notifications.Add(n);
        host.Realtime.PublishToUser(user, "notification.created", new
        {
            id = n.Id,
            event_id = FakeIds.New("ev_"),
            category,
            title,
            route,
        });
        host.Realtime.PublishToUser(user, "notification.unread_count", new { });
        return n;
    }

    /// <summary>Makes <paramref name="owner"/> the owner of a shareable item (otherwise the first caller owns it).</summary>
    public static FakeShare SetShareOwner(this FakeServerHost host, string type, string id, FakeUser owner, string? title = null, string visibility = "private")
    {
        lock (host.State.Gate)
        {
            var share = SharingEndpoints.ShareOf(host, type, id);
            share.OwnerId = owner.Id;
            if (title is not null) share.Title = title;
            share.Visibility = visibility;
            return share;
        }
    }

    /// <summary>Adds a user whose account is private (follows need approval).</summary>
    public static FakeUser AddPrivateUser(this FakeServerHost host, string email, string handle, string displayName)
    {
        var u = host.State.AddUser(email, FakeServerHost.AdaPassword, handle, displayName);
        u.IsPrivate = true;
        return u;
    }

    // ── Mapping helpers ──

    /// <summary>
    /// Maps a GET only if no other feature's fake already serves the same route, so endpoints that
    /// overlap with another area (user messages, lists, documents, trending tags) don't collide.
    /// </summary>
    internal static void MapGetIfAbsent(WebApplication app, string pattern, Delegate handler)
    {
        if (Exists(app, "GET", pattern)) return;
        app.MapGet(pattern, handler);
    }

    private static bool Exists(WebApplication app, string method, string pattern)
    {
        var wanted = Normalize(pattern);
        foreach (var source in ((IEndpointRouteBuilder)app).DataSources)
            foreach (var e in source.Endpoints.OfType<RouteEndpoint>())
            {
                if (Normalize(e.RoutePattern.RawText ?? "") != wanted) continue;
                var methods = e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
                if (methods is null || methods.Contains(method)) return true;
            }
        return false;
    }

    private static string Normalize(string pattern) =>
        System.Text.RegularExpressions.Regex.Replace(pattern.Trim('/').ToLowerInvariant(), @"\{[^}]*\}", "{}");
}
