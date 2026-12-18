using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>One <c>NotificationCategory</c>: its key, label, group and published defaults.</summary>
public sealed record NotificationCategoryInfo(string Key, string Label, string Group, bool InApp, bool Push, string Email, bool AlwaysInApp = false)
{
    public AppSettingsNotificationMatrixValue Defaults => new() { InApp = InApp, Push = Push, Email = Email };
}

/// <summary>
/// The <c>NotificationCategory</c> enumeration with the labels, groups and defaults the contract
/// publishes (<c>NotificationCategory</c> and <c>NotificationMatrix</c> descriptions). Rows of the
/// Notifications grid come from here; categories the server adds later are shown with their key.
/// </summary>
public static class NotificationCategories
{
    public static IReadOnlyList<NotificationCategoryInfo> All { get; } =
    [
        new("social.follow", "New follower", "Social", true, true, "off"),
        new("social.follow_request", "Follow request", "Social", true, true, "immediate"),
        new("social.follow_approved", "Follow request approved", "Social", true, false, "off"),
        new("org.membership", "Organization membership changes", "Social", true, false, "off"),
        new("message.reply", "Reply", "Messages", true, true, "digest"),
        new("message.mention", "Mention", "Messages", true, true, "immediate"),
        new("message.dig", "Digs (grouped)", "Messages", true, false, "off"),
        new("message.push", "Pushes (grouped)", "Messages", true, false, "off"),
        new("message.scheduled_published", "Scheduled message published", "Messages", true, false, "off"),
        new("org.message", "New posts in your organizations (grouped)", "Messages", true, false, "off"),
        new("syndication.failed", "Cross-post failed", "Cross-posting", true, true, "off"),
        new("integration.reconnect", "Connected account needs attention", "Cross-posting", true, true, "immediate"),
        new("share.granted", "Something was shared with you", "Sharing", true, false, "immediate"),
        new("share.invite", "Share invitation", "Sharing", false, false, "immediate"),
        new("list.row_comment", "List row comment or mention", "Lists and documents", true, true, "off"),
        new("doc.comment", "Document comment or mention", "Lists and documents", true, true, "off"),
        new("list.mention", "Mention in a list row", "Lists and documents", true, true, "immediate"),
        new("doc.mention", "Mention in a document", "Lists and documents", true, true, "immediate"),
        new("watch.digest", "Watched items changed", "Lists and documents", false, false, "digest"),
        new("dm.message", "Direct message", "Direct messages", false, true, "off"),
        new("moderation.report_update", "Report status update", "Moderation", true, false, "off"),
        new("account.standing", "Account standing change", "Moderation", true, false, "immediate", AlwaysInApp: true),
    ];

    public static readonly IReadOnlyList<string> EmailChoices = ["immediate", "digest", "off"];

    public static NotificationCategoryInfo? Find(string key) => All.FirstOrDefault(c => c.Key == key);

    /// <summary>The published defaults for every known category.</summary>
    public static Dictionary<string, AppSettingsNotificationMatrixValue> Defaults() =>
        All.ToDictionary(c => c.Key, c => c.Defaults);

    /// <summary>
    /// Maps the <c>type</c> of a notification (from <c>notification.created</c>) to its category.
    /// Types are category keys or close variants (<c>follow</c>, <c>mention</c>, <c>reply</c>, …).
    /// </summary>
    public static string CategoryForType(string type)
    {
        if (Find(type) is not null) return type;
        return type switch
        {
            "follow" => "social.follow",
            "follow_request" => "social.follow_request",
            "follow_approved" or "follow_request_approved" => "social.follow_approved",
            "reply" => "message.reply",
            "mention" => "message.mention",
            "dig" => "message.dig",
            "push" => "message.push",
            "dm" or "dm.created" => "dm.message",
            "share" => "share.granted",
            _ => type,
        };
    }
}

/// <summary>
/// The notification matrix the app last read or wrote for the active account, shared by the
/// Notifications settings page and <see cref="LocalToastPolicy"/>.
/// </summary>
public sealed class NotificationMatrixStore
{
    private readonly object _gate = new();
    private Dictionary<string, AppSettingsNotificationMatrixValue>? _matrix;
    private string? _accountId;

    public bool IsLoaded { get { lock (_gate) return _matrix is not null; } }

    public void Set(string? accountId, IReadOnlyDictionary<string, AppSettingsNotificationMatrixValue> matrix)
    {
        lock (_gate)
        {
            _accountId = accountId;
            _matrix = matrix.ToDictionary(kv => kv.Key, kv => kv.Value);
        }
    }

    /// <summary>The stored row for a category, or its published default (null for unknown categories).</summary>
    public AppSettingsNotificationMatrixValue? Get(string? accountId, string category)
    {
        lock (_gate)
        {
            if (_matrix is not null && _accountId == accountId && _matrix.TryGetValue(category, out var row)) return row;
        }
        return NotificationCategories.Find(category)?.Defaults;
    }

    public bool IsFor(string? accountId) { lock (_gate) return _matrix is not null && _accountId == accountId; }

    public void Clear() { lock (_gate) { _matrix = null; _accountId = null; } }
}
