using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.AccountSettings;

/// <summary>Connected accounts, the native link flow (all five providers) and LinkedIn targets.</summary>
internal static class IntegrationEndpoints
{
    public static readonly string[] Providers = ["github", "linkedin", "mastodon", "bluesky", "twitter"];

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.State.Store<SettingsStore>();

        Integration Find(UserSettingsState s, string id) => s.Integrations.FirstOrDefault(i => i.Id == id) ?? throw FakeHttp.NotFound();

        app.MapGet("/v1/integrations", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) return FakeHttp.DataList(s.Integrations.Where(i => i.Health != "revoked").ToList());
        });
        app.MapPost("/v1/integrations/{id}/verify", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.Writer(host));
            lock (store.Gate)
            {
                var i = Find(s, id);
                if (i.Platform is "x" or "bluesky") return FakeHttp.Json(i, 202); // queued to the worker
                if (i.Health != "needs_reconnect") i.Health = "ok";
                i.LastVerifiedAt = DateTimeOffset.UtcNow.ToString("O");
                return FakeHttp.Json(i);
            }
        });
        app.MapPatch("/v1/integrations/{id}", async (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.Writer(host));
            var body = await FakeHttp.BodyAsync(ctx);
            lock (store.Gate)
            {
                var i = Find(s, id);
                if (body.Bool("is_default") is { } isDefault)
                {
                    if (isDefault) foreach (var other in s.Integrations.Where(o => o.Platform == i.Platform)) other.IsDefault = false;
                    i.IsDefault = isDefault;
                }
                if (body.Has("label"))
                {
                    var label = body.Str("label");
                    if (label?.Length > 80) throw FakeHttp.Validation("label", "Up to 80 characters.");
                    i.Display = string.IsNullOrWhiteSpace(label) ? i.Handle : label;
                }
                return FakeHttp.Json(i);
            }
        });
        app.MapDelete("/v1/integrations/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate)
            {
                s.Integrations.Remove(Find(s, id));
                s.LinkedInTargets.RemoveAll(t => t.AccountId == id);
            }
            return FakeHttp.NoContent();
        });

        // ── Native link flow ──
        app.MapPost("/v1/integrations/{provider}/link/start", async (HttpContext ctx, string provider) =>
        {
            var u = ctx.Writer(host);
            if (!Providers.Contains(provider)) throw new FakeHttpException(422, "unsupported_provider", "That network can't be linked from an app.");
            var body = await FakeHttp.BodyAsync(ctx);
            var returnTo = body.Str("return_to") ?? "";
            if (!returnTo.StartsWith("interlinedlist://", StringComparison.Ordinal) && !returnTo.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
                throw FakeHttp.Validation("return_to", "Use an interlinedlist:// or loopback address.");
            var instance = body.Str("instance");
            var handle = body.Str("handle");
            if (provider == "mastodon" && string.IsNullOrWhiteSpace(instance)) throw FakeHttp.Validation("instance", "Which Mastodon server?");
            if (provider == "bluesky" && string.IsNullOrWhiteSpace(handle)) throw FakeHttp.Validation("handle", "Your Bluesky handle is required.");
            var state = "lnk." + Guid.NewGuid().ToString("N");
            var expires = DateTimeOffset.UtcNow.AddMinutes(10);
            lock (store.Gate) store.For(u).LinkStates[state] = new PendingLink(provider, returnTo, expires, instance, handle);
            var authorize = provider switch
            {
                "github" => "https://github.com/login/oauth/authorize?client_id=il&state=",
                "linkedin" => "https://www.linkedin.com/oauth/v2/authorization?client_id=il&state=",
                "mastodon" => $"https://{instance}/oauth/authorize?client_id=il&state=",
                "bluesky" => "https://bsky.social/oauth/authorize?client_id=il&state=",
                _ => "https://x.com/i/oauth2/authorize?client_id=il&state=",
            } + Uri.EscapeDataString(state);
            return FakeHttp.Json(new IntegrationLinkStart { AuthorizeUrl = authorize, State = state, ExpiresAt = expires.ToString("O") }, 201);
        });
        app.MapPost("/v1/integrations/{provider}/link", async (HttpContext ctx, string provider) =>
        {
            var u = ctx.Writer(host);
            if (!Providers.Contains(provider)) throw new FakeHttpException(422, "unsupported_provider", "That network can't be linked from an app.");
            var body = await FakeHttp.BodyAsync(ctx);
            var code = body.Str("code") ?? "";
            var state = body.Str("state") ?? "";
            var s = store.For(u);
            PendingLink? pending;
            lock (store.Gate)
            {
                s.LinkStates.Remove(state, out pending); // single use
            }
            if (pending is null || pending.Provider != provider || pending.ExpiresAt < DateTimeOffset.UtcNow)
                throw new FakeHttpException(400, "invalid_state", "Start linking again.");
            if (code.Length == 0) throw FakeHttp.Validation("code", "Required.");
            if (code == "fail") throw new FakeHttpException(502, "exchange_failed", "The network didn't accept the code.");
            var platform = provider == "twitter" ? "x" : provider;
            var handle = provider switch
            {
                "mastodon" => (u.Handle ?? "me"),
                "bluesky" => pending.Handle!,
                "linkedin" => u.DisplayName,
                _ => (u.Handle ?? "me") + "-" + platform,
            };
            Integration linked;
            lock (store.Gate)
            {
                var existing = s.Integrations.FirstOrDefault(i => i.Platform == platform && i.Handle == handle && i.InstanceHost == pending.Instance);
                if (existing is not null)
                {
                    existing.Health = "ok";
                    existing.LastVerifiedAt = DateTimeOffset.UtcNow.ToString("O");
                    linked = existing;
                }
                else
                {
                    linked = new Integration
                    {
                        Id = FakeIds.New("sa_"), Platform = platform, Handle = handle, Display = handle, InstanceHost = pending.Instance,
                        Health = "ok", IsDefault = s.Integrations.All(i => i.Platform != platform), Scopes = ["write"],
                        CreatedAt = DateTimeOffset.UtcNow.ToString("O"), LastVerifiedAt = DateTimeOffset.UtcNow.ToString("O"),
                    };
                    s.Integrations.Add(linked);
                    if (platform == "linkedin")
                        s.LinkedInTargets.Add(new LinkedInTarget { Id = FakeIds.New("lt_"), AccountId = linked.Id, Urn = "urn:li:person:1", Name = handle, Kind = "personal" });
                }
            }
            return FakeHttp.Json(linked, 201);
        });

        // ── LinkedIn ──
        app.MapGet("/v1/integrations/linkedin/targets", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) return FakeHttp.DataList(s.LinkedInTargets.ToList());
        });
        app.MapPost("/v1/integrations/linkedin/sync-pages", (HttpContext ctx) =>
        {
            var s = store.For(ctx.Writer(host));
            lock (store.Gate)
            {
                var account = s.Integrations.FirstOrDefault(i => i.Platform == "linkedin") ?? throw FakeHttp.NotFound("Connect LinkedIn first.");
                if (s.LinkedInTargets.All(t => t.Kind != "organization"))
                    s.LinkedInTargets.Add(new LinkedInTarget { Id = FakeIds.New("lt_"), AccountId = account.Id, Urn = "urn:li:organization:42", Name = "Acme Corp", Kind = "organization" });
                return FakeHttp.DataList(s.LinkedInTargets.ToList());
            }
        });
        app.MapPut("/v1/integrations/linkedin/defaults", async (HttpContext ctx) =>
        {
            var s = store.For(ctx.Writer(host));
            var body = await FakeHttp.BodyAsync(ctx);
            var ids = body.StrList("target_ids");
            if (ids.Count > 20) throw FakeHttp.Validation("target_ids", "Up to 20.");
            lock (store.Gate)
            {
                foreach (var t in s.LinkedInTargets) t.IsDefault = ids.Contains(t.Id) && t.OrgId is null;
                return FakeHttp.Json(new { target_ids = s.LinkedInTargets.Where(t => t.IsDefault).Select(t => t.Id).ToList() });
            }
        });
    }
}
