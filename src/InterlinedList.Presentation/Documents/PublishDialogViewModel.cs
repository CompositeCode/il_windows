using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Documents;

/// <summary>A connected account the announcement can be cross-posted to.</summary>
public sealed partial class AnnouncementTargetOption(Integration integration) : ObservableObject
{
    public Integration Integration { get; } = integration;
    public string AccountId => Integration.Id;
    public string Platform => Integration.Platform;
    public string Label => $"{PlatformName(Integration.Platform)} · {Integration.Display ?? Integration.Handle ?? Integration.Id}";
    public bool NeedsAttention => Integration.Health == "expiring_soon";

    [ObservableProperty] private bool _isSelected;

    public static string PlatformName(string platform) => platform switch
    {
        "mastodon" => "Mastodon",
        "bluesky" => "Bluesky",
        "linkedin" => "LinkedIn",
        "x" => "X",
        _ => platform,
    };
}

/// <summary>
/// The Publish / Blog post dialog (spec §7.11, owner only): address (slug), excerpt, tags,
/// publish-at schedule, hero image with alt text, and "Post an announcement message" with an
/// optional text and cross-posting to connected accounts. <c>announce</c> is sent only when that
/// box is ticked. On a published post the dialog updates or unpublishes.
/// </summary>
public sealed partial class PublishDialogViewModel(
    DocumentsClient documents,
    MediaClient media,
    MediaUploader uploader,
    AppSession session,
    IFilePicker files,
    IDialogService dialogs) : ViewModelBase
{
    public const int MaxExcerptLength = 500;
    public const int MaxTags = 10;
    public const int MaxTagLength = 64;
    public const int MaxAnnounceLength = 1000;
    private static readonly Regex SlugPattern = new("^[a-z0-9][a-z0-9-]{0,119}$", RegexOptions.CultureInvariant);

    [ObservableProperty] private GetDocumentsIdResponse? _document;
    [ObservableProperty] private string _slug = "";
    [ObservableProperty] private string _excerpt = "";
    [ObservableProperty] private string _tagsText = "";
    [ObservableProperty] private DateTimeOffset? _publishDate;
    [ObservableProperty] private TimeSpan? _publishTime;
    [ObservableProperty] private string? _heroMediaId;
    [ObservableProperty] private string? _heroUrl;
    [ObservableProperty] private string _heroAlt = "";
    [ObservableProperty] private double _heroProgress;
    [ObservableProperty] private bool _announce;
    [ObservableProperty] private string _announceText = "";
    [ObservableProperty] private bool _crossPost;
    [ObservableProperty] private bool _linkedInLinkAsFirstComment;

    [ObservableProperty] private string? _slugError;
    [ObservableProperty] private string? _excerptError;
    [ObservableProperty] private string? _tagsError;
    [ObservableProperty] private string? _announceError;
    [ObservableProperty] private string? _publishAtError;

    public ObservableCollection<AnnouncementTargetOption> Targets { get; } = new();

    /// <summary>The time the dialog is evaluated against (tests can pin it).</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    public bool IsPublished => Document?.Blog?.Status is "published" or "scheduled";
    public bool IsScheduledPost => Document?.Blog?.Status == "scheduled";
    public bool HasTargets => Targets.Count > 0;
    public bool ShowsLinkedInOption => CrossPost && Targets.Any(t => t.IsSelected && t.Platform == "linkedin");
    public string Title => IsPublished ? "Blog post" : "Publish to your blog";

    /// <summary>"Publish", "Schedule" (Publish at in the future) or "Update" for a published post.</summary>
    public string PrimaryButtonText => IsPublished ? "Update" : IsFuture ? "Schedule" : "Publish";

    public string Warning => Document?.Visibility == DocumentVisibility.Public
        ? "Your post will be on your public blog, and subscribers are emailed when it goes live."
        : "Publishing makes this document public: anyone can read it on your blog and profile, and subscribers are emailed when it goes live.";

    /// <summary>Publish at, combined from the date and time pickers; null = now.</summary>
    public DateTimeOffset? PublishAt
    {
        get
        {
            if (PublishDate is not { } date) return null;
            var local = date.Date + (PublishTime ?? TimeSpan.Zero);
            return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), date.Offset);
        }
    }

    public bool IsFuture => PublishAt is { } at && at > Now().AddSeconds(30);

    /// <summary>Raised after publishing, updating (with the new metadata) or unpublishing (null).</summary>
    public event EventHandler<DocumentMeta?>? Completed;

    public async Task LoadAsync(string documentId, CancellationToken ct = default)
    {
        await RunAsync(async () =>
        {
            var content = await documents.GetAsync(documentId, ct);
            var doc = content.Document;
            if (doc.MyRole is not null && doc.MyRole != DocumentRoles.Owner)
            {
                ErrorMessage = "Only the document's owner can publish it.";
                return;
            }
            Document = doc;
            var blog = doc.Blog;
            Slug = blog?.Slug is { Length: > 0 } s ? s : doc.Slug is { Length: > 0 } ds ? ds : Slugify(doc.Title);
            Excerpt = blog?.Excerpt ?? "";
            TagsText = string.Join(", ", blog?.Tags ?? []);
            HeroMediaId = blog?.HeroMediaId;
            HeroUrl = blog?.HeroUrl;
            HeroAlt = blog?.HeroAlt ?? "";
            if (blog?.Status == "scheduled" && DateTimeOffset.TryParse(blog.PublishAt, out var at))
            {
                var local = at.ToLocalTime();
                PublishDate = local.Date;
                PublishTime = local.TimeOfDay;
            }
            OnPropertyChanged(nameof(IsPublished));
            OnPropertyChanged(nameof(IsScheduledPost));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(PrimaryButtonText));
            OnPropertyChanged(nameof(Warning));
        });
        if (Document is null) return;

        var gate = session.Gate.Check(Actions.PublishBlog);
        if (!gate.Allowed) ErrorMessage = gate.Reason == "email_unverified" ? "Verify your email address to publish." : gate.Explanation;
        await LoadTargetsAsync(ct);
    }

    /// <summary>Connected accounts for cross-posting, preselected from settings and per-account defaults.</summary>
    private async Task LoadTargetsAsync(CancellationToken ct)
    {
        Targets.Clear();
        if (!session.Gate.Can(Actions.Syndicate)) return;
        IReadOnlyList<Integration> integrations;
        try
        {
            integrations = await documents.GetAnnouncementTargetsAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return; // cross-posting is optional; the dialog works without it
        }
        var defaults = session.Settings?.Resolved?.DefaultSyndicationTargets ?? [];
        foreach (var i in integrations)
            AddTarget(new AnnouncementTargetOption(i) { IsSelected = i.IsDefault || defaults.Contains(i.Id) });
    }

    /// <summary>Adds a cross-post choice.</summary>
    public void AddTarget(AnnouncementTargetOption option)
    {
        option.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnnouncementTargetOption.IsSelected)) OnPropertyChanged(nameof(ShowsLinkedInOption));
        };
        Targets.Add(option);
        OnPropertyChanged(nameof(HasTargets));
        if (option.IsSelected) CrossPost = true;
    }

    partial void OnPublishDateChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(PrimaryButtonText));
    partial void OnPublishTimeChanged(TimeSpan? value) => OnPropertyChanged(nameof(PrimaryButtonText));
    partial void OnCrossPostChanged(bool value) => OnPropertyChanged(nameof(ShowsLinkedInOption));

    // ── Validation ──

    public IReadOnlyList<string> Tags =>
        TagsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.TrimStart('#'))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public bool Validate()
    {
        SlugError = SlugPattern.IsMatch(Slug)
            ? null
            : "Use lowercase letters, numbers and hyphens (start with a letter or number, up to 120 characters).";
        ExcerptError = Excerpt.Length > MaxExcerptLength ? $"Excerpts can be up to {MaxExcerptLength} characters." : null;
        var tags = Tags;
        TagsError = tags.Count > MaxTags ? $"Use up to {MaxTags} tags."
            : tags.Any(t => t.Length > MaxTagLength) ? $"Tags can be up to {MaxTagLength} characters." : null;
        AnnounceError = Announce && AnnounceText.Trim().Length > MaxAnnounceLength
            ? $"The announcement can be up to {MaxAnnounceLength} characters (the link is added after it)."
            : Announce && CrossPost && !Targets.Any(t => t.IsSelected) ? "Choose at least one account to cross-post to." : null;
        PublishAtError = PublishAt is { } at && at < Now().AddMinutes(-1) && !IsPublished ? "Choose a time in the future, or leave it empty to publish now." : null;
        return SlugError is null && ExcerptError is null && TagsError is null && AnnounceError is null && PublishAtError is null;
    }

    /// <summary>The request the dialog would send (announce only when ticked).</summary>
    public PublishRequest BuildRequest() => new()
    {
        Slug = Slug.Trim(),
        Excerpt = Excerpt.Trim(),
        Tags = Tags,
        PublishAt = IsFuture ? PublishAt : null,
        HeroMediaId = HeroMediaId,
        Announce = Announce,
        AnnounceText = Announce && !string.IsNullOrWhiteSpace(AnnounceText) ? AnnounceText.Trim() : null,
        CrossPostTargets = Announce && CrossPost
            ? Targets.Where(t => t.IsSelected).Select(t => new AnnouncementTarget(t.AccountId)).ToList()
            : [],
        LinkedInLinkAsFirstComment = Announce && CrossPost && LinkedInLinkAsFirstComment,
    };

    // ── Commands ──

    [RelayCommand]
    private async Task PublishAsync()
    {
        if (Document is null || !Validate()) return;
        var gate = session.Gate.Check(Actions.PublishBlog);
        if (!gate.Allowed)
        {
            ErrorMessage = gate.Explanation;
            return;
        }
        await RunAsync(async () =>
        {
            if (HeroMediaId is not null && HeroAlt.Length > 0)
                await media.SetAltTextAsync(HeroMediaId, HeroAlt.Trim());
            var meta = await documents.PublishAsync(Document.Id, BuildRequest());
            StatusMessage = meta.Blog?.Status == "scheduled" ? "Your post is scheduled." : IsPublished ? "Your post is updated." : "Your post is live.";
            Completed?.Invoke(this, meta);
        });
    }

    [RelayCommand]
    private async Task UnpublishAsync()
    {
        if (Document is null) return;
        var what = IsScheduledPost ? "The scheduled post is cancelled" : "The post comes off your blog";
        if (!await dialogs.ConfirmAsync("Unpublish?", $"{what}. The document stays (and keeps its visibility).", "Unpublish", "Cancel", destructive: true))
            return;
        await RunAsync(async () =>
        {
            await documents.UnpublishAsync(Document.Id);
            StatusMessage = "Unpublished.";
            Completed?.Invoke(this, null);
        });
    }

    /// <summary>Hero image: an image of mine (made public when published), uploaded with purpose <c>blog_hero</c>.</summary>
    [RelayCommand]
    private async Task ChooseHeroImageAsync()
    {
        var picked = await files.PickFilesAsync([".jpg", ".jpeg", ".png", ".gif", ".webp"], multiple: false);
        if (picked.Count == 0) return;
        await UploadHeroAsync(picked[0]);
    }

    public Task<bool> UploadHeroAsync(PickedFile file) => RunAsync(async () =>
    {
        if (MediaUploader.KindFor(file.ContentType) != "image")
        {
            ErrorMessage = "Choose an image for the hero.";
            return;
        }
        if (uploader.Validate(file) is { } problem)
        {
            ErrorMessage = problem;
            return;
        }
        HeroProgress = 0;
        var result = await uploader.UploadAsync(file, "blog_hero", new Progress<double>(p => HeroProgress = p));
        if (result.Status != "ready")
        {
            ErrorMessage = "The image couldn't be processed. Try another one.";
            return;
        }
        HeroMediaId = result.Id;
        HeroUrl = result.PreviewUrl ?? result.Url;
        if (HeroAlt.Length > 0) await media.SetAltTextAsync(result.Id, HeroAlt.Trim());
    });

    [RelayCommand]
    private void RemoveHeroImage()
    {
        HeroMediaId = null;
        HeroUrl = null;
        HeroAlt = "";
    }

    /// <summary>A slug from a title: lowercase letters, numbers and hyphens.</summary>
    public static string Slugify(string title)
    {
        var normalized = title.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in normalized)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(lower);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > 120) slug = slug[..120].TrimEnd('-');
        return slug.Length == 0 ? "post" : slug;
    }
}
