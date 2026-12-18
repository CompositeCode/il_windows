using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>The notifications inbox; every change publishes <c>notification.unread_count</c>.</summary>
public static class NotificationEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Social();

        static object Shape(FakeNotification n) => new
        {
            id = n.Id,
            category = n.Category,
            state = n.State,
            title = n.Title,
            body = n.Body,
            route = n.Route,
            actors = n.Actor is { } a
                ? new object[] { new { id = a.Id, handle = a.Handle ?? "", display_name = a.DisplayName } }
                : Array.Empty<object>(),
            actor_count = n.Actor is null ? 0 : 1,
            created_at = n.CreatedAt,
            read_at = n.ReadAt,
        };

        void CountChanged(FakeUser user) => host.Realtime.PublishToUser(user, "notification.unread_count", new { });

        app.MapGet("/v1/notifications", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            var filter = ctx.Request.Query["state"].ToString();
            if (filter.Length > 0 && filter is not ("unread" or "read" or "archived")) throw FakeHttp.Validation("state", "unread, read or archived.");
            var category = ctx.Request.Query["category"].ToString();
            lock (state.Gate)
            {
                // Newest first: the store is in creation order.
                var items = Enumerable.Reverse(store.Notifications)
                    .Where(n => n.UserId == me.Id)
                    .Where(n => filter.Length == 0 ? n.State != "archived" : n.State == filter)
                    .Where(n => category.Length == 0 || n.Category == category)
                    .Select(Shape)
                    .ToList();
                return FakeHttp.Page(ctx, items);
            }
        });

        app.MapGet("/v1/notifications/unread-count", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            lock (state.Gate) return FakeHttp.Json(new { unread = store.Notifications.Count(n => n.UserId == me.Id && n.State == "unread") });
        });

        app.MapPatch("/v1/notifications/{id}", async (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var to = body.Str("state");
            if (to is not ("read" or "unread" or "archived")) throw FakeHttp.Validation("state", "read, unread or archived.");
            FakeNotification n;
            lock (state.Gate)
            {
                n = store.Notifications.FirstOrDefault(x => x.Id == id && x.UserId == me.Id) ?? throw FakeHttp.NotFound();
                n.State = to;
                n.ReadAt = to == "unread" ? null : n.ReadAt ?? DateTimeOffset.UtcNow;
            }
            CountChanged(me);
            return FakeHttp.Json(Shape(n));
        });

        app.MapPost("/v1/notifications/mark-read", async (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var ids = body.StrList("ids");
            if (ids.Count > 100) throw FakeHttp.Validation("ids", "At most 100.");
            DateTimeOffset? before = body.Str("before") is { } b && DateTimeOffset.TryParse(b, out var d) ? d : null;
            int updated;
            lock (state.Gate)
            {
                var targets = store.Notifications
                    .Where(n => n.UserId == me.Id && n.State == "unread")
                    .Where(n => ids.Count == 0 || ids.Contains(n.Id))
                    .Where(n => before is null || n.CreatedAt < before)
                    .ToList();
                foreach (var n in targets)
                {
                    n.State = "read";
                    n.ReadAt = DateTimeOffset.UtcNow;
                }
                updated = targets.Count;
            }
            CountChanged(me);
            return FakeHttp.Json(new { updated_count = updated });
        });
    }
}
