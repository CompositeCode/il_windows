using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.AccountSettings;

/// <summary>Blocks, mutes, muted words and follow requests.</summary>
internal static class PrivacyEndpoints
{
    public static Profile ProfileOf(FakeUser u) => new()
    {
        Id = u.Id,
        Handle = u.Handle ?? "",
        DisplayName = u.DisplayName,
        AvatarUrl = u.AvatarUrl,
        Bio = u.Bio,
        IsPrivate = u.IsPrivate,
        CreatedAt = u.CreatedAt,
        Counts = new ProfileCounts(),
    };

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Store<SettingsStore>();

        FakeUser Other(FakeUser me, string id)
        {
            var other = state.UserById(id) ?? throw FakeHttp.NotFound("No such person.");
            return other;
        }

        List<Profile> Profiles(IEnumerable<string> ids) =>
            ids.Select(id => state.UserById(id)).OfType<FakeUser>().Select(ProfileOf).ToList();

        // ── Blocks ──
        app.MapGet("/v1/me/blocks", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            List<string> ids;
            lock (store.Gate) ids = s.Blocks.ToList();
            return FakeHttp.Page(ctx, Profiles(ids));
        });
        app.MapPut("/v1/me/blocks/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var other = Other(u, id);
            if (other == u) throw new FakeHttpException(422, "cannot_block_self", "You can't block yourself.");
            var s = store.For(u);
            lock (store.Gate)
            {
                if (!s.Blocks.Contains(other.Id)) s.Blocks.Add(other.Id);
                s.Followers.Remove(other.Id);
                s.IncomingRequests.Remove(other.Id);
            }
            return FakeHttp.NoContent();
        });
        app.MapDelete("/v1/me/blocks/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) s.Blocks.Remove(id);
            return FakeHttp.NoContent();
        });

        // ── Mutes ──
        app.MapGet("/v1/me/mutes", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            List<KeyValuePair<string, DateTimeOffset?>> mutes;
            lock (store.Gate) mutes = s.Mutes.ToList();
            var muted = mutes.Where(m => m.Value is null || m.Value > DateTimeOffset.UtcNow)
                    .Select(m => (User: state.UserById(m.Key), Until: m.Value))
                    .Where(m => m.User is not null)
                    .Select(m => new MutedProfile
                    {
                        Id = m.User!.Id, Handle = m.User.Handle ?? "", DisplayName = m.User.DisplayName, CreatedAt = m.User.CreatedAt,
                        Counts = new MutedProfileCounts(), MutedUntil = m.Until?.ToString("O"),
                    })
                    .ToList();
            return FakeHttp.Page(ctx, muted);
        });
        app.MapPut("/v1/me/mutes/{id}", async (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var other = Other(u, id);
            DateTimeOffset? until = null;
            if (ctx.Request.ContentLength > 0)
            {
                var body = await FakeHttp.BodyAsync(ctx);
                if (body.Str("until") is { } text)
                {
                    if (!DateTimeOffset.TryParse(text, out var parsed)) throw FakeHttp.Validation("until", "Not a date-time.");
                    until = parsed;
                }
            }
            var s = store.For(u);
            lock (store.Gate) s.Mutes[other.Id] = until;
            return FakeHttp.NoContent();
        });
        app.MapDelete("/v1/me/mutes/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) s.Mutes.Remove(id);
            return FakeHttp.NoContent();
        });

        // ── Muted words ──
        app.MapGet("/v1/me/muted-words", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) return FakeHttp.DataList(s.MutedWords.OrderBy(w => w.Phrase).ToList());
        });
        app.MapPost("/v1/me/muted-words", async (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            var body = await FakeHttp.BodyAsync(ctx);
            var phrase = (body.Str("phrase") ?? "").Trim();
            if (phrase.Length is 0 or > 100) throw FakeHttp.Validation("phrase", "1 to 100 characters.");
            string? until = null;
            if (body.Str("until") is { } text)
            {
                if (!DateTimeOffset.TryParse(text, out var parsed)) throw FakeHttp.Validation("until", "Not a date-time.");
                until = parsed.ToUniversalTime().ToString("O");
            }
            var word = new MutedWord { Id = FakeIds.New("mw_"), Phrase = phrase, WholeWord = body.Bool("whole_word") ?? false, Until = until };
            lock (store.Gate) s.MutedWords.Add(word);
            return FakeHttp.Json(word, 201);
        });
        app.MapDelete("/v1/me/muted-words/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) s.MutedWords.RemoveAll(w => w.Id == id);
            return FakeHttp.NoContent();
        });

        // ── Follow requests ──
        app.MapGet("/v1/me/follow-requests/count", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) return FakeHttp.Json(new FollowRequestCounts { Incoming = s.IncomingRequests.Count, Outgoing = s.OutgoingRequests.Count });
        });
        app.MapGet("/v1/me/follow-requests", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            var direction = ctx.Request.Query["direction"].ToString();
            if (direction is not ("" or "incoming" or "outgoing")) throw FakeHttp.Validation("direction", "incoming or outgoing.");
            List<string> ids;
            lock (store.Gate) ids = (direction == "outgoing" ? s.OutgoingRequests : s.IncomingRequests).ToList();
            return FakeHttp.Page(ctx, Profiles(ids));
        });
        app.MapPost("/v1/me/follow-requests/{usr}/approve", (HttpContext ctx, string usr) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate)
            {
                if (!s.IncomingRequests.Remove(usr)) throw FakeHttp.NotFound("No such request.");
                if (!s.Followers.Contains(usr)) s.Followers.Add(usr);
            }
            return FakeHttp.Json(new { status = "accepted" });
        });
        app.MapPost("/v1/me/follow-requests/{usr}/reject", (HttpContext ctx, string usr) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) s.IncomingRequests.Remove(usr);
            return FakeHttp.NoContent();
        });
        app.MapDelete("/v1/me/followers/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) s.Followers.Remove(id);
            return FakeHttp.NoContent();
        });
    }
}
