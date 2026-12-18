using System.Text.Json;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Messages;

/// <summary>A <c>syndication.updated</c> event (user channel).</summary>
public sealed record SyndicationUpdate(string MessageId, string JobId, string AccountId, string Platform, string Status, string? ErrorCode, string? Url);

/// <summary>A <c>link_preview.ready</c> event (user channel).</summary>
public sealed record LinkPreviewReady(string Url, string? MessageId, MessageLinkCardsItem Card);

/// <summary>
/// What every message surface shares: the API clients, platform services, and a hub of message
/// changes so that the timeline, thread, drafts and bookmarks agree after an action on any of them.
/// Realtime events about messages are translated here once.
/// </summary>
public sealed class MessageServices
{
    public MessageServices(
        MessagesClient messages,
        DraftsClient drafts,
        TagsClient tags,
        TimelineClient timeline,
        AccountClient account,
        AppSession session,
        Badges badges,
        IDialogService dialogs,
        IClipboard clipboard,
        INavigationService navigation,
        ILauncher launcher)
    {
        Messages = messages;
        Drafts = drafts;
        Tags = tags;
        Timeline = timeline;
        Account = account;
        Session = session;
        Badges = badges;
        Dialogs = dialogs;
        Clipboard = clipboard;
        Navigation = navigation;
        Launcher = launcher;
        session.RealtimeEvent += OnRealtimeEvent;
    }

    public MessagesClient Messages { get; }
    public DraftsClient Drafts { get; }
    public TagsClient Tags { get; }
    public TimelineClient Timeline { get; }
    public AccountClient Account { get; }
    public AppSession Session { get; }
    public Badges Badges { get; }
    public IDialogService Dialogs { get; }
    public IClipboard Clipboard { get; }
    public INavigationService Navigation { get; }
    public ILauncher Launcher { get; }

    /// <summary>The signed-in person's user id (<c>u_…</c>).</summary>
    public string? MyId => Session.Me?.Id;

    // ── Hub ──

    /// <summary>A message I posted or scheduled (from the composer, a draft or the scheduled page).</summary>
    public event EventHandler<Message>? Posted;
    /// <summary>A message changed (edit, publish, unschedule).</summary>
    public event EventHandler<Message>? Updated;
    public event EventHandler<string>? Deleted;
    public event EventHandler<(string MessageId, bool Bookmarked)>? BookmarkChanged;
    public event EventHandler<SyndicationUpdate>? SyndicationUpdated;
    /// <summary><c>counts.updated</c> on <c>msg/{id}</c>: the new dig count.</summary>
    public event EventHandler<(string MessageId, long Digs)>? CountsUpdated;
    /// <summary><c>message.external_counts</c> on <c>msg/{id}</c>.</summary>
    public event EventHandler<(string MessageId, MessageExternalCounts Counts)>? ExternalCountsUpdated;
    /// <summary><c>message.link_card</c> on <c>msg/{id}</c>.</summary>
    public event EventHandler<(string MessageId, MessageLinkCardsItem Card)>? LinkCardReady;
    /// <summary><c>reply.created</c> on <c>msg/{id}</c>: (parent id, reply id).</summary>
    public event EventHandler<(string ParentId, string ReplyId)>? ReplyCreated;
    /// <summary><c>timeline.new</c> on <c>feed/{usr}</c>.</summary>
    public event EventHandler<(string MessageId, string AuthorId)>? TimelineNew;
    public event EventHandler<LinkPreviewReady>? LinkPreviewReady;

    public void RaisePosted(Message message) => Posted?.Invoke(this, message);
    public void RaiseUpdated(Message message) => Updated?.Invoke(this, message);
    public void RaiseDeleted(string id) => Deleted?.Invoke(this, id);
    public void RaiseBookmarkChanged(string id, bool bookmarked) => BookmarkChanged?.Invoke(this, (id, bookmarked));

    /// <summary>Wraps a message for display.</summary>
    public MessageItemViewModel Wrap(Message message) => new(message, this);

    /// <summary>Re-counts drafts and scheduled messages for the navigation badges.</summary>
    public async Task RefreshBadgesAsync(CancellationToken ct = default)
    {
        try
        {
            var drafts = Drafts.GetDraftsAsync(new PageRequest(100), ct);
            var scheduled = Drafts.GetScheduledAsync(null, null, new PageRequest(100), ct);
            await Task.WhenAll(drafts, scheduled).ConfigureAwait(false);
            Badges.Drafts = (int)(drafts.Result.PageInfo.Total ?? drafts.Result.Data.Count);
            Badges.Scheduled = (int)(scheduled.Result.PageInfo.Total ?? scheduled.Result.Data.Count);
        }
        catch (Core.Errors.ApiException)
        {
            // Badges are a convenience; the pages show the real lists.
        }
    }

    /// <summary>Re-reads plan usage after scheduling changes ("1 of 2 scheduled").</summary>
    public async Task RefreshPlanAsync()
    {
        try { await Session.RefreshCapabilitiesAsync().ConfigureAwait(false); }
        catch (Core.Errors.ApiException) { }
    }

    /// <summary>Converts any message-shaped model (<c>ComposedMessage</c>, <c>MessageCore</c>, …) to <see cref="Message"/>.</summary>
    public static Message ToMessage(object model) =>
        model as Message ?? IlJson.Deserialize<Message>(JsonSerializer.SerializeToElement(model, model.GetType(), IlJson.Options))!;

    private void OnRealtimeEvent(object? sender, RealtimeEvent e)
    {
        try
        {
            switch (e.Type)
            {
                case "timeline.new" when e.Data.Str("message_id") is { } id:
                    TimelineNew?.Invoke(this, (id, e.Data.Str("author_id") ?? ""));
                    break;
                case "syndication.updated":
                    SyndicationUpdated?.Invoke(this, new SyndicationUpdate(
                        e.Data.Str("message_id") ?? "", e.Data.Str("job_id") ?? "", e.Data.Str("account_id") ?? "",
                        e.Data.Str("platform") ?? "", e.Data.Str("status") ?? "pending", e.Data.Str("error_code"), e.Data.Str("url")));
                    break;
                case "reply.created" when e.Id is not null:
                    ReplyCreated?.Invoke(this, (MessageIdOf(e), e.Id));
                    break;
                case "counts.updated":
                    if (e.Data.ValueKind == JsonValueKind.Object && e.Data.TryGetProperty("digs", out var digs) && digs.TryGetInt64(out var d))
                        CountsUpdated?.Invoke(this, (e.Id ?? MessageIdOf(e), d));
                    break;
                case "message.external_counts":
                {
                    var counts = IlJson.Deserialize<MessageExternalCounts>(e.Data);
                    var id = e.Data.Str("message_id") ?? MessageIdOf(e);
                    if (counts is not null) ExternalCountsUpdated?.Invoke(this, (id, counts));
                    break;
                }
                case "message.link_card":
                {
                    var id = e.Data.Str("message_id") ?? MessageIdOf(e);
                    if (e.Data.TryGetProperty("card", out var card) && IlJson.Deserialize<MessageLinkCardsItem>(card) is { } c)
                        LinkCardReady?.Invoke(this, (id, c));
                    break;
                }
                case "link_preview.ready":
                {
                    if (e.Data.TryGetProperty("card", out var card) && IlJson.Deserialize<MessageLinkCardsItem>(card) is { } c)
                        LinkPreviewReady?.Invoke(this, new LinkPreviewReady(e.Data.Str("url") ?? c.Url, e.Data.Str("message_id"), c));
                    break;
                }
            }
        }
        catch (JsonException)
        {
            // Events are hints: a malformed one is ignored.
        }
    }

    /// <summary>The message id of a <c>msg/{id}</c> channel.</summary>
    private static string MessageIdOf(RealtimeEvent e) =>
        e.Channel.StartsWith("msg/", StringComparison.Ordinal) ? e.Channel["msg/".Length..] : "";
}

internal static class JsonElementExtensions
{
    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
