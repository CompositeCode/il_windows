using System.Text.Json;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.AccountSettings;

/// <summary>Email, password, avatar/header, sessions, two-factor, subscription, deletion and devices.</summary>
internal static class AccountEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Store<SettingsStore>();

        // These routes are proxied to SubstratalApps and need the device's platform session.
        FakeUser PlatformUser(HttpContext ctx)
        {
            var u = ctx.User(host);
            store.RequirePlatformSession(u);
            return u;
        }

        EmailState EmailOf(FakeUser u) => new()
        {
            Email = u.Email,
            EmailVerified = u.EmailVerified,
            PendingEmail = store.For(u).PendingEmail,
            MfaEnabled = u.MfaCode is not null,
        };

        // ── Email ──
        app.MapGet("/v1/me/email", (HttpContext ctx) => FakeHttp.Json(EmailOf(PlatformUser(ctx))));
        app.MapPost("/v1/me/email", async (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            var body = await FakeHttp.BodyAsync(ctx);
            var email = body.Str("email") ?? "";
            if (!email.Contains('@') || email.Length > 254) throw FakeHttp.Validation("email", "Enter a valid email address.");
            lock (state.Gate)
                if (state.Users.Any(x => x != u && string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase)))
                    throw new FakeHttpException(409, "email_taken", "Another account uses that email.");
            store.For(u).PendingEmail = email;
            return FakeHttp.Json(EmailOf(u));
        });

        // ── Password ──
        app.MapPost("/v1/me/password", async (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Str("current_password") != u.Password)
                throw new FakeHttpException(401, "invalid_credentials", "Your current password isn't right.");
            var next = body.Str("new_password") ?? "";
            if (next.Length is < 12 or > 128) throw FakeHttp.Validation("new_password", "Use 12 to 128 characters.");
            u.Password = next;
            var s = store.For(u);
            lock (store.Gate) s.Sessions?.RemoveAll(x => x.Current != true);
            return FakeHttp.NoContent();
        });

        // ── Avatar (SubstratalApps upload flow) ──
        app.MapPost("/v1/me/avatar/uploads", async (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            var body = await FakeHttp.BodyAsync(ctx);
            var type = body.Str("content_type") ?? "";
            var length = body.Long("content_length") ?? 0;
            if (type is not ("image/png" or "image/jpeg" or "image/webp")) throw FakeHttp.Validation("content_type", "PNG, JPEG or WebP.");
            if (length is < 1 or > 2_097_152) throw FakeHttp.Validation("content_length", "At most 2 MB.");
            var id = "upl_" + Guid.NewGuid().ToString("N")[..16];
            lock (store.Gate) store.For(u).AvatarUploads[id] = (type, false);
            return FakeHttp.Json(new
            {
                id,
                url = new Uri(host.BaseUrl, "/fake-avatar-upload").ToString(),
                fields = new Dictionary<string, string> { ["key"] = "avatars/" + id, ["policy"] = "fake" },
                content_type = type,
                max_bytes = 2_097_152,
                expires_at = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O"),
            }, 201);
        });
        app.MapPost("/fake-avatar-upload", async (HttpContext ctx) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var id = form["key"].ToString().Replace("avatars/", "");
            if (form.Files.Count != 1) return Results.StatusCode(400);
            List<FakeUser> users;
            lock (state.Gate) users = state.Users.ToList();
            foreach (var u in users)
            {
                var s = store.For(u);
                lock (store.Gate)
                    if (s.AvatarUploads.TryGetValue(id, out var up)) { s.AvatarUploads[id] = (up.ContentType, true); return Results.StatusCode(204); }
            }
            return Results.StatusCode(403);
        });
        app.MapPost("/v1/me/avatar/uploads/{id}/complete", (HttpContext ctx, string id) =>
        {
            var u = PlatformUser(ctx);
            var s = store.For(u);
            lock (store.Gate)
            {
                if (!s.AvatarUploads.TryGetValue(id, out var up) || !up.Uploaded)
                    throw new FakeHttpException(404, "upload_not_found", "Upload the image first.");
                s.AvatarUploads.Remove(id);
            }
            u.AvatarUrl = new Uri(host.BaseUrl, "/fake-media/avatar-" + id).ToString();
            return FakeHttp.Json(new PlatformProfile { UserId = u.Usr, DisplayName = u.DisplayName, AvatarUrl = u.AvatarUrl, UpdatedAt = DateTimeOffset.UtcNow.ToString("O") });
        });
        app.MapDelete("/v1/me/avatar", (HttpContext ctx) =>
        {
            PlatformUser(ctx).AvatarUrl = null;
            return FakeHttp.NoContent();
        });

        // ── Header (IL media flow, purpose header) ──
        app.MapPost("/v1/me/header/uploads", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var type = body.Str("content_type") ?? "";
            if (!type.StartsWith("image/", StringComparison.Ordinal))
                throw new FakeHttpException(422, "unsupported_media_type", "Headers must be images.");
            var id = FakeIds.New("md_");
            var media = new Media
            {
                Id = id, Kind = "image", Purpose = "header", Status = "pending", Mime = type,
                Bytes = body.Long("bytes") ?? 0, CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            state.Store<MediaStore>().Items[id] = (u.Id, media);
            return FakeHttp.Json(new
            {
                media_id = id,
                upload = new { url = new Uri(host.BaseUrl, "/fake-s3/upload").ToString(), fields = new Dictionary<string, string> { ["key"] = "raw/" + id, ["policy"] = "fake" } },
                expires_at = DateTimeOffset.UtcNow.AddMinutes(15).ToString("O"),
            }, 201);
        });

        // ── Sessions ──
        List<PlatformSession> SessionsOf(FakeUser u)
        {
            var s = store.For(u);
            lock (store.Gate)
                return s.Sessions ??=
                [
                    new PlatformSession
                    {
                        Id = "ps_current", Current = true, UserAgent = "InterlinedList-Windows/0.1.0",
                        CreatedAt = DateTimeOffset.UtcNow.AddDays(-2).ToString("O"), LastSeenAt = DateTimeOffset.UtcNow.ToString("O"),
                    },
                    new PlatformSession
                    {
                        Id = "ps_web", Current = false, IpAddress = "203.0.113.9",
                        UserAgent = "Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0",
                        CreatedAt = DateTimeOffset.UtcNow.AddDays(-10).ToString("O"), LastSeenAt = DateTimeOffset.UtcNow.AddHours(-3).ToString("O"),
                    },
                    new PlatformSession
                    {
                        Id = "ps_phone", Current = false, IpAddress = "198.51.100.4",
                        UserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) Safari/604.1",
                        CreatedAt = DateTimeOffset.UtcNow.AddDays(-30).ToString("O"), LastSeenAt = DateTimeOffset.UtcNow.AddDays(-1).ToString("O"),
                    },
                ];
        }

        app.MapGet("/v1/me/sessions", (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            var sessions = SessionsOf(u);
            List<IlDevice> devices;
            lock (state.Gate)
                devices = state.Tokens.Where(t => t.UserId == u.Id && !t.Revoked && t.ExpiresAt > DateTimeOffset.UtcNow)
                    .Select(t => new IlDevice { Id = "dv_" + t.Access[^8..], ClientKind = "desktop", DeviceLabel = "E2E (Windows)", ExpiresAt = t.ExpiresAt.ToString("O") })
                    .ToList();
            lock (store.Gate)
                return FakeHttp.Json(new SessionList
                {
                    Data = sessions.ToList(),
                    Page = new SessionListPage { HasMore = false },
                    IlDevices = devices,
                });
        });
        app.MapDelete("/v1/me/sessions/{id}", (HttpContext ctx, string id) =>
        {
            var sessions = SessionsOf(PlatformUser(ctx));
            lock (store.Gate) sessions.RemoveAll(s => s.Id == id);
            return FakeHttp.NoContent();
        });
        app.MapPost("/v1/me/sessions/revoke-all", async (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var keep = body.ValueKind == JsonValueKind.Object && body.Bool("keep_current") == true;
            var sessions = SessionsOf(u);
            int revoked;
            lock (store.Gate) revoked = sessions.RemoveAll(s => !keep || s.Current != true);
            return FakeHttp.Json(new RevokedCount { Revoked = revoked });
        });

        // ── Two-factor (TOTP) ──
        app.MapPost("/v1/me/mfa/totp", (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            if (u.MfaCode is not null) CoreEndpoints.RequireStepUp(u); // only when an MFA method exists
            store.For(u).TotpEnrollmentStarted = true;
            return FakeHttp.Json(new TotpEnrollment
            {
                Secret = SettingsStore.TotpSecret,
                OtpauthUri = $"otpauth://totp/InterlinedList:{Uri.EscapeDataString(u.Email)}?secret={SettingsStore.TotpSecret}&issuer=InterlinedList",
                ExpiresIn = 600,
            });
        });
        app.MapPost("/v1/me/mfa/totp/confirm", async (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            if (u.MfaCode is not null) CoreEndpoints.RequireStepUp(u);
            var s = store.For(u);
            if (!s.TotpEnrollmentStarted) throw FakeHttp.Validation("code", "Start setting up first.");
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Str("code") != SettingsStore.TotpCode) throw new FakeHttpException(401, "invalid_mfa_code", "That code isn't right.");
            var first = u.MfaCode is null;
            u.MfaCode = SettingsStore.TotpCode;
            s.TotpEnrollmentStarted = false;
            List<string>? codes = null;
            if (first)
            {
                lock (store.Gate)
                {
                    s.RecoveryCodes.Clear();
                    for (var i = 1; i <= 10; i++) s.RecoveryCodes.Add($"rc{i:00}-{Guid.NewGuid().ToString("N")[..4]}-{Guid.NewGuid().ToString("N")[..4]}");
                    codes = s.RecoveryCodes.ToList();
                }
            }
            return FakeHttp.Json(new TotpConfirmed { MfaEnabled = true, RecoveryCodes = codes });
        });
        app.MapPost("/v1/me/mfa/totp/disable", async (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            var body = await FakeHttp.BodyAsync(ctx);
            var code = body.Str("code");
            var recovery = body.Str("recovery_code");
            if ((code is null) == (recovery is null)) throw FakeHttp.Validation("code", "Send exactly one of code or recovery_code.");
            var s = store.For(u);
            bool ok;
            lock (store.Gate) ok = (code is not null && code == u.MfaCode) || (recovery is not null && s.RecoveryCodes.Remove(recovery));
            if (!ok) throw new FakeHttpException(401, "invalid_mfa_code", "That code isn't right.");
            u.MfaCode = null;
            return FakeHttp.NoContent();
        });

        // ── Subscription ──
        app.MapGet("/v1/me/subscription", (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            var s = store.For(u);
            var sources = new List<UserSubscriptionPlanSourcesItem>();
            PlatformSubscription? sub = null;
            if (u.Plan == "standard")
            {
                if (s.OrganizationProvided) sources.Add(new UserSubscriptionPlanSourcesItem { Type = "organization", Id = "org_01ACME" });
                else
                {
                    sources.Add(new UserSubscriptionPlanSourcesItem { Type = "user", Id = u.Usr });
                    sub = new PlatformSubscription
                    {
                        Id = "sub_1", Plan = "standard", Status = "active", Interval = "month",
                        CurrentPeriodStart = DateTimeOffset.UtcNow.AddDays(-10).ToString("O"),
                        CurrentPeriodEnd = DateTimeOffset.UtcNow.AddDays(20).ToString("O"),
                        CancelAtPeriodEnd = false, UnitAmount = 500, Currency = "usd",
                    };
                }
            }
            return FakeHttp.Json(new UserSubscription { UserId = u.Usr, Plan = u.Plan, PlanSources = sources, Subscription = sub });
        });
        app.MapPost("/v1/me/subscription/portal", async (HttpContext ctx) =>
        {
            PlatformUser(ctx);
            var body = await FakeHttp.BodyAsync(ctx);
            var ret = body.Str("return_url");
            if (string.IsNullOrEmpty(ret)) throw FakeHttp.Validation("return_url", "Required.");
            return FakeHttp.Json(new RedirectSession
            {
                Url = "https://billing.substratalapps.com/p/session_" + Guid.NewGuid().ToString("N")[..12] + "?return=" + Uri.EscapeDataString(ret),
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30).ToString("O"),
            }, 201);
        });

        // ── Deletion (always needs step-up) ──
        app.MapPost("/v1/me/deletion", (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            CoreEndpoints.RequireStepUp(u);
            var now = DateTimeOffset.UtcNow;
            var request = new ErasureRequest { UserId = u.Usr, Status = "scheduled", RequestedAt = now.ToString("O"), ScheduledFor = now.AddDays(7).ToString("O") };
            store.For(u).Deletion = request;
            return FakeHttp.Json(request, 202);
        });
        app.MapDelete("/v1/me/deletion", (HttpContext ctx) =>
        {
            var u = PlatformUser(ctx);
            if (store.For(u).Deletion is null) throw FakeHttp.NotFound("No deletion is scheduled.");
            store.For(u).Deletion = null;
            return FakeHttp.NoContent();
        });

        // ── Push devices (no Windows provider yet) ──
        app.MapGet("/v1/me/devices", (HttpContext ctx) =>
        {
            PlatformUser(ctx);
            return FakeHttp.Json(new { data = Array.Empty<object>(), page = new { next_cursor = (string?)null, has_more = false } });
        });
    }
}
