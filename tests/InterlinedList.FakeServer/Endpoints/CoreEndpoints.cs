using System.Text.Json;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints;

/// <summary>Auth, the signed-in person, limits, settings, media, jobs and realtime tickets.</summary>
public static class CoreEndpoints
{
    public static FakeUser? TryUser(HttpContext ctx, FakeServerHost host)
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        var token = auth["Bearer ".Length..];
        lock (host.State.Gate)
        {
            var t = host.State.Tokens.FirstOrDefault(x => x.Access == token);
            if (t is null || t.Revoked || t.ExpiresAt < DateTimeOffset.UtcNow) return null;
            return host.State.Users.FirstOrDefault(u => u.Id == t.UserId);
        }
    }

    /// <summary>The signed-in user, or 401 unauthenticated.</summary>
    public static FakeUser User(this HttpContext ctx, FakeServerHost host) =>
        TryUser(ctx, host) ?? throw new FakeHttpException(401, "unauthenticated", "Sign in again.");

    /// <summary>The signed-in user, who must be able to write (verified, active standing).</summary>
    public static FakeUser Writer(this HttpContext ctx, FakeServerHost host)
    {
        var u = ctx.User(host);
        if (u.Standing != "active") throw new FakeHttpException(403, "standing_restricted", "Your account is restricted.");
        return u;
    }

    public static void RequireStepUp(FakeUser user)
    {
        if (user.SteppedUpUntil is null || user.SteppedUpUntil < DateTimeOffset.UtcNow)
            throw new FakeHttpException(403, "reauthentication_required", "Confirm it's you.");
    }

    public static Me MeOf(FakeUser u, FakeServerHost host) => new()
    {
        Id = u.Id,
        Handle = u.Handle ?? "",
        DisplayName = u.DisplayName,
        AvatarUrl = u.AvatarUrl,
        HeaderUrl = u.HeaderUrl,
        Bio = u.Bio,
        Pronouns = u.Pronouns,
        LocationLabel = u.Location,
        Links = u.Links.Select(l => new MeLinksItem { Url = l.Url, Label = l.Label }).ToList(),
        Pinned = u.Pinned.Select(p => new MePinnedItem { Type = p.Type, Id = p.Id }).ToList(),
        IsPrivate = u.IsPrivate,
        Counts = new MeCounts(),
        CreatedAt = u.CreatedAt,
        SubstratalUserId = u.Usr,
        EmailVerified = u.EmailVerified,
        Access = "active",
        Plan = u.Plan,
        Standing = u.Standing,
        Timezone = u.GlobalSettings["timezone"] as string,
        Locale = u.GlobalSettings["locale"] as string,
        Theme = u.GlobalSettings["theme"] as string,
        NeedsHandle = u.Handle is null,
        HandleChangeAvailableAt = u.HandleChangedAt?.AddDays(30).ToString("O"),
        TermsVersion = "1",
        AcceptedTermsVersion = "1",
        Settings = new MeSettings { IsPrivate = u.IsPrivate, DmPolicy = "mutuals", MentionPolicy = "anyone", Discoverable = true },
    };

    public static UserMini MiniOf(FakeUser u) => new()
    {
        Id = u.Id, Handle = u.Handle ?? "", DisplayName = u.DisplayName,
    };

    public static Capabilities CapabilitiesOf(FakeUser u, FakeServerHost host)
    {
        var writable = u.Standing == "active";
        var verified = u.EmailVerified;
        string? Deny(bool allowed, string reason) => allowed ? null : reason;
        string? WriteDenial() => !writable ? "standing_restricted" : !verified ? "email_unverified" : null;
        var listsFull = u.Plan == "free" && host.State.ListCount(u) >= 1;
        var docsFull = u.Plan == "free" && host.State.DocumentCount(u) >= 5;
        var w = WriteDenial();
        return new Capabilities
        {
            Access = "active",
            Plan = u.Plan,
            Standing = u.Standing,
            EmailVerified = verified,
            Roles = ["member"],
            Permissions = ["use"],
            Limits = LimitsOf(),
            Can = new CapabilitiesCan
            {
                ReadApp = true,
                PostMessage = w is null, Reply = w is null, Push = w is null, Dig = writable, Bookmark = true,
                Follow = writable, BlockMute = true, Report = true, SendDm = w is null, UploadMedia = writable,
                EditProfile = writable, CreateList = writable && !listsFull, EditList = writable,
                CreateDocument = writable && !docsFull, EditDocument = writable, Comment = w is null,
                Share = writable, PublishBlog = w is null, Syndicate = w is null, UseAi = u.Plan == "standard",
                ExportData = true, ManageTokens = true, ManageWebhooks = true,
            },
            Denials = new CapabilitiesDenials
            {
                PostMessage = w, Reply = w, Push = w, Comment = w, PublishBlog = w, Syndicate = w, SendDm = w,
                CreateList = Deny(writable && !listsFull, writable ? "limit_reached" : "standing_restricted"),
                CreateDocument = Deny(writable && !docsFull, writable ? "limit_reached" : "standing_restricted"),
                UseAi = Deny(u.Plan == "standard", "plan_required"),
            },
        };
    }

    public static Limits LimitsOf() => new()
    {
        MessageLength = new LimitsMessageLength { SoftDefault = 666, SoftMin = 100, HardMax = 5000 },
        ImagesPerMessage = 8, VideosPerMessage = 1, VideoMaxBytes = 100_000_000, VideoMaxSeconds = 180,
        ImageMaxBytes = 20_000_000, AltTextMaxChars = 1500, ContentWarningMaxChars = 200, ExtraTagsPerMessage = 10,
        TagMaxChars = 64, TagsPerResource = 10, DmLength = 10_000, DmImages = 8, DmEditWindowMinutes = 15,
        GroupDmMaxParticipants = 32, RowsPerList = 50_000, RowsPerBatch = 500, DocumentMaxBytes = 2_000_000,
        DocumentUpdateBatchMaxBytes = 262_144, AiActionsPerDay = 50, AiMonthlyBudgetUsd = 5,
        PendingScheduledMessages = 500, FreePlan = new LimitsFreePlan(), ApiTokens = 20, OutboundWebhooks = 5,
        PostsPerHour = 30, PostsPerDay = 300, MediaStorageBytes = 10_000_000_000, BioMaxChars = 500,
        ProfileLinks = 4, PinnedItems = 3, HandleChangeIntervalDays = 30, ThreadDepth = 6,
        FolderNameMaxChars = 80, FolderDepth = 8, AccountsPerBrowser = 5, PushDevices = 10,
        NotificationTray = new LimitsNotificationTray(), PageSize = new LimitsPageSize(),
    };

    public static Settings SettingsOf(FakeUser u)
    {
        var json = JsonSerializer.Serialize(u.AppSettings, Core.Json.IlJson.Options);
        var overrides = Core.Json.IlJson.Deserialize<AppSettings>(json)!;
        var resolved = Core.Json.IlJson.Deserialize<AppSettings>(json)!;
        resolved.DefaultVisibility ??= "public";
        resolved.MessagesPerPage ??= 20;
        resolved.MessageSoftLimit ??= 666;
        resolved.LinkPreviews ??= true;
        resolved.Autoplay ??= true;
        resolved.ReducedMotion ??= "system";
        resolved.DefaultTimelineTab ??= "following";
        resolved.RememberTimelineTab ??= false;
        resolved.ShowRepliesInTimeline ??= false;
        resolved.DigestHour ??= 8;
        resolved.PrivateAccount = u.IsPrivate;
        resolved.DmPolicy ??= "mutuals";
        resolved.MentionPolicy ??= "anyone";
        resolved.Discoverable ??= true;
        resolved.Noindex ??= false;
        resolved.DefaultSyndicationTargets ??= new List<string>();
        return new Settings
        {
            Resolved = resolved,
            Overrides = overrides,
            Global = new GlobalSettings
            {
                Locale = u.GlobalSettings["locale"] as string,
                Timezone = u.GlobalSettings["timezone"] as string ?? "UTC",
                Theme = u.GlobalSettings["theme"] as string,
            },
            Projected = new ProjectedSettings
            {
                IsPrivate = u.IsPrivate,
                DmPolicy = resolved.DmPolicy ?? "mutuals",
                MentionPolicy = resolved.MentionPolicy ?? "anyone",
                Discoverable = resolved.Discoverable ?? true,
                Noindex = resolved.Noindex ?? false,
                ShowRepliesInTimeline = resolved.ShowRepliesInTimeline ?? false,
                MessageSoftLimit = resolved.MessageSoftLimit,
            },
        };
    }

    private static object SignedIn(FakeUser u, FakeToken t, FakeServerHost host) => new
    {
        access = "active",
        token = t.Access,
        refresh_token = t.Refresh,
        token_type = "Bearer",
        expires_at = t.ExpiresAt.ToString("O"),
        needs_handle = u.Handle is null,
        me = MeOf(u, host),
    };

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;

        // ── Auth ──
        app.MapPost("/v1/auth/login", async (HttpContext ctx) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var email = body.Str("email") ?? "";
            var password = body.Str("password") ?? "";
            FakeUser? user;
            lock (state.Gate) user = state.Users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
            if (user is null || user.Password != password)
                throw new FakeHttpException(401, "invalid_credentials", "That email and password don't match.");
            if (user.Standing == "banned")
                return FakeHttp.Json(new { access = "none", reason = "banned", help_url = "https://interlinedlist.com/help/moderation" });
            if (user.MfaCode is not null)
            {
                var ticket = "mfa_" + Guid.NewGuid().ToString("N");
                state.Store<MfaTickets>().Tickets[ticket] = user.Id;
                return FakeHttp.Json(new { mfa_required = true, mfa_ticket = ticket, methods = new[] { "totp", "recovery_code" }, expires_in = 300 });
            }
            return FakeHttp.Json(SignedIn(user, state.IssueToken(user), host));
        });

        app.MapPost("/v1/auth/mfa/verify", async (HttpContext ctx) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var ticket = body.Str("mfa_ticket") ?? "";
            if (!state.Store<MfaTickets>().Tickets.TryGetValue(ticket, out var userId))
                throw new FakeHttpException(401, "mfa_ticket_invalid", "Start signing in again.");
            var user = state.UserById(userId)!;
            var code = body.Str("code");
            var recovery = body.Str("recovery_code");
            if (code != user.MfaCode && recovery != "recovery-code-1")
                throw new FakeHttpException(401, "invalid_code", "That code isn't right.");
            state.Store<MfaTickets>().Tickets.Remove(ticket);
            return FakeHttp.Json(SignedIn(user, state.IssueToken(user), host));
        });

        app.MapPost("/v1/auth/signup", async (HttpContext ctx) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var email = body.Str("email") ?? "";
            lock (state.Gate)
                if (state.Users.Any(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)))
                    throw FakeHttp.Validation("email", "An account already uses this email.");
            var password = body.Str("password") ?? "";
            if (password.Length < 12) throw FakeHttp.Validation("password", "Use at least 12 characters.");
            var user = state.AddUser(email, password, null!, body.Str("display_name") ?? "");
            user.Handle = null;
            user.EmailVerified = false;
            var t = state.IssueToken(user);
            return FakeHttp.Json(SignedIn(user, t, host), 201);
        });

        app.MapPost("/v1/auth/refresh", async (HttpContext ctx) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var refresh = body.Str("refresh_token");
            FakeToken? t;
            lock (state.Gate) t = state.Tokens.FirstOrDefault(x => x.Refresh == refresh);
            if (t is null || t.Revoked || t.RefreshUsed) throw new FakeHttpException(401, "unauthenticated", "Sign in again.");
            t.RefreshUsed = true;
            t.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1); // ends the old access token at once
            var user = state.UserById(t.UserId)!;
            if (user.Standing == "lapsed") throw new FakeHttpException(401, "subscription_required", "Your access has ended.");
            var fresh = state.IssueToken(user);
            return FakeHttp.Json(new { token = fresh.Access, refresh_token = fresh.Refresh, token_type = "Bearer", expires_at = fresh.ExpiresAt.ToString("O") });
        });

        app.MapPost("/v1/auth/logout", async (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var all = body.ValueKind == JsonValueKind.Object && body.Bool("all_sessions") == true;
            var token = ctx.Request.Headers.Authorization.ToString()["Bearer ".Length..];
            lock (state.Gate)
                foreach (var t in state.Tokens.Where(t => t.UserId == user.Id && (all || t.Access == token))) t.Revoked = true;
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/auth/access", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            return FakeHttp.Json(new { access = "active", subscribe_url = "https://interlinedlist.com/pricing", needs_handle = u.Handle is null });
        });

        app.MapPost("/v1/auth/password/forgot", () => FakeHttp.Json(new { status = "sent" }, 202));
        app.MapPost("/v1/auth/password/reset", async (HttpContext ctx) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Str("token") != "reset-token") throw new FakeHttpException(400, "invalid_token", "This link has expired.");
            return FakeHttp.NoContent();
        });
        app.MapPost("/v1/auth/email/verify", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Str("token") != "verify-token") throw new FakeHttpException(400, "invalid_token", "This link has expired.");
            u.EmailVerified = true;
            return FakeHttp.NoContent();
        });
        app.MapPost("/v1/auth/email/verify/resend", (HttpContext ctx) => { ctx.User(host); return FakeHttp.NoContent(); });
        app.MapPost("/v1/auth/reauthenticate", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            if (u.MfaCode is null) throw new FakeHttpException(409, "mfa_not_enabled", "Turn on two-factor authentication first.");
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Str("code") != u.MfaCode && body.Str("recovery_code") != "recovery-code-1")
                throw new FakeHttpException(401, "invalid_code", "That code isn't right.");
            u.SteppedUpUntil = DateTimeOffset.UtcNow.AddMinutes(10);
            return FakeHttp.Json(new { reauthenticated = true, expires_at = u.SteppedUpUntil.Value.ToString("O") });
        });

        // ── Me ──
        app.MapGet("/v1/me", (HttpContext ctx) => FakeHttp.Json(MeOf(ctx.User(host), host)));
        app.MapGet("/v1/me/capabilities", (HttpContext ctx) => FakeHttp.Json(CapabilitiesOf(ctx.User(host), host)));
        app.MapGet("/v1/me/plan", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            return FakeHttp.Json(new PlanStatus
            {
                Plan = u.Plan,
                Ai = u.Plan == "standard",
                UpgradeUrl = u.Plan == "standard" ? null : "https://interlinedlist.com/upgrade",
                FreeLimits = new PlanStatusFreeLimits { Lists = 1, Documents = 5, ScheduledMessages = 2 },
                Usage = new PlanStatusUsage { Lists = state.ListCount(u), Documents = state.DocumentCount(u), ScheduledMessages = state.ScheduledCount(u) },
            });
        });
        app.MapGet("/v1/limits", () => FakeHttp.Json(new PublicLimits { Limits = LimitsOf(), MediaFormats = new MediaFormats() }));
        app.MapGet("/v1/ai/status", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            return FakeHttp.Json(new AiStatus
            {
                Enabled = u.Plan == "standard",
                Reason = u.Plan == "standard" ? null : "plan_required",
                RemainingToday = 50,
                ActionsPerDay = 50,
                Features = u.Plan == "standard" ? ["generate_list", "suggest_tags"] : [],
            });
        });
        app.MapGet("/v1/me/settings", (HttpContext ctx) => FakeHttp.Json(SettingsOf(ctx.User(host))));
        app.MapPatch("/v1/me/settings", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            // locale, timezone and theme are SubstratalApps account settings (D-77): refused, nothing saved.
            var owned = body.EnumerateObject().Select(p => p.Name).Where(n => n is "locale" or "timezone" or "theme").ToList();
            if (owned.Count > 0)
                throw new FakeHttpException(422, "platform_owned", "Change language, time zone and theme in your SubstratalApps account.",
                    new { fields = owned.ToDictionary(n => n, _ => "platform_owned") });
            foreach (var p in body.EnumerateObject())
            {
                object? value = p.Value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number => p.Value.GetInt64(),
                    _ => p.Value.Clone(),
                };
                if (p.Name == "is_private") { u.IsPrivate = value is true; continue; }
                if (p.Name == "message_soft_limit" && value is long l && (l < 100 || l > 5000))
                    throw FakeHttp.Validation("message_soft_limit", "Use 100 to 5,000.");
                if (value is null) u.AppSettings.Remove(p.Name); else u.AppSettings[p.Name] = value;
            }
            return FakeHttp.Json(SettingsOf(u));
        });
        app.MapPatch("/v1/me/profile", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            // The display name belongs to the SubstratalApps account (D-77).
            if (body.Has("display_name"))
                throw new FakeHttpException(422, "platform_owned", "Change your display name in your SubstratalApps account.",
                    new { fields = new Dictionary<string, string> { ["display_name"] = "platform_owned" } });
            if (body.Has("bio"))
            {
                var bio = body.Str("bio");
                if (bio?.Length > 500) throw FakeHttp.Validation("bio", "Up to 500 characters.");
                u.Bio = bio;
            }
            if (body.Has("header_media_id"))
            {
                var headerId = body.Str("header_media_id");
                if (headerId is null) u.HeaderUrl = null;
                else if (state.Store<MediaStore>().Items.TryGetValue(headerId, out var header) && header.Media.Status == "ready")
                    u.HeaderUrl = header.Media.Url;
                else throw FakeHttp.Validation("header_media_id", "Upload the header first.");
            }
            if (body.Has("pronouns")) u.Pronouns = body.Str("pronouns");
            if (body.Has("location_label")) u.Location = body.Str("location_label");
            if (body.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Array)
            {
                u.Links.Clear();
                foreach (var l in links.EnumerateArray()) u.Links.Add((l.Str("url")!, l.Str("label")));
            }
            if (body.TryGetProperty("pinned", out var pinned) && pinned.ValueKind == JsonValueKind.Array)
            {
                u.Pinned.Clear();
                foreach (var p in pinned.EnumerateArray()) u.Pinned.Add((p.Str("type")!, p.Str("id")!));
            }
            return FakeHttp.Json(MeOf(u, host));
        });
        app.MapGet("/v1/handles/{handle}/availability", (string handle) =>
        {
            var taken = state.UserByHandle(handle) is not null || handle is "admin" or "support";
            return FakeHttp.Json(new { handle, available = !taken, reason = taken ? "taken" : null });
        });
        app.MapPut("/v1/me/handle", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var handle = (body.Str("handle") ?? "").ToLowerInvariant();
            if (state.UserByHandle(handle) is { } other && other != u)
                throw new FakeHttpException(409, "handle_taken", "That handle is taken.");
            if (u.Handle is not null && u.HandleChangedAt is { } changed && changed.AddDays(30) > DateTimeOffset.UtcNow)
                throw new FakeHttpException(429, "rate_limited", "You can change your handle once every 30 days.", null, 3600);
            if (u.Handle is not null) u.HandleChangedAt = DateTimeOffset.UtcNow;
            u.Handle = handle;
            return FakeHttp.Json(MeOf(u, host));
        });

        // ── Realtime ──
        app.MapPost("/v1/realtime/ticket", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var requested = body.ValueKind == JsonValueKind.Object ? body.StrList("channels") : new List<string>();
            var channels = new List<string> { "user/" + u.Usr, "feed/" + u.Usr, "msg/*" };
            var publish = new List<string>();
            foreach (var c in requested.Distinct().Take(50))
            {
                var ns = c.Split('/')[0];
                if (ns is not ("list" or "doc" or "dm")) continue;
                if (!state.CanSeeChannel(u, c)) continue;
                channels.Add(c);
                channels.Add(c + "/*");
                publish.Add(ns switch { "list" => c + "/presence", "doc" => c + "/awareness", _ => c + "/typing" });
            }
            var ticket = "t." + Guid.NewGuid().ToString("N");
            host.Realtime.Tickets[ticket] = (u.Id, channels, publish);
            var http = new Uri(host.BaseUrl, "/event");
            var ws = new UriBuilder(http) { Scheme = "ws", Path = "/event/realtime" }.Uri;
            return FakeHttp.Json(new
            {
                ticket,
                connect_ticket = "c." + ticket,
                endpoint = ws.ToString(),
                http_endpoint = http.ToString(),
                channels,
                publish,
                expires_at = DateTimeOffset.UtcNow.AddSeconds(state.TicketLifetimeSeconds).ToString("O"),
                expires_in = state.TicketLifetimeSeconds,
            });
        });

        // ── Media ──
        app.MapPost("/v1/media/uploads", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var id = FakeIds.New("md_");
            var media = new Media
            {
                Id = id,
                Kind = body.Str("kind") ?? "image",
                Purpose = body.Str("purpose") ?? "message",
                Status = "pending",
                Mime = body.Str("content_type") ?? "application/octet-stream",
                Bytes = body.Long("bytes") ?? 0,
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            state.Store<MediaStore>().Items[id] = (u.Id, media);
            return FakeHttp.Json(new
            {
                media_id = id,
                upload = new { url = new Uri(host.BaseUrl, "/fake-s3/upload").ToString(), fields = new Dictionary<string, string> { ["key"] = "raw/" + id, ["policy"] = "fake" } },
                expires_at = DateTimeOffset.UtcNow.AddMinutes(15).ToString("O"),
            }, 201);
        });
        app.MapPost("/fake-s3/upload", async (HttpContext ctx) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var key = form["key"].ToString();
            var id = key["raw/".Length..];
            if (!state.Store<MediaStore>().Items.TryGetValue(id, out var entry)) return Results.StatusCode(403);
            if (form.Files.Count != 1) return Results.StatusCode(400);
            var media = entry.Media;
            media.Status = media.Kind is "image" or "video" ? "ready" : "ready";
            media.Url = new Uri(host.BaseUrl, "/fake-media/" + id).ToString();
            media.PreviewUrl = media.Url;
            var owner = state.UserById(entry.OwnerId)!;
            if (media.Kind is "image" or "video") host.Realtime.PublishToUser(owner, "media.ready", new { id });
            return Results.StatusCode(204);
        });
        app.MapGet("/v1/media/{id}", (HttpContext ctx, string id) =>
        {
            ctx.User(host);
            return state.Store<MediaStore>().Items.TryGetValue(id, out var e) ? FakeHttp.Json(e.Media) : throw FakeHttp.NotFound();
        });
        app.MapPatch("/v1/media/{id}", async (HttpContext ctx, string id) =>
        {
            ctx.User(host);
            if (!state.Store<MediaStore>().Items.TryGetValue(id, out var e)) throw FakeHttp.NotFound();
            var body = await FakeHttp.BodyAsync(ctx);
            e.Media.AltText = body.Str("alt_text");
            return FakeHttp.Json(e.Media);
        });
        app.MapPost("/v1/media/{id}/alt-text:suggest", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            if (u.Plan != "standard") throw new FakeHttpException(403, "plan_required", "This needs Standard.");
            return FakeHttp.Json(new { alt_text = "A suggested description" });
        });
        app.MapPost("/v1/media/cookies", (HttpContext ctx) =>
        {
            ctx.User(host);
            return FakeHttp.Json(new { cookies = new Dictionary<string, string> { ["CloudFront-Policy"] = "p" }, expires_at = DateTimeOffset.UtcNow.AddHours(1).ToString("O") });
        });
        app.MapGet("/fake-media/{id}", () => Results.Bytes(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "image/png"));

        // ── Jobs ──
        app.MapPost("/v1/exports", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            if (string.IsNullOrEmpty(ctx.Request.Headers["Idempotency-Key"]))
                throw FakeHttp.Validation("Idempotency-Key", "Required.");
            var body = await FakeHttp.BodyAsync(ctx);
            var job = state.AddJob(u, "export", body.StrList("kinds"), body.Str("format") ?? "json", body.Str("scope") ?? "mine", host);
            return FakeHttp.Json(new { export_id = job.Id, status = job.Status }, 202);
        });
        app.MapGet("/v1/exports", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            return FakeHttp.Page(ctx, state.Store<JobStore>().Jobs.Where(j => j.Owner == u.Id && j.Kind == "export").Select(j => j.Job).Reverse());
        });
        app.MapGet("/v1/exports/counts", (HttpContext ctx) =>
        {
            ctx.User(host);
            return FakeHttp.Json(new { scope = ctx.Request.Query["scope"].ToString(), counts = new { messages = 3, lists = 1, list_rows = 10, documents = 2, follows = 1, bookmarks = 0, blog = 0 } });
        });
        app.MapGet("/v1/exports/{id}", (HttpContext ctx, string id) =>
        {
            ctx.User(host);
            var j = state.Store<JobStore>().Jobs.FirstOrDefault(x => x.Job.Id == id);
            if (j.Job is null) throw FakeHttp.NotFound();
            if (j.Job.Status == "ready") j.Job.DownloadUrl = new Uri(host.BaseUrl, $"/fake-download/{id}?sig={Guid.NewGuid():N}").ToString();
            return FakeHttp.Json(j.Job);
        });
        app.MapGet("/fake-download/{id}", (string id) => Results.Text("export " + id, "text/plain"));
        app.MapPost("/v1/imports", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var job = state.AddJob(u, "import", [body.Str("kind") ?? ""], "", "mine", host);
            state.ImportHandler?.Invoke(u, body.Str("kind") ?? "", body.Str("media_id") ?? "");
            return FakeHttp.Json(new { import_id = job.Id, status = job.Status }, 202);
        });
        app.MapGet("/v1/imports/{id}", (HttpContext ctx, string id) =>
        {
            ctx.User(host);
            var j = state.Store<JobStore>().Jobs.FirstOrDefault(x => x.Job.Id == id);
            if (j.Job is null) throw FakeHttp.NotFound();
            return FakeHttp.Json(j.Job);
        });
    }
}

public sealed class MfaTickets
{
    public Dictionary<string, string> Tickets { get; } = new();
}

public sealed class MediaStore
{
    public System.Collections.Concurrent.ConcurrentDictionary<string, (string OwnerId, Media Media)> Items { get; } = new();
}

public sealed class JobStore
{
    public List<(string Owner, string Kind, Job Job)> Jobs { get; } = new();
}
