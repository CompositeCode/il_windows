using System.Text.Json;

namespace InterlinedList.Presentation.Social;

/// <summary>Labels for categories, roles and follow states shown across the Social area.</summary>
public static class SocialText
{
    /// <summary>The notification categories the inbox can filter by (contract <c>NotificationCategory</c>).</summary>
    public static readonly IReadOnlyList<string> Categories =
    [
        "social.follow", "social.follow_request", "social.follow_approved", "org.membership",
        "message.reply", "message.mention", "message.dig", "message.push", "message.scheduled_published", "org.message",
        "syndication.failed", "integration.reconnect", "share.granted", "share.invite",
        "list.row_comment", "doc.comment", "list.mention", "doc.mention", "watch.digest",
        "dm.message", "moderation.report_update", "account.standing",
    ];

    public static string CategoryLabel(string? category) => category switch
    {
        "social.follow" => "New follower",
        "social.follow_request" => "Follow request",
        "social.follow_approved" => "Follow request approved",
        "org.membership" => "Organization membership",
        "message.reply" => "Reply",
        "message.mention" => "Mention",
        "message.dig" => "Digs",
        "message.push" => "Pushes",
        "message.scheduled_published" => "Scheduled message published",
        "org.message" => "New posts in your organizations",
        "syndication.failed" => "Cross-post failed",
        "integration.reconnect" => "Connected account needs attention",
        "share.granted" => "Shared with you",
        "share.invite" => "Share invitation",
        "list.row_comment" => "List comment",
        "doc.comment" => "Document comment",
        "list.mention" => "Mention in a list",
        "doc.mention" => "Mention in a document",
        "watch.digest" => "Watched items changed",
        "dm.message" => "Direct message",
        "moderation.report_update" => "Report update",
        "account.standing" => "Account standing",
        _ => "Notification", // unknown categories render as generic notifications
    };

    /// <summary>Segoe Fluent Icons glyph for a category.</summary>
    public static string CategoryGlyph(string? category) => category?.Split('.')[0] switch
    {
        "social" => "",
        "message" => "",
        "share" => "",
        "list" => "",
        "doc" => "",
        "watch" => "",
        "dm" => "",
        "syndication" or "integration" => "",
        "moderation" or "account" => "",
        "org" => "",
        _ => "",
    };

    /// <summary>Reads a <c>category</c> that may be a string or something newer.</summary>
    public static string CategoryOf(JsonElement category) =>
        category.ValueKind == JsonValueKind.String ? category.GetString() ?? "" : "";

    public static string RoleLabel(string? role) => role switch
    {
        "viewer" => "Viewer",
        "commenter" => "Commenter",
        "editor" => "Editor",
        "manager" => "Manager",
        "owner" => "Owner",
        _ => "No access",
    };

    public static string ExpiryLabel(string expiry) => expiry switch
    {
        "1d" => "1 day",
        "7d" => "7 days",
        "30d" => "30 days",
        _ => "Never",
    };

    /// <summary>The follow button for a viewer state (<c>none</c>, <c>pending</c>, <c>accepted</c>).</summary>
    public static string FollowLabel(string? following, bool isPrivate) => following switch
    {
        "accepted" => "Following",
        "pending" => "Requested",
        _ => isPrivate ? "Request to follow" : "Follow",
    };

    public static string ReportReasonLabel(string reason) => reason switch
    {
        "spam" => "Spam",
        "harassment" => "Harassment",
        "misinformation" => "Misinformation",
        "inappropriate" => "Inappropriate content",
        "illegal" => "Illegal content",
        _ => "Something else",
    };

    /// <summary>Help for the Search box (operators apply to messages only).</summary>
    public const string SearchOperatorsHelp =
        "from:@handle — by that person\n" +
        "#tag or tag:x — has that tag (repeat to require several)\n" +
        "has:media — has images or video\n" +
        "before:YYYY-MM-DD / after:YYYY-MM-DD — published before / on or after that date\n" +
        "\"exact phrase\" — the phrase must appear\n" +
        "Operators apply to messages; only messages page. Other tabs show the best matches.";
}
