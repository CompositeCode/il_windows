using System.Text.Json;
using System.Text.Json.Nodes;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using InterlinedList.Core.Text;

namespace InterlinedList.FakeServer.Endpoints.Messages;

/// <summary>A message as the fake server stores it.</summary>
public sealed class FakeMessage
{
    public required string Id { get; init; }
    public required string AuthorId { get; init; }
    public long Seq { get; set; }
    public string Kind { get; set; } = "post";
    public string Visibility { get; set; } = "public";
    /// <summary>draft | scheduled | published | deleted</summary>
    public string Status { get; set; } = "published";
    public string Content { get; set; } = "";
    public string? ContentWarning { get; set; }
    public List<string> ExtraTags { get; set; } = new();
    public List<string> MediaIds { get; set; } = new();
    public string? ParentId { get; set; }
    public string? RootId { get; set; }
    public string? SubjectId { get; set; }
    public bool LinkPreview { get; set; } = true;
    public List<MessageLinkCardsItem> LinkCards { get; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? ScheduledAt { get; set; }
    public long Version { get; set; } = 1;
    public long EditCount { get; set; }
    public List<MessageEditsDataItem> Edits { get; } = new();
    public DateTimeOffset? EditedAt { get; set; }
    public List<(string AccountId, string? TargetRef)> SyndicationPlan { get; set; } = new();
    public bool LinkedinFirstComment { get; set; }
    public MessageExternalCounts? ExternalCounts { get; set; }
}

public sealed class FakeSyndicationJob
{
    public required string JobId { get; init; }
    public required string MessageId { get; init; }
    public required string OwnerId { get; init; }
    public required string AccountId { get; init; }
    public required string Platform { get; init; }
    public string Op { get; set; } = "create";
    public string Status { get; set; } = "pending";
    public string? ErrorCode { get; set; }
    public string? ExternalUrl { get; set; }
    public long Parts { get; set; } = 1;
    public long Attempt { get; set; } = 1;
    public bool Dismissed { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Messages state: messages, digs, pushes, bookmarks, reports, tag follows, cross-posting.</summary>
public sealed class MessageStore
{
    public object Gate { get; } = new();
    private long _seq;

    public Dictionary<string, FakeMessage> Messages { get; } = new();
    public HashSet<(string UserId, string MessageId)> Digs { get; } = new();
    /// <summary>(pusher, original) → the push message id.</summary>
    public Dictionary<(string UserId, string MessageId), string> Pushes { get; } = new();
    public List<(string UserId, string MessageId, DateTimeOffset At)> Bookmarks { get; } = new();
    public Dictionary<(string UserId, string MessageId), (string ReportId, string Reason, string? Detail)> Reports { get; } = new();
    public Dictionary<string, List<(string Tag, DateTimeOffset At)>> TagFollows { get; } = new();
    public List<FakeSyndicationJob> Jobs { get; } = new();
    public Dictionary<string, LinkPreview> LinkPreviews { get; } = new();

    // ── Test hooks ──

    /// <summary>Cross-posts to these platforms fail (until removed).</summary>
    public HashSet<string> FailingPlatforms { get; } = new();
    /// <summary>Deletes of copies on these platforms fail.</summary>
    public HashSet<string> FailingDeletePlatforms { get; } = new();
    /// <summary>The next compose is processed but answered with a 503, as if the response was lost.</summary>
    public bool LoseNextComposeResponse { get; set; }
    /// <summary>How long background work (cross-posts, link previews) takes.</summary>
    public TimeSpan WorkDelay { get; set; } = TimeSpan.FromMilliseconds(100);

    public long NextSeq() => Interlocked.Increment(ref _seq);

    public FakeMessage? Get(string id)
    {
        lock (Gate) return Messages.GetValueOrDefault(id);
    }

    public FakeMessage Add(FakeMessage m)
    {
        lock (Gate)
        {
            m.Seq = NextSeq();
            Messages[m.Id] = m;
        }
        return m;
    }

    public Integration AddIntegration(FakeUser user, string platform, string handle, long? charLimit = null, bool isDefault = false)
    {
        var integration = new Integration
        {
            Id = FakeIds.New("sa_"),
            Platform = platform,
            InstanceHost = platform == "mastodon" ? "mastodon.social" : null,
            Handle = handle,
            Display = handle,
            Scopes = ["write"],
            Health = "ok",
            CharLimit = charLimit,
            IsDefault = isDefault,
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        Accounts.AddIntegration(user.Id, integration);
        return integration;
    }

    public List<Integration> IntegrationsOf(string userId) => Accounts.IntegrationsOf(userId);

    /// <summary>Where connected accounts live (the Settings store); set when the endpoints are mapped.</summary>
    public AccountSettings.SettingsStore? IntegrationStore { get; set; }

    private AccountSettings.SettingsStore Accounts =>
        IntegrationStore ?? throw new InvalidOperationException("MessagesEndpoints.Map links the integration store at startup.");

    // ── Visibility ──

    /// <summary>Who can read it. "Followers" is simplified: every signed-in person follows everyone.</summary>
    public static bool CanSee(FakeMessage m, FakeUser? viewer)
    {
        if (m.Status is "draft" or "scheduled") return viewer?.Id == m.AuthorId;
        return m.Visibility switch
        {
            "public" => true,
            "followers" => viewer is not null,
            _ => viewer?.Id == m.AuthorId,
        };
    }

    public static int Rank(string visibility) => visibility switch
    {
        "public" => 0,
        "followers" => 1,
        "private" => 2,
        _ => 3,
    };

    public IEnumerable<FakeMessage> Published() =>
        Messages.Values.Where(m => m.Status == "published").OrderByDescending(m => m.Seq);

    public IEnumerable<FakeMessage> RepliesOf(string id) =>
        Messages.Values.Where(m => m.ParentId == id && m.Kind == "reply" && m.Status is "published" or "deleted").OrderBy(m => m.Seq);

    // ── Mapping to the contract's shapes ──

    public static List<string> AllTags(FakeMessage m) =>
        MessageText.Hashtags(m.Content).Concat(m.ExtraTags.Select(t => t.Trim().TrimStart('#').ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public Message ToMessage(FakeMessage m, FakeUser? viewer, FakeState state, int depth = 0)
    {
        var author = state.UserById(m.AuthorId)!;
        var media = state.Store<MediaStore>();
        var isAuthor = viewer?.Id == m.AuthorId;
        Message message;
        lock (Gate)
        {
            message = new Message
            {
                Id = m.Id,
                Kind = m.Kind,
                Author = new MessageAuthor { Id = author.Id, Handle = author.Handle ?? "", DisplayName = author.DisplayName },
                Visibility = m.Visibility,
                Status = m.Status,
                Content = m.Status == "deleted" ? "" : m.Content,
                ContentWarning = m.ContentWarning,
                Tags = AllTags(m).Select(t => new MessageTagsItem { Tag = t.ToLowerInvariant(), Display = t }).ToList(),
                Mentions = MessageText.Mentions(m.Content).Select(h => state.UserByHandle(h)).Where(u => u is not null)
                    .Select(u => new MessageMentionsItem { Id = u!.Id, Handle = u.Handle ?? "" }).ToList(),
                Media = m.MediaIds.Select(id => media.Items.TryGetValue(id, out var e) ? e.Media : null).Where(x => x is not null)
                    .Select(x => new MessageMediaItem { Id = x!.Id, Kind = x.Kind, AltText = x.AltText, Url = x.Url ?? "", PreviewUrl = x.PreviewUrl }).ToList(),
                LinkCards = m.LinkPreview ? m.LinkCards.ToList() : new(),
                LinkPreview = m.LinkPreview,
                ParentId = m.ParentId,
                RootId = m.RootId,
                SubjectId = m.SubjectId,
                Counts = new MessageCounts
                {
                    Digs = Digs.Count(d => d.MessageId == m.Id),
                    Replies = Messages.Values.Count(r => r.ParentId == m.Id && r.Kind == "reply" && r.Status == "published"),
                    Pushes = Pushes.Keys.Count(p => p.MessageId == m.Id),
                    Quotes = Messages.Values.Count(q => q.SubjectId == m.Id && q.Kind == "quote" && q.Status == "published"),
                },
                Edited = m.EditCount > 0,
                EditCount = m.EditCount,
                ScheduledAt = m.ScheduledAt,
                PublishedAt = m.PublishedAt,
                CreatedAt = m.CreatedAt,
                Route = $"/@{author.Handle}/m/{m.Id}",
                ExternalCounts = m.ExternalCounts,
                Viewer = viewer is null ? null : new MessageViewer
                {
                    Dug = Digs.Contains((viewer.Id, m.Id)),
                    Pushed = Pushes.ContainsKey((viewer.Id, m.Id)),
                    Bookmarked = Bookmarks.Any(b => b.UserId == viewer.Id && b.MessageId == m.Id),
                },
                Syndication = isAuthor
                    ? Jobs.Where(j => j.MessageId == m.Id && j.Op == "create").GroupBy(j => j.AccountId).Select(g => EntryOf(g.Last())).ToList()
                    : new List<SyndicationEntry>(),
                SyndicationPlan = isAuthor && m.SyndicationPlan.Count > 0 && m.Status is "draft" or "scheduled"
                    ? new MessageSyndicationPlan
                    {
                        Targets = m.SyndicationPlan.Select(t => new MessageSyndicationPlanTargetsItem { AccountId = t.AccountId, TargetRef = t.TargetRef }).ToList(),
                        LinkedinLinkAsFirstComment = m.LinkedinFirstComment,
                    }
                    : null,
            };
            if (m.SubjectId is { } sid && depth == 0)
            {
                var subject = Messages.GetValueOrDefault(sid);
                message.Subject = subject is null || subject.Status != "published" || !CanSee(subject, viewer)
                    ? JsonSerializer.SerializeToElement(new { id = sid, deleted = true }, IlJson.Options)
                    : JsonSerializer.SerializeToElement(ToMessage(subject, viewer, state, depth + 1), IlJson.Options);
            }
        }
        return message;
    }

    public static SyndicationEntry EntryOf(FakeSyndicationJob j) => new()
    {
        JobId = j.JobId, AccountId = j.AccountId, Platform = j.Platform, Op = j.Op, Status = j.Status,
        ErrorCode = j.ErrorCode, ExternalUrl = j.ExternalUrl, Parts = j.Parts,
    };

    public static SyndicationJob JobOf(FakeSyndicationJob j) => new()
    {
        JobId = j.JobId, AccountId = j.AccountId, Platform = j.Platform, Op = j.Op, Status = j.Status,
        ErrorCode = j.ErrorCode, ExternalUrl = j.ExternalUrl, Parts = j.Parts, Attempt = j.Attempt,
        UpdatedAt = j.UpdatedAt.ToString("O"),
    };

    /// <summary>A message as a JSON node, so thread nodes can carry depth and nested replies.</summary>
    public static JsonObject Node(Message m) => JsonSerializer.SerializeToNode(m, IlJson.Options)!.AsObject();

    // ── Splitting for cross-post previews ──

    /// <summary>Greedy word split that leaves room for the " i/N" counter on each part.</summary>
    public static List<string> Split(string text, long limit)
    {
        text = text.Trim();
        if (text.Length <= limit) return [text];
        var budget = (int)Math.Max(10, limit - 6);
        var parts = new List<string>();
        var current = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var w = word;
            while (w.Length > budget) { if (current.Length > 0) { parts.Add(current); current = ""; } parts.Add(w[..budget]); w = w[budget..]; }
            if (current.Length == 0) current = w;
            else if (current.Length + 1 + w.Length <= budget) current += " " + w;
            else { parts.Add(current); current = w; }
        }
        if (current.Length > 0) parts.Add(current);
        return parts.Select((p, i) => $"{p} {i + 1}/{parts.Count}").ToList();
    }
}
