using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.AccountSettings;

/// <summary>Personal access tokens, webhooks (both step-up on create) and usage.</summary>
internal static class DeveloperEndpoints
{
    public static readonly string[] Scopes =
    [
        "profile:read", "profile:write", "messages:read", "messages:write", "lists:read", "lists:write", "documents:read",
        "documents:write", "dm:read", "dm:write", "notifications:read", "social:read", "social:write", "media:write",
        "exports:run", "webhooks:manage", "orgs:read",
    ];

    public static readonly string[] Events =
    [
        "message.created", "message.updated", "message.deleted", "mention.created", "follow.created", "list.row.created",
        "list.row.updated", "list.row.deleted", "list.updated", "document.updated", "document.published", "share.granted",
        "syndication.failed", "export.ready",
    ];

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.State.Store<SettingsStore>();

        static bool Active(ApiToken t) =>
            t.RevokedAt is null && (t.ExpiresAt is null || DateTimeOffset.Parse(t.ExpiresAt) > DateTimeOffset.UtcNow);

        // ── Tokens ──
        app.MapGet("/v1/me/tokens", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) return FakeHttp.DataList(s.Tokens.AsEnumerable().Reverse().ToList());
        });
        app.MapPost("/v1/me/tokens", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            CoreEndpoints.RequireStepUp(u);
            var body = await FakeHttp.BodyAsync(ctx);
            var name = (body.Str("name") ?? "").Trim();
            if (name.Length is 0 or > 80) throw FakeHttp.Validation("name", "1 to 80 characters.");
            var scopes = body.StrList("scopes");
            if (scopes.Count == 0 || scopes.Any(x => !Scopes.Contains(x))) throw FakeHttp.Validation("scopes", "Choose valid scopes.");
            long? days = body.Has("expires_in_days") ? body.Long("expires_in_days") : 90;
            if (days is < 1 or > 365) throw FakeHttp.Validation("expires_in_days", "1 to 365, or null.");
            var s = store.For(u);
            lock (store.Gate)
                if (s.Tokens.Count(Active) >= 20)
                    throw new FakeHttpException(403, "limit_reached", "You have 20 active tokens.", new { reason = "api_tokens" });
            var value = "ilp_" + Guid.NewGuid().ToString("N");
            var token = new ApiToken
            {
                Id = FakeIds.New("tk_"),
                Name = name,
                Prefix = value[..8],
                Scopes = scopes,
                ExpiresAt = days is { } d ? DateTimeOffset.UtcNow.AddDays(d).ToString("O") : null,
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            lock (store.Gate) s.Tokens.Add(token);
            return FakeHttp.Json(new ApiTokenCreated { Id = token.Id, Name = name, Scopes = scopes, ExpiresAt = token.ExpiresAt, Token = value }, 201);
        });
        app.MapDelete("/v1/me/tokens/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate)
            {
                var t = s.Tokens.FirstOrDefault(x => x.Id == id) ?? throw FakeHttp.NotFound();
                t.RevokedAt ??= DateTimeOffset.UtcNow.ToString("O");
            }
            return FakeHttp.NoContent();
        });

        // ── Webhooks ──
        Webhook Find(UserSettingsState s, string id) => s.Webhooks.FirstOrDefault(w => w.Id == id) ?? throw FakeHttp.NotFound();

        void AddDelivery(UserSettingsState s, string webhookId, string? eventId = null, long attempt = 1)
        {
            if (!s.Deliveries.TryGetValue(webhookId, out var list)) s.Deliveries[webhookId] = list = new();
            list.Insert(0, new WebhookDelivery
            {
                Id = FakeIds.New("wd_"), EventId = eventId ?? FakeIds.New("evt_"), Attempt = attempt, StatusCode = 200, DurationMs = 42,
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            });
        }

        app.MapGet("/v1/me/webhooks", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) return FakeHttp.Json(new { data = s.Webhooks.ToList(), events = Events });
        });
        app.MapPost("/v1/me/webhooks", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            CoreEndpoints.RequireStepUp(u);
            var body = await FakeHttp.BodyAsync(ctx);
            var url = body.Str("url") ?? "";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw FakeHttp.Validation("url", "Use an https:// address.");
            var events = body.StrList("events");
            if (events.Count == 0 || events.Any(e => !Events.Contains(e))) throw FakeHttp.Validation("events", "Choose valid events.");
            var s = store.For(u);
            var secret = "whsec_" + Guid.NewGuid().ToString("N");
            var hook = new Webhook { Id = FakeIds.New("wh_"), Url = url, Events = events, Status = "active", CreatedAt = DateTimeOffset.UtcNow.ToString("O") };
            lock (store.Gate)
            {
                if (s.Webhooks.Count >= 5) throw new FakeHttpException(403, "limit_reached", "You have 5 webhooks.", new { reason = "outbound_webhooks" });
                s.Webhooks.Add(hook);
                s.WebhookSecrets[hook.Id] = secret;
            }
            return FakeHttp.Json(new WebhookCreated
            {
                Id = hook.Id, Url = url, Events = events, Status = hook.Status, CreatedAt = hook.CreatedAt, Secret = secret,
            }, 201);
        });
        app.MapPatch("/v1/me/webhooks/{id}", async (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            var body = await FakeHttp.BodyAsync(ctx);
            lock (store.Gate)
            {
                var hook = Find(s, id);
                if (body.Str("url") is { } url)
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw FakeHttp.Validation("url", "Use an https:// address.");
                    hook.Url = url;
                }
                if (body.Has("events"))
                {
                    var events = body.StrList("events");
                    if (events.Count == 0 || events.Any(e => !Events.Contains(e))) throw FakeHttp.Validation("events", "Choose valid events.");
                    hook.Events = events;
                }
                if (body.Str("status") is { } status)
                {
                    if (status is not ("active" or "paused")) throw FakeHttp.Validation("status", "active or paused.");
                    hook.Status = status;
                    if (status == "active") hook.FailureCount = 0;
                }
                return FakeHttp.Json(hook);
            }
        });
        app.MapDelete("/v1/me/webhooks/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate)
            {
                s.Webhooks.Remove(Find(s, id));
                s.WebhookSecrets.Remove(id);
                s.Deliveries.Remove(id);
            }
            return FakeHttp.NoContent();
        });
        app.MapPost("/v1/me/webhooks/{id}/test", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate)
            {
                Find(s, id);
                AddDelivery(s, id);
            }
            return FakeHttp.Json(new { status = "queued" }, 202);
        });
        app.MapPost("/v1/me/webhooks/{id}/rotate-secret", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            var secret = "whsec_" + Guid.NewGuid().ToString("N");
            lock (store.Gate)
            {
                Find(s, id);
                s.WebhookSecrets[id] = secret;
            }
            return FakeHttp.Json(new WebhookSecret { Id = id, Secret = secret });
        });
        app.MapGet("/v1/me/webhooks/{id}/deliveries", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate)
            {
                Find(s, id);
                return FakeHttp.DataList(s.Deliveries.GetValueOrDefault(id)?.Take(100).ToList() ?? new List<WebhookDelivery>());
            }
        });
        app.MapPost("/v1/me/webhooks/{id}/deliveries/{did}/redeliver", (HttpContext ctx, string id, string did) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate)
            {
                Find(s, id);
                var original = s.Deliveries.GetValueOrDefault(id)?.FirstOrDefault(d => d.Id == did) ?? throw FakeHttp.NotFound();
                var attempts = s.Deliveries[id].Count(d => d.EventId == original.EventId);
                AddDelivery(s, id, original.EventId, attempts + 1);
            }
            return FakeHttp.Json(new { status = "queued" }, 202);
        });

        // ── Usage ──
        app.MapGet("/v1/me/usage", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            var groupBy = ctx.Request.Query["group_by"].ToString();
            if (groupBy.Length == 0) groupBy = "token";
            if (groupBy is not ("token" or "route")) throw FakeHttp.Validation("group_by", "token or route.");
            List<ApiToken> tokens;
            lock (store.Gate) tokens = s.Tokens.Where(Active).ToList();
            object[] data = groupBy == "token"
                ? tokens.Select((t, i) => (object)new { token_id = t.Id, name = t.Name, requests = 40 - i, errors = i }).ToArray()
                : [new { route = "GET /v1/documents", requests = 30, errors = 0 }, new { route = "PUT /v1/documents/{id}/content", requests = 12, errors = 2 }];
            return FakeHttp.Json(new
            {
                since = DateTimeOffset.UtcNow.AddDays(-30).ToString("O"),
                until = DateTimeOffset.UtcNow.ToString("O"),
                group_by = groupBy,
                data,
                tokens = tokens.Select(t => new { id = t.Id, name = t.Name, last_used_at = t.LastUsedAt }).ToList(),
                ai = new { actions = 3, cost_usd = 0.12 },
                media_storage_bytes = 52_400_000d,
                media_storage_limit_bytes = 10_000_000_000d,
            });
        });
    }
}
