using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using InterlinedList.Core.Text;
using InterlinedList.FakeServer.Endpoints.Messages;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints;

/// <summary>
/// Fake Messages endpoints (spec §6): compose with idempotency, edit with If-Match, threads,
/// digs, pushes, bookmarks, drafts, scheduled, cross-posting, tags, timeline and realtime hints.
/// </summary>
public static class MessagesEndpoints
{
    private const int FreeScheduledLimit = 2;

    public static MessageStore Store(this FakeServerHost host) => host.State.Store<MessageStore>();

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = host.Store();
        state.ScheduledCount = u =>
        {
            lock (store.Gate) return store.Messages.Values.Count(m => m.AuthorId == u.Id && m.Status == "scheduled");
        };

        MapCompose(app, host, store);
        MapMessage(app, host, store);
        MapEngagement(app, host, store);
        MapDraftsAndScheduled(app, host, store);
        MapCrossPosting(app, host, store);
        MapTimelineAndTags(app, host, store);
    }

    // ── Helpers ──

    private static Message View(FakeServerHost host, FakeMessage m, FakeUser? viewer) => host.Store().ToMessage(m, viewer, host.State);

    private static FakeMessage Visible(FakeServerHost host, string id, FakeUser? viewer)
    {
        var m = host.Store().Get(id);
        if (m is null || !MessageStore.CanSee(m, viewer)) throw FakeHttp.NotFound("That message doesn't exist.");
        return m;
    }

    private static FakeMessage Own(FakeServerHost host, string id, FakeUser user)
    {
        var m = host.Store().Get(id);
        if (m is null || m.AuthorId != user.Id || m.Status == "deleted") throw FakeHttp.NotFound("That message doesn't exist.");
        return m;
    }

    /// <summary>Posting needs an active standing and a verified email.</summary>
    private static FakeUser Poster(HttpContext ctx, FakeServerHost host)
    {
        var u = ctx.Writer(host);
        if (!u.EmailVerified) throw new FakeHttpException(403, "email_unverified", "Verify your email address to post.");
        return u;
    }

    private static long SoftLimit(FakeUser u) =>
        u.AppSettings.TryGetValue("message_soft_limit", out var v) && v is long l ? l : 666;

    private static void PublishTimelineNew(FakeServerHost host, FakeMessage m)
    {
        List<FakeUser> users;
        lock (host.State.Gate) users = host.State.Users.ToList();
        foreach (var u in users)
            host.Realtime.Publish("feed/" + u.Usr, "timeline.new", new { message_id = m.Id, author_id = m.AuthorId });
    }

    /// <summary>What happens when a message goes live: timeline hints, reply hints and cross-posts.</summary>
    private static void OnPublished(FakeServerHost host, FakeMessage m, FakeUser author)
    {
        m.Status = "published";
        m.PublishedAt ??= DateTimeOffset.UtcNow;
        m.ScheduledAt = null;
        if (m.Kind == "reply" && m.ParentId is { } parent)
        {
            host.Realtime.Publish("msg/" + parent, "reply.created", null, m.Id);
        }
        else if (m.Visibility != "private")
        {
            PublishTimelineNew(host, m);
        }
        if (m.SyndicationPlan.Count > 0 && m.Visibility == "public")
            StartCrossPosts(host, m, author, m.SyndicationPlan.Select(t => t.AccountId).ToList());
    }

    private static List<FakeSyndicationJob> StartCrossPosts(FakeServerHost host, FakeMessage m, FakeUser author, List<string> accountIds)
    {
        var store = host.Store();
        var integrations = store.IntegrationsOf(author.Id);
        var jobs = new List<FakeSyndicationJob>();
        foreach (var accountId in accountIds)
        {
            var account = integrations.FirstOrDefault(i => i.Id == accountId)
                          ?? throw FakeHttp.Validation("syndication.targets", "That account isn't connected.");
            var limit = account.CharLimit ?? DefaultLimit(account.Platform);
            var job = new FakeSyndicationJob
            {
                JobId = FakeIds.New("sj_"), MessageId = m.Id, OwnerId = author.Id, AccountId = accountId,
                Platform = account.Platform, Parts = MessageStore.Split(m.Content, limit).Count,
            };
            lock (store.Gate) store.Jobs.Add(job);
            jobs.Add(job);
            RunJob(host, job, author);
        }
        return jobs;
    }

    /// <summary>Finishes a cross-post shortly after, then sends <c>syndication.updated</c>.</summary>
    private static void RunJob(FakeServerHost host, FakeSyndicationJob job, FakeUser owner)
    {
        var store = host.Store();
        _ = Task.Run(async () =>
        {
            await Task.Delay(store.WorkDelay);
            lock (store.Gate)
            {
                var failing = job.Op == "delete" ? store.FailingDeletePlatforms.Contains(job.Platform) : store.FailingPlatforms.Contains(job.Platform);
                job.Status = failing ? "failed" : "posted";
                job.ErrorCode = failing ? "remote_error" : null;
                job.ExternalUrl = failing || job.Op == "delete" ? job.ExternalUrl : $"https://{job.Platform}.example/{job.MessageId}";
                job.UpdatedAt = DateTimeOffset.UtcNow;
            }
            host.Realtime.PublishToUser(owner, "syndication.updated", new
            {
                message_id = job.MessageId, job_id = job.JobId, account_id = job.AccountId, platform = job.Platform,
                status = job.Status, error_code = job.ErrorCode, url = job.ExternalUrl,
            });
        });
    }

    private static long DefaultLimit(string platform) => platform switch
    {
        "mastodon" => 500, "bluesky" => 300, "linkedin" => 3000, "x" => 280, _ => 500,
    };

    private static DateTimeOffset? Time(JsonElement body, string name) =>
        body.Str(name) is { } s ? DateTimeOffset.Parse(s, CultureInfo.InvariantCulture) : null;

    private static List<(string AccountId, string? TargetRef)>? Targets(JsonElement body)
    {
        if (!body.TryGetProperty("syndication", out var syn) || syn.ValueKind != JsonValueKind.Object) return null;
        if (!syn.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Array) return new();
        return targets.EnumerateArray().Select(t => (t.Str("account_id") ?? "", t.Str("target_ref"))).ToList();
    }

    /// <summary>Validates and applies the shared compose/draft fields to a message.</summary>
    private static void ApplyFields(FakeServerHost host, FakeMessage m, JsonElement body, FakeUser user, bool publishing)
    {
        if (body.Has("content")) m.Content = body.Str("content") ?? "";
        if (MessageText.Length(m.Content) > SoftLimit(user))
            throw FakeHttp.Validation("content", $"Up to {SoftLimit(user)} characters.");
        if (body.Has("content_warning"))
        {
            var cw = body.Str("content_warning");
            if (cw?.Length > 200) throw FakeHttp.Validation("content_warning", "Up to 200 characters.");
            m.ContentWarning = string.IsNullOrWhiteSpace(cw) ? null : cw;
        }
        if (body.Has("tags"))
        {
            var tags = body.StrList("tags");
            if (tags.Count > 10) throw FakeHttp.Validation("tags", "Up to 10 extra tags.");
            m.ExtraTags = tags;
        }
        if (body.Str("visibility") is { } v)
        {
            if (v is not ("public" or "followers" or "private")) throw FakeHttp.Validation("visibility", "Choose public, followers or private.");
            m.Visibility = v;
        }
        if (body.Str("kind") is { } kind) m.Kind = kind;
        if (body.Has("parent_id")) m.ParentId = body.Str("parent_id");
        if (body.Has("subject_id")) m.SubjectId = body.Str("subject_id");
        if (body.Bool("link_preview") is { } lp) m.LinkPreview = lp;
        if (body.Has("media_ids"))
        {
            var ids = body.StrList("media_ids");
            if (ids.Count > 8) throw FakeHttp.Validation("media_ids", "Up to 8 images or 1 video.");
            var media = host.State.Store<MediaStore>();
            foreach (var id in ids)
            {
                if (!media.Items.TryGetValue(id, out var e) || e.OwnerId != user.Id) throw FakeHttp.Validation("media_ids", "Unknown media.");
                if (publishing && e.Media.Status != "ready") throw new FakeHttpException(409, "media_not_ready", "Wait until the upload has finished processing.");
            }
            m.MediaIds = ids;
        }
        if (Targets(body) is { } targets) m.SyndicationPlan = targets;
        if (body.TryGetProperty("syndication", out var syn) && syn.ValueKind == JsonValueKind.Object)
            m.LinkedinFirstComment = syn.Bool("linkedin_link_as_first_comment") ?? false;

        if (m.Kind == "reply")
        {
            var parent = m.ParentId is null ? null : host.Store().Get(m.ParentId);
            if (parent is null || parent.Status != "published") throw FakeHttp.NotFound("The message you're replying to is gone.");
            m.RootId = parent.RootId ?? parent.Id;
        }
        if (m.Kind == "quote")
        {
            var subject = m.SubjectId is null ? null : host.Store().Get(m.SubjectId);
            if (subject is null || subject.Status != "published") throw FakeHttp.NotFound("The message you're quoting is gone.");
            if (publishing && subject.Visibility != "public") throw FakeHttp.Validation("subject_id", "Only public messages can be quoted.");
        }
        if (publishing && m.SyndicationPlan.Count > 0 && m.Visibility != "public")
            throw FakeHttp.Validation("syndication", "Only public messages can be cross-posted.");
    }

    private static void CheckSchedule(FakeServerHost host, FakeUser user, FakeMessage m, DateTimeOffset when)
    {
        if (m.Kind == "reply") throw FakeHttp.Validation("scheduled_at", "Replies can't be scheduled.");
        if (when < DateTimeOffset.UtcNow.AddSeconds(30)) throw FakeHttp.Validation("scheduled_at", "must_be_future");
        if (when > DateTimeOffset.UtcNow.AddDays(366)) throw FakeHttp.Validation("scheduled_at", "too_far");
        if (user.Plan == "free" && host.State.ScheduledCount(user) >= FreeScheduledLimit)
            throw new FakeHttpException(403, "limit_reached", $"The Free plan can keep {FreeScheduledLimit} scheduled messages. Upgrade to Standard to schedule more.");
    }

    private static IResult Raw(int status, string body, bool replayed, string? etag = null) => new RawJsonResult(status, body, replayed, etag);

    private sealed class RawJsonResult(int status, string body, bool replayed, string? etag) : IResult
    {
        public async Task ExecuteAsync(HttpContext ctx)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            if (replayed) ctx.Response.Headers["Idempotent-Replayed"] = "true";
            if (etag is not null) ctx.Response.Headers.ETag = etag;
            await ctx.Response.WriteAsync(body, Encoding.UTF8);
        }
    }

    // ── Compose ──

    private static void MapCompose(WebApplication app, FakeServerHost host, MessageStore store)
    {
        app.MapPost("/v1/messages", async (HttpContext ctx) =>
        {
            var user = Poster(ctx, host);
            var key = ctx.Request.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrEmpty(key)) throw FakeHttp.Validation("Idempotency-Key", "Required.");
            var raw = (await FakeHttp.BodyAsync(ctx)).GetRawText();
            var cacheKey = $"POST /v1/messages {user.Id} {key}";
            lock (host.State.Gate)
            {
                if (host.State.IdempotencyCache.TryGetValue(cacheKey, out var cached))
                {
                    var (status, cachedBody) = cached;
                    if (!cachedBody.StartsWith(raw.GetHashCode().ToString(CultureInfo.InvariantCulture) + "\n", StringComparison.Ordinal))
                        throw new FakeHttpException(422, "idempotency_key_reused", "This key was used for a different message.");
                    return Raw(status, cachedBody[(cachedBody.IndexOf('\n') + 1)..], replayed: true);
                }
            }
            var body = JsonDocument.Parse(raw).RootElement;
            FakeMessage message;
            var draftId = body.Str("draft_id");
            if (draftId is not null)
            {
                message = store.Get(draftId) is { AuthorId: var owner } d && owner == user.Id ? d : throw FakeHttp.NotFound("That draft doesn't exist.");
                if (message.Status != "draft") throw new FakeHttpException(409, "invalid_state", "That draft was already published.");
            }
            else
            {
                message = new FakeMessage { Id = FakeIds.New("m_"), AuthorId = user.Id };
            }
            ApplyFields(host, message, body, user, publishing: true);
            if (message.Content.Trim().Length == 0 && message.MediaIds.Count == 0)
                throw FakeHttp.Validation("content", "Write something or attach media.");
            var scheduled = Time(body, "scheduled_at");
            if (scheduled is { } when) CheckSchedule(host, user, message, when);

            lock (store.Gate)
            {
                if (draftId is null) store.Add(message);
                else message.Seq = store.NextSeq();
                message.CreatedAt = DateTimeOffset.UtcNow;
            }
            if (scheduled is { } at)
            {
                message.Status = "scheduled";
                message.ScheduledAt = at;
            }
            else
            {
                OnPublished(host, message, user);
            }
            var json = JsonSerializer.Serialize(View(host, message, user), IlJson.Options);
            lock (host.State.Gate) host.State.IdempotencyCache[cacheKey] = (201, raw.GetHashCode().ToString(CultureInfo.InvariantCulture) + "\n" + json);
            if (store.LoseNextComposeResponse)
            {
                store.LoseNextComposeResponse = false;
                throw new FakeHttpException(503, "unavailable", "InterlinedList is busy. Try again.");
            }
            return Raw(201, json, replayed: false, FakeHttp.ETag(message.Version));
        });

        app.MapPost("/v1/messages:split-preview", async (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var content = body.Str("content") ?? "";
            var integrations = store.IntegrationsOf(user.Id);
            var targets = new List<SplitPreviewTargetsItem>();
            foreach (var id in body.StrList("account_ids"))
            {
                var account = integrations.FirstOrDefault(i => i.Id == id) ?? throw FakeHttp.Validation("account_ids", "Unknown account.");
                var limit = account.CharLimit ?? DefaultLimit(account.Platform);
                var parts = MessageStore.Split(content, limit);
                targets.Add(new SplitPreviewTargetsItem { AccountId = id, Platform = account.Platform, Limit = limit, Length = content.Trim().Length, Parts = parts, PartCount = parts.Count });
            }
            foreach (var platform in body.StrList("platforms"))
            {
                var limit = DefaultLimit(platform);
                var parts = MessageStore.Split(content, limit);
                targets.Add(new SplitPreviewTargetsItem { Platform = platform, Limit = limit, Length = content.Trim().Length, Parts = parts, PartCount = parts.Count });
            }
            return FakeHttp.Json(new SplitPreview { Targets = targets });
        });
    }

    // ── One message ──

    private static void MapMessage(WebApplication app, FakeServerHost host, MessageStore store)
    {
        app.MapGet("/v1/messages/{id}", (HttpContext ctx, string id) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var m = Visible(host, id, viewer);
            if (m.Status == "deleted") throw new FakeHttpException(410, "gone", "This message was deleted.");
            return FakeHttp.Json(View(host, m, viewer), 200, FakeHttp.ETag(m.Version));
        });

        app.MapPatch("/v1/messages/{id}", async (HttpContext ctx, string id) =>
        {
            var user = ctx.Writer(host);
            var m = Own(host, id, user);
            if (m.Kind == "push") throw FakeHttp.Validation("kind", "Pushes can't be edited.");
            FakeHttp.CheckIfMatch(ctx, m.Version);
            var body = await FakeHttp.BodyAsync(ctx);
            lock (store.Gate)
            {
                if (body.Str("visibility") is { } v && m.Status == "published" && MessageStore.Rank(v) < MessageStore.Rank(m.Visibility))
                    throw new FakeHttpException(422, "validation_failed", "Visibility can only narrow.",
                        new { fields = new Dictionary<string, string> { ["visibility"] = "can_only_narrow" } });
                if ((body.Has("scheduled_at") || body.Has("syndication")) && m.Status != "scheduled")
                    throw new FakeHttpException(422, "validation_failed", "Only scheduled messages can change time or targets.",
                        new { fields = new Dictionary<string, string> { ["scheduled_at"] = "not_scheduled" } });
                var before = (m.Content, m.ContentWarning);
                var editedAt = m.EditedAt ?? m.PublishedAt ?? m.CreatedAt;
                ApplyFields(host, m, body, user, publishing: false);
                if (Time(body, "scheduled_at") is { } when)
                {
                    if (when < DateTimeOffset.UtcNow.AddSeconds(30)) throw FakeHttp.Validation("scheduled_at", "must_be_future");
                    m.ScheduledAt = when;
                }
                if (m.Status == "published" && (before.Content != m.Content || before.ContentWarning != m.ContentWarning))
                {
                    m.Edits.Insert(0, new MessageEditsDataItem
                    {
                        Id = FakeIds.New("me_"), Content = before.Content, ContentWarning = before.ContentWarning, EditedAt = editedAt.ToString("O"),
                    });
                    m.EditCount++;
                    m.EditedAt = DateTimeOffset.UtcNow;
                }
                m.Version++;
            }
            return FakeHttp.Json(View(host, m, user), 200, FakeHttp.ETag(m.Version));
        });

        app.MapDelete("/v1/messages/{id}", (HttpContext ctx, string id) =>
        {
            var user = ctx.User(host);
            var m = Own(host, id, user);
            List<FakeSyndicationJob> copies;
            lock (store.Gate)
            {
                m.Status = "deleted";
                m.Version++;
                store.Bookmarks.RemoveAll(b => b.MessageId == id);
                copies = store.Jobs.Where(j => j.MessageId == id && j.Op == "create" && j.Status == "posted").ToList();
            }
            // Copies on other networks are always deleted too.
            foreach (var copy in copies)
            {
                var job = new FakeSyndicationJob
                {
                    JobId = FakeIds.New("sj_"), MessageId = id, OwnerId = user.Id, AccountId = copy.AccountId,
                    Platform = copy.Platform, Op = "delete", ExternalUrl = copy.ExternalUrl,
                };
                lock (store.Gate) store.Jobs.Add(job);
                RunJob(host, job, user);
            }
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/messages/{id}/edits", (HttpContext ctx, string id) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var m = Visible(host, id, viewer);
            lock (store.Gate)
                return FakeHttp.Json(new MessageEdits
                {
                    Data = m.Edits.ToList(),
                    Current = new MessageEditsCurrent { Content = m.Content, EditedAt = (m.EditedAt ?? m.PublishedAt ?? m.CreatedAt).ToString("O") },
                });
        });

        app.MapGet("/v1/messages/{id}/thread", (HttpContext ctx, string id) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var m = Visible(host, id, viewer);
            if (m.Status == "deleted") throw new FakeHttpException(410, "gone", "This message was deleted.");
            var ancestors = new List<JsonNode?>();
            lock (store.Gate)
            {
                var parentId = m.ParentId;
                while (parentId is not null && store.Messages.GetValueOrDefault(parentId) is { } p)
                {
                    ancestors.Insert(0, p.Status == "deleted" || !MessageStore.CanSee(p, viewer)
                        ? new JsonObject { ["id"] = p.Id, ["deleted"] = true }
                        : MessageStore.Node(View(host, p, viewer)));
                    parentId = p.ParentId;
                }
            }
            var replies = new JsonArray();
            foreach (var r in ThreadReplies(host, id, viewer, 1)) replies.Add(r);
            return FakeHttp.Json(new JsonObject
            {
                ["ancestors"] = new JsonArray(ancestors.ToArray()),
                ["message"] = MessageStore.Node(View(host, m, viewer)),
                ["replies"] = replies,
            });
        });

        app.MapGet("/v1/messages/{id}/replies", (HttpContext ctx, string id) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            Visible(host, id, viewer);
            List<FakeMessage> replies;
            lock (store.Gate) replies = store.RepliesOf(id).Where(r => r.Status == "published" && MessageStore.CanSee(r, viewer)).ToList();
            return FakeHttp.Page(ctx, replies.Select(r => View(host, r, viewer)));
        });
    }

    /// <summary>Nested replies to depth 6; deeper levels are left out with <c>has_more_replies</c>.</summary>
    private static IEnumerable<JsonObject> ThreadReplies(FakeServerHost host, string parentId, FakeUser? viewer, int depth)
    {
        var store = host.Store();
        List<FakeMessage> children;
        lock (store.Gate) children = store.RepliesOf(parentId).Where(r => r.Status == "deleted" || MessageStore.CanSee(r, viewer)).ToList();
        foreach (var child in children)
        {
            bool hasChildren;
            lock (store.Gate) hasChildren = store.RepliesOf(child.Id).Any();
            var node = child.Status == "deleted"
                ? new JsonObject { ["id"] = child.Id, ["deleted"] = true }
                : MessageStore.Node(View(host, child, viewer));
            node["depth"] = depth;
            var nested = new JsonArray();
            if (depth < 6)
                foreach (var n in ThreadReplies(host, child.Id, viewer, depth + 1)) nested.Add(n);
            node["has_more_replies"] = depth >= 6 && hasChildren;
            node["replies"] = nested;
            yield return node;
        }
    }

    // ── Digs, pushes, bookmarks, reports ──

    private static void MapEngagement(WebApplication app, FakeServerHost host, MessageStore store)
    {
        IResult Dig(HttpContext ctx, string id, bool on)
        {
            var user = ctx.Writer(host);
            var m = Visible(host, id, user);
            long digs;
            lock (store.Gate)
            {
                if (on) store.Digs.Add((user.Id, id)); else store.Digs.Remove((user.Id, id));
                digs = store.Digs.Count(d => d.MessageId == id);
            }
            host.Realtime.Publish("msg/" + m.Id, "counts.updated", new { digs }, m.Id);
            return FakeHttp.Json(new DigState { Dug = on, Digs = digs });
        }
        app.MapPut("/v1/messages/{id}/dig", (HttpContext ctx, string id) => Dig(ctx, id, true));
        app.MapDelete("/v1/messages/{id}/dig", (HttpContext ctx, string id) => Dig(ctx, id, false));

        app.MapGet("/v1/messages/{id}/diggers", (HttpContext ctx, string id) =>
        {
            var user = ctx.User(host);
            Own(host, id, user);
            List<string> ids;
            lock (store.Gate) ids = store.Digs.Where(d => d.MessageId == id).Select(d => d.UserId).ToList();
            return FakeHttp.Page(ctx, ids.Select(u => CoreEndpoints.MiniOf(host.State.UserById(u)!)));
        });

        app.MapPost("/v1/messages/{id}/push", (HttpContext ctx, string id) =>
        {
            var user = Poster(ctx, host);
            var original = Visible(host, id, user);
            if (original.Kind == "push" && original.SubjectId is { } inner) original = Visible(host, inner, user);
            if (original.Visibility != "public" || original.Status != "published")
                throw FakeHttp.Validation("id", "Only public messages can be pushed.");
            lock (store.Gate)
            {
                if (store.Pushes.TryGetValue((user.Id, original.Id), out var existing))
                    return FakeHttp.Json(View(host, store.Messages[existing], user));
            }
            var push = store.Add(new FakeMessage
            {
                Id = FakeIds.New("m_"), AuthorId = user.Id, Kind = "push", SubjectId = original.Id, Visibility = "public",
                Status = "published", PublishedAt = DateTimeOffset.UtcNow,
            });
            lock (store.Gate) store.Pushes[(user.Id, original.Id)] = push.Id;
            PublishTimelineNew(host, push);
            return FakeHttp.Json(View(host, push, user), 201);
        });

        app.MapDelete("/v1/messages/{id}/push", (HttpContext ctx, string id) =>
        {
            var user = ctx.Writer(host);
            lock (store.Gate)
            {
                // Either the original or my push of it.
                if (store.Messages.GetValueOrDefault(id) is { Kind: "push", SubjectId: { } original } mine && mine.AuthorId == user.Id) id = original;
                if (store.Pushes.Remove((user.Id, id), out var pushId) && store.Messages.TryGetValue(pushId, out var push))
                    push.Status = "deleted";
            }
            return FakeHttp.NoContent();
        });

        app.MapPut("/v1/me/bookmarks/{messageId}", (HttpContext ctx, string messageId) =>
        {
            var user = ctx.User(host);
            Visible(host, messageId, user);
            lock (store.Gate)
                if (!store.Bookmarks.Any(b => b.UserId == user.Id && b.MessageId == messageId))
                    store.Bookmarks.Add((user.Id, messageId, DateTimeOffset.UtcNow));
            return FakeHttp.NoContent();
        });

        app.MapDelete("/v1/me/bookmarks/{messageId}", (HttpContext ctx, string messageId) =>
        {
            var user = ctx.User(host);
            lock (store.Gate) store.Bookmarks.RemoveAll(b => b.UserId == user.Id && b.MessageId == messageId);
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/me/bookmarks", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            List<FakeMessage> items;
            lock (store.Gate)
                items = store.Bookmarks.Where(b => b.UserId == user.Id).OrderByDescending(b => b.At)
                    .Select(b => store.Messages.GetValueOrDefault(b.MessageId)).Where(m => m is not null && m.Status == "published")
                    .Select(m => m!).ToList();
            return FakeHttp.Page(ctx, items.Select(m => View(host, m, user)));
        });

        app.MapPost("/v1/messages/{id}/report", async (HttpContext ctx, string id) =>
        {
            var user = ctx.User(host);
            var m = Visible(host, id, user);
            if (m.AuthorId == user.Id) throw FakeHttp.Validation("id", "You can't report your own message.");
            var body = await FakeHttp.BodyAsync(ctx);
            var reason = body.Str("reason");
            if (reason is not ("spam" or "harassment" or "misinformation" or "inappropriate" or "illegal" or "other"))
                throw FakeHttp.Validation("reason", "Choose a reason.");
            lock (store.Gate)
            {
                var updating = store.Reports.TryGetValue((user.Id, id), out var existing);
                var reportId = updating ? existing.ReportId : FakeIds.New("rp_");
                store.Reports[(user.Id, id)] = (reportId, reason, body.Str("detail"));
                return FakeHttp.Json(new ReportFiled { ReportId = reportId, Status = updating ? "updated" : "received" }, 201);
            }
        });

        app.MapGet("/v1/me/engagement", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            lock (store.Gate)
            {
                var mine = store.Messages.Values.Where(m => m.AuthorId == user.Id).Select(m => m.Id).ToHashSet();
                return FakeHttp.Json(new Engagement
                {
                    Window = ctx.Request.Query["window"].ToString() is { Length: > 0 } w ? w : "week",
                    Totals = new EngagementTotals
                    {
                        Digs = store.Digs.Count(d => mine.Contains(d.MessageId)),
                        Pushes = store.Pushes.Keys.Count(p => mine.Contains(p.MessageId)),
                        Replies = store.Messages.Values.Count(r => r.Kind == "reply" && r.ParentId is not null && mine.Contains(r.ParentId)),
                    },
                });
            }
        });
    }

    // ── Drafts and scheduled ──

    private static void MapDraftsAndScheduled(WebApplication app, FakeServerHost host, MessageStore store)
    {
        app.MapGet("/v1/me/drafts", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            List<FakeMessage> drafts;
            lock (store.Gate) drafts = store.Messages.Values.Where(m => m.AuthorId == user.Id && m.Status == "draft").OrderByDescending(m => m.Seq).ToList();
            return FakeHttp.Page(ctx, drafts.Select(m => View(host, m, user)));
        });

        app.MapPost("/v1/me/drafts", async (HttpContext ctx) =>
        {
            var user = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var draft = new FakeMessage { Id = FakeIds.New("m_"), AuthorId = user.Id, Status = "draft" };
            ApplyFields(host, draft, body, user, publishing: false);
            store.Add(draft);
            return FakeHttp.Json(View(host, draft, user), 201, FakeHttp.ETag(draft.Version));
        });

        app.MapPatch("/v1/me/drafts/{id}", async (HttpContext ctx, string id) =>
        {
            var user = ctx.Writer(host);
            var draft = Own(host, id, user);
            if (draft.Status != "draft") throw new FakeHttpException(409, "invalid_state", "That draft was already published.");
            var body = await FakeHttp.BodyAsync(ctx);
            lock (store.Gate)
            {
                ApplyFields(host, draft, body, user, publishing: false);
                draft.Version++;
            }
            return FakeHttp.Json(View(host, draft, user), 200, FakeHttp.ETag(draft.Version));
        });

        app.MapDelete("/v1/me/drafts/{id}", (HttpContext ctx, string id) =>
        {
            var user = ctx.User(host);
            var draft = Own(host, id, user);
            if (draft.Status != "draft") throw FakeHttp.NotFound("That draft doesn't exist.");
            lock (store.Gate) store.Messages.Remove(id);
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/me/drafts/{id}/publish", async (HttpContext ctx, string id) =>
        {
            var user = Poster(ctx, host);
            var draft = Own(host, id, user);
            if (draft.Status != "draft") throw new FakeHttpException(409, "invalid_state", "That draft was already published.");
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            if (draft.Content.Trim().Length == 0 && draft.MediaIds.Count == 0) throw FakeHttp.Validation("content", "Write something first.");
            var when = body.ValueKind == JsonValueKind.Object ? Time(body, "scheduled_at") : null;
            if (when is { } at)
            {
                CheckSchedule(host, user, draft, at);
                draft.Status = "scheduled";
                draft.ScheduledAt = at;
            }
            else
            {
                OnPublished(host, draft, user);
            }
            draft.Seq = store.NextSeq();
            return FakeHttp.Json(View(host, draft, user));
        });

        app.MapGet("/v1/me/scheduled", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            DateTimeOffset? from = DateTimeOffset.TryParse(ctx.Request.Query["from"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var f) ? f : null;
            DateTimeOffset? to = DateTimeOffset.TryParse(ctx.Request.Query["to"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
            List<FakeMessage> items;
            lock (store.Gate)
                items = store.Messages.Values.Where(m => m.AuthorId == user.Id && m.Status == "scheduled")
                    .Where(m => (from is null || m.ScheduledAt >= from) && (to is null || m.ScheduledAt < to))
                    .OrderBy(m => m.ScheduledAt).ToList();
            return FakeHttp.Page(ctx, items.Select(m => View(host, m, user)));
        });

        app.MapPost("/v1/messages/{id}/publish-now", (HttpContext ctx, string id) =>
        {
            var user = Poster(ctx, host);
            var m = Own(host, id, user);
            if (m.Status != "scheduled") throw new FakeHttpException(409, "invalid_state", "That message isn't scheduled.");
            m.PublishedAt = DateTimeOffset.UtcNow;
            m.Seq = store.NextSeq();
            OnPublished(host, m, user);
            return FakeHttp.Json(View(host, m, user));
        });

        app.MapPost("/v1/messages/{id}/unschedule", (HttpContext ctx, string id) =>
        {
            var user = ctx.Writer(host);
            var m = Own(host, id, user);
            if (m.Status != "scheduled") throw new FakeHttpException(409, "invalid_state", "That message isn't scheduled.");
            m.Status = "draft";
            m.ScheduledAt = null;
            m.Version++;
            return FakeHttp.Json(View(host, m, user));
        });

        app.MapGet("/v1/me/messages", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            List<FakeMessage> items;
            lock (store.Gate) items = store.Published().Where(m => m.AuthorId == user.Id).ToList();
            return FakeHttp.Page(ctx, items.Select(m => View(host, m, user)));
        });
    }

    // ── Cross-posting ──

    private static void MapCrossPosting(WebApplication app, FakeServerHost host, MessageStore store)
    {
        // Integrations belong to Settings; this is the fallback the composer reads when no other
        // fake maps the route (a lower priority avoids an ambiguous match).
        app.MapGet("/v1/integrations", (HttpContext ctx) => FakeHttp.DataList(store.IntegrationsOf(ctx.User(host).Id)))
            .WithOrder(1000);

        app.MapGet("/v1/messages/{id}/syndication", (HttpContext ctx, string id) =>
        {
            var user = ctx.User(host);
            Own(host, id, user);
            lock (store.Gate) return FakeHttp.DataList(store.Jobs.Where(j => j.MessageId == id && !j.Dismissed).Select(MessageStore.JobOf).ToList());
        });

        app.MapPost("/v1/messages/{id}/syndication/{jobId}/retry", (HttpContext ctx, string id, string jobId) =>
        {
            var user = ctx.User(host);
            var m = store.Get(id);
            if (m is null || m.AuthorId != user.Id) throw FakeHttp.NotFound();
            FakeSyndicationJob job;
            lock (store.Gate)
            {
                job = store.Jobs.FirstOrDefault(j => j.JobId == jobId && j.MessageId == id) ?? throw FakeHttp.NotFound("That job doesn't exist.");
                if (job.Status != "failed") throw new FakeHttpException(409, "invalid_state", "Only failed cross-posts can be retried.");
                job.Status = "pending";
                job.ErrorCode = null;
                job.Attempt++;
            }
            RunJob(host, job, user);
            return FakeHttp.Json(new { job_id = job.JobId, status = "pending" }, 202);
        });

        app.MapDelete("/v1/messages/{id}/syndication/{jobId}", (HttpContext ctx, string id, string jobId) =>
        {
            var user = ctx.User(host);
            lock (store.Gate)
            {
                var job = store.Jobs.FirstOrDefault(j => j.JobId == jobId && j.MessageId == id && j.OwnerId == user.Id) ?? throw FakeHttp.NotFound();
                job.Dismissed = true;
            }
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/me/syndication/failures", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            var days = int.TryParse(ctx.Request.Query["days"], out var d) ? d : 7;
            lock (store.Gate)
            {
                var failed = store.Jobs.Where(j => j.OwnerId == user.Id && j.Op == "create" && j.Status == "failed" && !j.Dismissed
                                                   && j.UpdatedAt > DateTimeOffset.UtcNow.AddDays(-days)).ToList();
                return FakeHttp.Json(new SyndicationFailures
                {
                    Count = failed.Count,
                    Data = failed.Take(20).Select(j => new SyndicationFailuresDataItem
                    {
                        JobId = j.JobId, MessageId = j.MessageId, Platform = j.Platform, ErrorCode = j.ErrorCode, UpdatedAt = j.UpdatedAt.ToString("O"),
                    }).ToList(),
                });
            }
        });

        app.MapGet("/v1/me/syndication/failed-deletes", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            lock (store.Gate)
            {
                var failed = store.Jobs.Where(j => j.OwnerId == user.Id && j.Op == "delete" && j.Status == "failed" && !j.Dismissed)
                    .GroupBy(j => j.MessageId)
                    .Select(g => new FailedDelete
                    {
                        MessageId = g.Key,
                        Excerpt = store.Messages.GetValueOrDefault(g.Key)?.Content is { } c ? c[..Math.Min(140, c.Length)] : "",
                        DeletedAt = DateTimeOffset.UtcNow.ToString("O"),
                        Failures = g.Select(j => new FailedDeleteFailuresItem
                        {
                            JobId = j.JobId, AccountId = j.AccountId, Platform = j.Platform, ErrorCode = j.ErrorCode,
                            ExternalUrl = j.ExternalUrl, UpdatedAt = j.UpdatedAt.ToString("O"),
                        }).ToList(),
                    }).ToList();
                return FakeHttp.DataList(failed);
            }
        });

        app.MapPost("/v1/messages/{id}/external-counts/refresh", (HttpContext ctx, string id) =>
        {
            var user = ctx.User(host);
            var m = Own(host, id, user);
            if (m.ExternalCounts?.RefreshedAt is { } at && at > DateTimeOffset.UtcNow.AddMinutes(-10))
                return FakeHttp.Json(new ExternalCountsRefresh { Queued = false, NextRefreshAt = at.AddMinutes(10).ToString("O") });
            _ = Task.Run(async () =>
            {
                await Task.Delay(store.WorkDelay);
                var counts = new MessageExternalCounts { Likes = 3, Reposts = 1, Replies = 2, RefreshedAt = DateTimeOffset.UtcNow };
                m.ExternalCounts = counts;
                host.Realtime.Publish("msg/" + id, "message.external_counts", new
                {
                    message_id = id, replies = counts.Replies, reposts = counts.Reposts, likes = counts.Likes, quotes = 0,
                    by_account = new Dictionary<string, object>(), refreshed_at = counts.RefreshedAt?.ToString("O"),
                });
            });
            return FakeHttp.Json(new ExternalCountsRefresh { Queued = true }, 202);
        });

        app.MapPost("/v1/messages/{id}/link-previews/refresh", (HttpContext ctx, string id) =>
        {
            var user = ctx.User(host);
            var m = Own(host, id, user);
            var urls = System.Text.RegularExpressions.Regex.Matches(m.Content, @"https?://\S+").Select(x => x.Value).ToList();
            if (urls.Count == 0) throw FakeHttp.Validation("content", "This message has no links.");
            return FakeHttp.Json(new { status = "pending", urls }, 202);
        });

        app.MapGet("/v1/link-previews", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            var url = ctx.Request.Query["url"].ToString();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw FakeHttp.Validation("url", "Not a URL.");
            lock (store.Gate)
                if (store.LinkPreviews.TryGetValue(url, out var ready)) return FakeHttp.Json(ready);
            // First request: fetch in the background, then tell the person's devices.
            _ = Task.Run(async () =>
            {
                await Task.Delay(store.WorkDelay);
                var preview = new LinkPreview { Status = "ok", Url = url, FinalUrl = url, Title = "Example: " + uri.Host, SiteName = uri.Host, Description = "A page." };
                lock (store.Gate) store.LinkPreviews[url] = preview;
                host.Realtime.PublishToUser(user, "link_preview.ready", new
                {
                    url, url_hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant(),
                    message_id = (string?)null,
                    card = new { url, final_url = url, title = preview.Title, description = preview.Description, site_name = preview.SiteName, image_url = (string?)null, preview_id = "lp_1", status = "ok" },
                });
            });
            return FakeHttp.Json(new LinkPreviewPending { Status = "pending", Url = url }, 202);
        });
    }

    // ── Timeline and tags ──

    private static void MapTimelineAndTags(WebApplication app, FakeServerHost host, MessageStore store)
    {
        List<FakeMessage> Timeline(FakeUser user, string tab)
        {
            var showReplies = user.AppSettings.TryGetValue("show_replies_in_timeline", out var sr) && sr is true;
            lock (store.Gate)
                return store.Published()
                    .Where(m => MessageStore.CanSee(m, user))
                    .Where(m => showReplies || m.Kind != "reply")
                    .Where(m => tab switch
                    {
                        "mine" => m.AuthorId == user.Id,
                        "everything" => m.Visibility == "public",
                        "followers" => m.AuthorId != user.Id,
                        _ => true, // following: everyone follows everyone here
                    })
                    .ToList();
        }

        string Tab(HttpContext ctx)
        {
            var tab = ctx.Request.Query["tab"].ToString();
            if (tab.Length == 0) return "following";
            if (tab is not ("following" or "everything" or "mine" or "followers")) throw FakeHttp.Validation("tab", "Unknown tab.");
            return tab;
        }

        app.MapGet("/v1/timeline", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            return FakeHttp.Page(ctx, Timeline(user, Tab(ctx)).Select(m => View(host, m, user)), 20);
        });

        app.MapGet("/v1/timeline/updates", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            var since = ctx.Request.Query["since"].ToString();
            var sinceSeq = store.Get(since)?.Seq ?? throw FakeHttp.Validation("since", "Unknown message.");
            var newer = Timeline(user, Tab(ctx)).Where(m => m.Seq > sinceSeq).ToList();
            return FakeHttp.Json(new TimelineUpdates { Count = Math.Min(100, newer.Count), NewestId = newer.FirstOrDefault()?.Id });
        });

        app.MapGet("/v1/tags/trending", (HttpContext ctx) =>
        {
            lock (store.Gate)
            {
                var data = store.Published().Where(m => m.Visibility == "public")
                    .SelectMany(m => MessageStore.AllTags(m).Select(t => (Tag: t.ToLowerInvariant(), m.AuthorId)))
                    .GroupBy(x => x.Tag)
                    .Select(g => new TrendingTagsDataItem { Tag = g.Key, Display = g.Key, Uses = g.Count(), Authors = g.Select(x => x.AuthorId).Distinct().Count(), Route = "/tags/" + g.Key })
                    .OrderByDescending(t => t.Uses).Take(10).ToList();
                return FakeHttp.Json(new TrendingTags { Window = ctx.Request.Query["window"].ToString() is { Length: > 0 } w ? w : "day", Data = data });
            }
        });

        app.MapGet("/v1/tags/autocomplete", (HttpContext ctx) =>
        {
            var q = ctx.Request.Query["q"].ToString().TrimStart('#').ToLowerInvariant();
            lock (store.Gate)
            {
                var data = store.Published().SelectMany(MessageStore.AllTags).Select(t => t.ToLowerInvariant())
                    .Where(t => t.StartsWith(q, StringComparison.Ordinal))
                    .GroupBy(t => t).Select(g => new TagSuggestion { Tag = g.Key, Display = g.Key, Uses = g.Count() })
                    .OrderByDescending(t => t.Uses).Take(8).ToList();
                return FakeHttp.DataList(data);
            }
        });

        app.MapGet("/v1/tags/{tag}/messages", (HttpContext ctx, string tag) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var t = tag.TrimStart('#').ToLowerInvariant();
            List<FakeMessage> items;
            lock (store.Gate)
                items = store.Published().Where(m => MessageStore.CanSee(m, viewer) && m.Kind != "push"
                                                     && MessageStore.AllTags(m).Any(x => x.Equals(t, StringComparison.OrdinalIgnoreCase))).ToList();
            var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? Math.Clamp(l, 1, 100) : 25;
            var offset = int.TryParse(ctx.Request.Query["cursor"].ToString().TrimStart('c'), out var o) ? o : 0;
            var slice = items.Skip(offset).Take(limit).Select(m => View(host, m, viewer)).ToList();
            var more = offset + limit < items.Count;
            return FakeHttp.Json(new { data = slice, page = new { next_cursor = more ? "c" + (offset + limit) : null, has_more = more }, tag = t });
        });

        app.MapPut("/v1/me/tag-follows/{tag}", (HttpContext ctx, string tag) =>
        {
            var user = ctx.User(host);
            var t = tag.TrimStart('#').ToLowerInvariant();
            lock (store.Gate)
            {
                if (!store.TagFollows.TryGetValue(user.Id, out var list)) store.TagFollows[user.Id] = list = new();
                if (!list.Any(x => x.Tag == t)) list.Add((t, DateTimeOffset.UtcNow));
            }
            return FakeHttp.NoContent();
        });

        app.MapDelete("/v1/me/tag-follows/{tag}", (HttpContext ctx, string tag) =>
        {
            var user = ctx.User(host);
            var t = tag.TrimStart('#').ToLowerInvariant();
            lock (store.Gate)
                if (store.TagFollows.TryGetValue(user.Id, out var list)) list.RemoveAll(x => x.Tag == t);
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/me/tag-follows", (HttpContext ctx) =>
        {
            var user = ctx.User(host);
            lock (store.Gate)
                return FakeHttp.DataList(store.TagFollows.GetValueOrDefault(user.Id)?.Select(x => new TagFollow { Tag = x.Tag, CreatedAt = x.At.ToString("O") }).ToList()
                                         ?? new List<TagFollow>());
        });
    }
}
