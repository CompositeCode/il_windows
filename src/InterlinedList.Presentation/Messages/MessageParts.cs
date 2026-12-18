using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Messages;

/// <summary>One image or video on a message card.</summary>
public sealed record MessageMediaView(string Id, string Kind, string Url, string? PreviewUrl, string? AltText, double? DurationSeconds)
{
    public bool IsVideo => Kind == "video";
    public string DisplayUrl => PreviewUrl ?? Url;
    public string Description => string.IsNullOrWhiteSpace(AltText) ? (IsVideo ? "Video" : "Image") : AltText!;
}

/// <summary>A link preview card under a message.</summary>
public sealed record LinkCardView(string Url, string? Title, string? Description, string? SiteName, string? ImageUrl)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title!;
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : Url;
}

/// <summary>The quoted (or pushed) message inside a card, one level deep.</summary>
public sealed record QuotedMessageView(string Id, string AuthorDisplayName, string AuthorHandle, string Content, string? ContentWarning, bool IsDeleted)
{
    public string HandleText => "@" + AuthorHandle;

    public static QuotedMessageView? From(JsonElement? subject)
    {
        if (subject is not { ValueKind: JsonValueKind.Object } s) return null;
        var id = s.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
        if (s.TryGetProperty("deleted", out var d) && d.ValueKind == JsonValueKind.True)
            return new QuotedMessageView(id, "", "", "This message was deleted.", null, true);
        var core = IlJson.Deserialize<MessageCore>(s);
        if (core is null) return null;
        return new QuotedMessageView(core.Id, core.Author.DisplayName, core.Author.Handle, core.Content, core.ContentWarning, false);
    }
}

/// <summary>A report reason offered in the Report dialog (spec §6.8).</summary>
public sealed record ReportReason(string Key, string Label);

/// <summary>What the Report dialog collected.</summary>
public sealed record ReportRequest(string Reason, string? Detail);

/// <summary>An earlier version of an edited message.</summary>
public sealed record EditHistoryEntry(string Content, string? ContentWarning, DateTimeOffset? EditedAt, bool IsCurrent)
{
    public string Label => IsCurrent ? "Current" : EditedAt is { } t ? t.ToLocalTime().ToString("g") : "Earlier";
}

/// <summary>One cross-post of one of my messages, with its status and Retry (spec §6.7).</summary>
public sealed partial class SyndicationStatusViewModel : ObservableObject
{
    public SyndicationStatusViewModel(string? jobId, string accountId, string platform, string status, string? errorCode, string? externalUrl, string? targetName)
    {
        JobId = jobId;
        AccountId = accountId;
        Platform = platform;
        TargetName = targetName;
        Apply(status, errorCode, externalUrl);
    }

    public string? JobId { get; private set; }
    public string AccountId { get; }
    public string Platform { get; }
    public string? TargetName { get; }

    [ObservableProperty] private string _status = "pending";
    [ObservableProperty] private string? _errorCode;
    [ObservableProperty] private string? _externalUrl;

    public string PlatformLabel => PlatformName(Platform);

    public bool CanRetry => Status == "failed" && JobId is not null;

    public bool IsPending => Status == "pending";

    public string Label => Status switch
    {
        "posted" => $"{PlatformLabel}: posted",
        "failed" => $"{PlatformLabel}: failed" + (string.IsNullOrEmpty(ErrorCode) ? "" : $" ({ErrorCode})"),
        "skipped" => $"{PlatformLabel}: skipped",
        _ => $"{PlatformLabel}: posting…",
    };

    /// <summary>An <c>error_code</c> of <c>in_progress</c> means the job is still running (gaps G39).</summary>
    public void Apply(string status, string? errorCode, string? externalUrl, string? jobId = null)
    {
        if (errorCode == "in_progress") { status = "pending"; errorCode = null; }
        Status = status;
        ErrorCode = errorCode;
        if (externalUrl is not null) ExternalUrl = externalUrl;
        if (jobId is not null) JobId = jobId;
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(IsPending));
    }

    public static string PlatformName(string platform) => platform switch
    {
        "mastodon" => "Mastodon",
        "bluesky" => "Bluesky",
        "linkedin" => "LinkedIn",
        "x" => "X",
        "github" => "GitHub",
        _ => platform,
    };

    /// <summary>Default post length per network when the account has no stored limit.</summary>
    public static long DefaultCharLimit(string platform) => platform switch
    {
        "mastodon" => 500,
        "bluesky" => 300,
        "linkedin" => 3000,
        "x" => 280,
        _ => 500,
    };
}
