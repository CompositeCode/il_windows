using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>Profiles, the follow graph (private accounts → requests), follow requests, blocks, mutes, reports, suggestions.</summary>
public static class PeopleEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Social();

        FakeUser Find(string idOrHandle) => state.UserById(idOrHandle.TrimStart('@')) ?? throw FakeHttp.NotFound("That person doesn't exist.");

        // Private accounts show their content only to accepted followers (and themselves).
        bool CanSee(FakeUser target, FakeUser? viewer) =>
            !target.IsPrivate || viewer is not null && (viewer.Id == target.Id || store.IsFollowing(viewer.Id, target.Id));

        List<Dictionary<string, object?>> Profiles(IEnumerable<string> ids, FakeUser? viewer) =>
            ids.Select(id => state.UserById(id)).Where(u => u is not null).Select(u => SocialShapes.Profile(host, u!, viewer)).ToList();

        app.MapGet("/v1/users/suggestions", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? Math.Clamp(l, 1, 50) : 10;
            lock (state.Gate)
            {
                var followedByMyFollows = store.Follows.Where(f => store.IsFollowing(me.Id, f.Follower)).Select(f => f.Followee).ToHashSet();
                var candidates = state.Users
                    .Where(u => u.Id != me.Id && u.Handle is not null && !store.IsFollowing(me.Id, u.Id) && !store.IsRequested(me.Id, u.Id)
                                && !store.IsMuting(me.Id, u.Id) && !store.IsBlocked(me.Id, u.Id) && u.MfaCode is null)
                    .OrderByDescending(u => followedByMyFollows.Contains(u.Id))
                    .ThenByDescending(u => store.Follows.Count(f => f.Followee == u.Id))
                    .ThenBy(u => u.Handle)
                    .Take(limit)
                    .Select(u => SocialShapes.Profile(host, u, me))
                    .ToList();
                return FakeHttp.DataList(candidates);
            }
        });

        app.MapGet("/v1/users/{idOrHandle}", (HttpContext ctx, string idOrHandle) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var u = Find(idOrHandle);
            lock (state.Gate) return FakeHttp.Json(SocialShapes.Profile(host, u, viewer));
        });

        SocialEndpoints.MapGetIfAbsent(app, "/v1/users/{id}/messages", (HttpContext ctx, string id) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var u = Find(id);
            var kind = ctx.Request.Query["kind"].ToString() is { Length: > 0 } k ? k : "posts";
            if (kind is not ("posts" or "replies" or "media" or "dug")) throw FakeHttp.Validation("kind", "Unknown kind.");
            lock (state.Gate)
            {
                var items = !CanSee(u, viewer) ? new List<FakeSampleMessage>() : kind switch
                {
                    "replies" => store.Messages.Where(m => m.Author.Id == u.Id && m.Kind == "reply").ToList(),
                    "media" => store.Messages.Where(m => m.Author.Id == u.Id && m.HasMedia).ToList(),
                    "dug" => store.Messages.Where(m => m.DugBy.Contains(u.Id)).ToList(),
                    _ => store.Messages.Where(m => m.Author.Id == u.Id && m.Kind == "post").ToList(),
                };
                return FakeHttp.Page(ctx, items.OrderByDescending(m => m.PublishedAt).Select(SocialShapes.Message));
            }
        });

        SocialEndpoints.MapGetIfAbsent(app, "/v1/users/{id}/lists", (HttpContext ctx, string id) =>
        {
            var u = Find(id);
            var tag = ctx.Request.Query["tag"].ToString();
            lock (state.Gate)
                return FakeHttp.Page(ctx, store.Lists.Where(l => l.Owner.Id == u.Id && (tag.Length == 0 || l.Tags.Contains(tag)))
                    .Select(SocialShapes.List));
        });

        SocialEndpoints.MapGetIfAbsent(app, "/v1/users/{id}/documents", (HttpContext ctx, string id) =>
        {
            var u = Find(id);
            var tag = ctx.Request.Query["tag"].ToString();
            lock (state.Gate)
                return FakeHttp.Page(ctx, store.Documents.Where(d => d.Owner.Id == u.Id && (tag.Length == 0 || d.Tags.Contains(tag)))
                    .Select(SocialShapes.Document));
        });

        IResult Graph(HttpContext ctx, string id, Func<FakeUser, IEnumerable<string>> ids)
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var u = Find(id);
            lock (state.Gate)
            {
                if (!CanSee(u, viewer)) throw FakeHttp.Error(403, "forbidden", "This account is private.");
                return FakeHttp.Page(ctx, Profiles(ids(u), viewer));
            }
        }

        app.MapGet("/v1/users/{id}/followers", (HttpContext ctx, string id) =>
            Graph(ctx, id, u => store.Follows.Where(f => f.Followee == u.Id).Select(f => f.Follower).ToList()));
        app.MapGet("/v1/users/{id}/following", (HttpContext ctx, string id) =>
            Graph(ctx, id, u => store.Follows.Where(f => f.Follower == u.Id).Select(f => f.Followee).ToList()));
        app.MapGet("/v1/users/{id}/mutuals", (HttpContext ctx, string id) =>
            Graph(ctx, id, u => store.Follows.Where(f => f.Follower == u.Id && store.IsFollowing(f.Followee, u.Id)).Select(f => f.Followee).ToList()));

        // ── Following ──

        app.MapPost("/v1/users/{id}/follow", (HttpContext ctx, string id) =>
        {
            var me = ctx.Writer(host);
            var u = Find(id);
            if (u.Id == me.Id) throw FakeHttp.Error(422, "cannot_follow_self", "You can't follow yourself.");
            string status;
            bool notifyRequest = false, notifyFollow = false;
            lock (state.Gate)
            {
                if (store.IsBlocked(me.Id, u.Id)) throw FakeHttp.Error(403, "forbidden", "You can't follow this account.");
                if (store.IsFollowing(me.Id, u.Id)) status = "accepted";
                else if (u.IsPrivate)
                {
                    if (!store.IsRequested(me.Id, u.Id)) { store.FollowRequests.Add((me.Id, u.Id)); notifyRequest = true; }
                    status = "pending";
                }
                else
                {
                    store.Follows.Add((me.Id, u.Id));
                    notifyFollow = true;
                    status = "accepted";
                }
            }
            if (notifyRequest) host.AddNotification(u, "social.follow_request", $"{me.DisplayName} asked to follow you", "/@" + me.Handle, me);
            if (notifyFollow) host.AddNotification(u, "social.follow", $"{me.DisplayName} followed you", "/@" + me.Handle, me);
            return FakeHttp.Json(new { status });
        });

        app.MapDelete("/v1/users/{id}/follow", (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var u = Find(id);
            lock (state.Gate)
            {
                store.Follows.Remove((me.Id, u.Id));
                store.FollowRequests.Remove((me.Id, u.Id));
            }
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/me/follow-requests/count", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            lock (state.Gate)
                return FakeHttp.Json(new
                {
                    incoming = store.FollowRequests.Count(r => r.Target == me.Id),
                    outgoing = store.FollowRequests.Count(r => r.Requester == me.Id),
                });
        });

        app.MapGet("/v1/me/follow-requests", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            var direction = ctx.Request.Query["direction"].ToString() is { Length: > 0 } d ? d : "incoming";
            if (direction is not ("incoming" or "outgoing")) throw FakeHttp.Validation("direction", "incoming or outgoing.");
            lock (state.Gate)
            {
                var ids = direction == "incoming"
                    ? store.FollowRequests.Where(r => r.Target == me.Id).Select(r => r.Requester).ToList()
                    : store.FollowRequests.Where(r => r.Requester == me.Id).Select(r => r.Target).ToList();
                return FakeHttp.Page(ctx, Profiles(ids, me));
            }
        });

        app.MapPost("/v1/me/follow-requests/{usr}/approve", (HttpContext ctx, string usr) =>
        {
            var me = ctx.User(host);
            var requester = Find(usr);
            lock (state.Gate)
            {
                if (!store.FollowRequests.Remove((requester.Id, me.Id))) throw FakeHttp.NotFound("There's no request from that person.");
                store.Follows.Add((requester.Id, me.Id));
            }
            host.AddNotification(requester, "social.follow_approved", $"{me.DisplayName} approved your follow request", "/@" + me.Handle, me);
            return FakeHttp.Json(new { status = "accepted" });
        });

        app.MapPost("/v1/me/follow-requests/{usr}/reject", (HttpContext ctx, string usr) =>
        {
            var me = ctx.User(host);
            var requester = Find(usr);
            lock (state.Gate) store.FollowRequests.Remove((requester.Id, me.Id));
            return FakeHttp.NoContent();
        });

        app.MapDelete("/v1/me/followers/{id}", (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var follower = Find(id);
            lock (state.Gate) store.Follows.Remove((follower.Id, me.Id));
            return FakeHttp.NoContent();
        });

        // ── Safety ──

        app.MapPut("/v1/me/blocks/{id}", (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var u = Find(id);
            if (u.Id == me.Id) throw FakeHttp.Error(422, "validation_failed", "You can't block yourself.");
            lock (state.Gate)
            {
                store.Blocks.Add((me.Id, u.Id));
                store.Follows.Remove((me.Id, u.Id));
                store.Follows.Remove((u.Id, me.Id));
                store.FollowRequests.Remove((me.Id, u.Id));
                store.FollowRequests.Remove((u.Id, me.Id));
            }
            return FakeHttp.NoContent();
        });

        app.MapDelete("/v1/me/blocks/{id}", (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var u = Find(id);
            lock (state.Gate) store.Blocks.Remove((me.Id, u.Id));
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/me/blocks", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            lock (state.Gate) return FakeHttp.Page(ctx, Profiles(store.Blocks.Where(b => b.Blocker == me.Id).Select(b => b.Blocked).ToList(), me));
        });

        app.MapPut("/v1/me/mutes/{id}", async (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var u = Find(id);
            if (u.Id == me.Id) throw FakeHttp.Error(422, "validation_failed", "You can't mute yourself.");
            DateTimeOffset? until = null;
            if (ctx.Request.ContentLength > 0)
            {
                var body = await FakeHttp.BodyAsync(ctx);
                if (body.Str("until") is { } s)
                    until = DateTimeOffset.TryParse(s, out var d) ? d : throw FakeHttp.Validation("until", "Not a date.");
            }
            lock (state.Gate) store.Mutes[(me.Id, u.Id)] = until;
            return FakeHttp.NoContent();
        });

        app.MapDelete("/v1/me/mutes/{id}", (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var u = Find(id);
            lock (state.Gate) store.Mutes.Remove((me.Id, u.Id));
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/me/mutes", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            lock (state.Gate)
            {
                var items = store.Mutes.Where(m => m.Key.Muter == me.Id && store.IsMuting(me.Id, m.Key.Muted))
                    .Select(m => state.UserById(m.Key.Muted) is { } u ? SocialShapes.Profile(host, u, me, m.Value?.ToString("O")) : null)
                    .Where(p => p is not null).ToList();
                return FakeHttp.Page(ctx, items);
            }
        });

        app.MapPost("/v1/users/{id}/report", async (HttpContext ctx, string id) =>
        {
            var me = ctx.User(host);
            var u = Find(id);
            var body = await FakeHttp.BodyAsync(ctx);
            var reason = body.Str("reason") ?? "";
            if (reason is not ("spam" or "harassment" or "misinformation" or "inappropriate" or "illegal" or "other"))
                throw FakeHttp.Validation("reason", "Choose a reason.");
            var detail = body.Str("detail");
            if (detail is { Length: > 2000 }) throw FakeHttp.Validation("detail", "Too long.");
            var report = new FakeUserReport(FakeIds.New("rp_"), me.Id, u.Id, reason, detail);
            lock (state.Gate) store.Reports.Add(report);
            return FakeHttp.Json(new { report_id = report.Id, status = "received" }, 201);
        });
    }
}
