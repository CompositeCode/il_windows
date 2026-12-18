using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Links;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>One profile link (URL + label ≤ 60).</summary>
public sealed partial class ProfileLinkItem : ObservableObject
{
    [ObservableProperty] private string _url = "";
    [ObservableProperty] private string _label = "";
}

/// <summary>A pinned message, list or document.</summary>
public sealed record PinnedItem(string Type, string Id)
{
    public string Display => Type switch
    {
        "message" => "Message " + Id,
        "list" => "List " + Id,
        "document" => "Document " + Id,
        _ => Id,
    };
}

/// <summary>Settings → Profile (spec §10.1).</summary>
public sealed partial class ProfileSectionViewModel : SettingsSectionViewModel
{
    public const int DisplayNameMax = 100;
    public const int BioMax = 500;
    public const int LinksMax = 4;
    public const int LinkLabelMax = 60;
    public const int PronounsMax = 40;
    public const int LocationMax = 100;
    public const int PinnedMax = 3;

    /// <summary>
    /// Feature flag for <b>Upload header</b> (gaps.md G36, #533). The server now attaches uploaded
    /// headers, so it's on; turn it off to hide the control if the bug returns.
    /// </summary>
    public static bool HeaderUploadEnabled { get; set; } = true;

    private readonly AppSession _session;
    private readonly AccountClient _account;
    private readonly SettingsClient _settings;
    private readonly IFilePicker _files;
    private readonly IDialogService _dialogs;
    private readonly ILauncher _launcher;
    private readonly IHttpClientFactory? _httpFactory;

    public ProfileSectionViewModel(AppSession session, AccountClient account, SettingsClient settings, IFilePicker files,
        IDialogService dialogs, ILauncher launcher, INavigationService navigation, IHttpClientFactory? httpFactory = null)
        : base(navigation)
    {
        _session = session;
        _account = account;
        _settings = settings;
        _files = files;
        _dialogs = dialogs;
        _launcher = launcher;
        _httpFactory = httpFactory;
    }

    public ObservableCollection<ProfileLinkItem> Links { get; } = new();
    public ObservableCollection<PinnedItem> Pinned { get; } = new();

    public bool ShowHeaderUpload => HeaderUploadEnabled;

    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private string? _avatarUrl;
    [ObservableProperty] private string? _headerUrl;
    [ObservableProperty] private string _bio = "";
    [ObservableProperty] private string _pronouns = "";
    [ObservableProperty] private string _location = "";
    [ObservableProperty] private string _handle = "";
    [ObservableProperty] private string _newHandle = "";
    [ObservableProperty] private string? _handleStatus;
    [ObservableProperty] private bool _handleAvailable;
    [ObservableProperty] private DateTimeOffset? _handleChangeAvailableAt;
    [ObservableProperty] private double _uploadProgress;

    /// <summary>The bio as plain text, for the live preview.</summary>
    public string BioPreview => string.IsNullOrWhiteSpace(Bio) ? "" : Markdig.Markdown.ToPlainText(Bio).Trim();

    public int BioRemaining => BioMax - (Bio?.Length ?? 0);

    public string BioRemainingText => $"{BioRemaining} characters left";

    public bool CanAddLink => Links.Count < LinksMax;

    public bool CanAddPinned => Pinned.Count < PinnedMax;

    public bool CanChangeHandle => HandleChangeAvailableAt is not { } at || at <= DateTimeOffset.UtcNow;

    /// <summary>Explains the 30-day rule, with the date of the next allowed change when known.</summary>
    public string HandleRuleText => HandleChangeAvailableAt is { } at && at > DateTimeOffset.UtcNow
        ? $"You can change your handle again on {at.ToLocalTime().ToString("D", CultureInfo.CurrentCulture)}. Handles can change once every 30 days; your old handle redirects for 90 days."
        : "Handles can change once every 30 days. Your old handle redirects to the new one for 90 days.";

    partial void OnBioChanged(string value)
    {
        OnPropertyChanged(nameof(BioPreview));
        OnPropertyChanged(nameof(BioRemaining));
        OnPropertyChanged(nameof(BioRemainingText));
    }

    partial void OnHandleChangeAvailableAtChanged(DateTimeOffset? value)
    {
        OnPropertyChanged(nameof(CanChangeHandle));
        OnPropertyChanged(nameof(HandleRuleText));
    }

    protected override async Task LoadCoreAsync()
    {
        var me = await _account.GetMeAsync();
        _session.Me = me;
        Apply(me);
    }

    private void Apply(Me me)
    {
        DisplayName = me.DisplayName;
        AvatarUrl = me.AvatarUrl;
        HeaderUrl = me.HeaderUrl;
        Bio = me.Bio ?? "";
        Pronouns = me.Pronouns ?? "";
        Location = me.LocationLabel ?? "";
        Handle = me.Handle;
        Links.Clear();
        foreach (var l in me.Links) Links.Add(new ProfileLinkItem { Url = l.Url, Label = l.Label ?? "" });
        Pinned.Clear();
        foreach (var p in me.Pinned) Pinned.Add(new PinnedItem(p.Type, p.Id));
        HandleChangeAvailableAt = DateTimeOffset.TryParse(me.HandleChangeAvailableAt, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        RaiseCollectionState();
    }

    private void RaiseCollectionState()
    {
        OnPropertyChanged(nameof(CanAddLink));
        OnPropertyChanged(nameof(CanAddPinned));
    }

    /// <summary>Checks the fields against the profile limits; null when valid.</summary>
    public string? Validate()
    {
        if ((Bio?.Length ?? 0) > BioMax) return $"Your bio can be up to {BioMax} characters.";
        if (Links.Count > LinksMax) return $"You can add up to {LinksMax} links.";
        foreach (var link in Links)
        {
            if (!Uri.TryCreate(link.Url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
                return $"\"{link.Url}\" isn't a web address. Links start with https://.";
            if (link.Label.Length > LinkLabelMax) return $"Link labels can be up to {LinkLabelMax} characters.";
        }
        if ((Pronouns?.Length ?? 0) > PronounsMax) return $"Pronouns can be up to {PronounsMax} characters.";
        if ((Location?.Length ?? 0) > LocationMax) return $"Location can be up to {LocationMax} characters.";
        if (Pinned.Count > PinnedMax) return $"You can pin up to {PinnedMax} items.";
        return null;
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        SavedText = null;
        if (Validate() is { } problem)
        {
            ErrorMessage = problem;
            return;
        }
        // Display name and avatar belong to the SubstratalApps account (D-77): never sent here.
        var changes = new Dictionary<string, object?>
        {
            ["bio"] = string.IsNullOrWhiteSpace(Bio) ? null : Bio.Trim(),
            ["links"] = Links.Where(l => !string.IsNullOrWhiteSpace(l.Url))
                .Select(l => string.IsNullOrWhiteSpace(l.Label)
                    ? (object)new { url = l.Url.Trim() }
                    : new { url = l.Url.Trim(), label = l.Label.Trim() }).ToList(),
            ["pronouns"] = string.IsNullOrWhiteSpace(Pronouns) ? null : Pronouns.Trim(),
            ["location_label"] = string.IsNullOrWhiteSpace(Location) ? null : Location.Trim(),
            ["pinned"] = Pinned.Select(p => new { type = p.Type, id = p.Id }).ToList(),
        };
        if (await SectionRunAsync(async () =>
            {
                var me = await _account.PatchProfileAsync(changes);
                _session.Me = me;
                Apply(me);
            }))
            MarkSaved();
    }

    // ── Links ──

    [RelayCommand]
    private void AddLink()
    {
        if (!CanAddLink) return;
        Links.Add(new ProfileLinkItem());
        RaiseCollectionState();
    }

    [RelayCommand]
    private void RemoveLink(ProfileLinkItem? item)
    {
        if (item is not null && Links.Remove(item)) RaiseCollectionState();
    }

    [RelayCommand]
    private void MoveLinkUp(ProfileLinkItem? item) => Move(Links, item, -1);

    [RelayCommand]
    private void MoveLinkDown(ProfileLinkItem? item) => Move(Links, item, +1);

    // ── Pinned ──

    /// <summary>Pins a message, list or document from a pasted link or ID.</summary>
    [RelayCommand]
    private async Task AddPinnedAsync()
    {
        if (!CanAddPinned)
        {
            ErrorMessage = $"You can pin up to {PinnedMax} items.";
            return;
        }
        var text = await _dialogs.PromptAsync("Pin an item", "Paste a link to one of your messages, lists or documents, or its ID.",
            "https://interlinedlist.com/@you/m/…");
        if (string.IsNullOrWhiteSpace(text)) return;
        var item = ParsePinned(text.Trim());
        if (item is null)
        {
            ErrorMessage = "That isn't a link to a message, list or document.";
            return;
        }
        AddPinned(item);
    }

    /// <summary>Adds a pinned item (used by the picker); duplicates are ignored.</summary>
    public void AddPinned(PinnedItem item)
    {
        if (!CanAddPinned || Pinned.Contains(item)) return;
        ErrorMessage = null;
        Pinned.Add(item);
        RaiseCollectionState();
    }

    public static PinnedItem? ParsePinned(string text)
    {
        if (text.StartsWith("m_", StringComparison.Ordinal)) return new PinnedItem("message", text);
        if (text.StartsWith("l_", StringComparison.Ordinal)) return new PinnedItem("list", text);
        if (text.StartsWith("d_", StringComparison.Ordinal)) return new PinnedItem("document", text);
        return LinkRouter.Parse(text) switch
        {
            AppRoute.MessageThread m => new PinnedItem("message", m.MessageId),
            AppRoute.ListById l => new PinnedItem("list", l.ListId),
            AppRoute.DocumentById d => new PinnedItem("document", d.DocumentId),
            _ => null,
        };
    }

    [RelayCommand]
    private void RemovePinned(PinnedItem? item)
    {
        if (item is not null && Pinned.Remove(item)) RaiseCollectionState();
    }

    [RelayCommand]
    private void MovePinnedUp(PinnedItem? item) => Move(Pinned, item, -1);

    [RelayCommand]
    private void MovePinnedDown(PinnedItem? item) => Move(Pinned, item, +1);

    private static void Move<T>(ObservableCollection<T> items, T? item, int delta)
    {
        if (item is null) return;
        var i = items.IndexOf(item);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= items.Count) return;
        items.Move(i, j);
    }

    // ── Display name (SubstratalApps-owned) ──

    [RelayCommand]
    private Task EditDisplayNameOnWebAsync() => _launcher.OpenAsync(SettingsLinks.PlatformAccount);

    // ── Avatar ──

    [RelayCommand]
    private async Task ChangeAvatarAsync()
    {
        var picked = await _files.PickFilesAsync([".png", ".jpg", ".jpeg", ".webp"], multiple: false);
        if (picked.Count == 0) return;
        var file = picked[0];
        if (AvatarProblem(file.ContentType, file.Size) is { } problem)
        {
            ErrorMessage = problem;
            return;
        }
        UploadProgress = 0;
        var progress = new Progress<double>(p => UploadProgress = p);
        if (await SectionRunAsync(async () =>
            {
                await using var stream = file.Open();
                var profile = await _settings.UploadAvatarAsync(stream, file.Name, file.ContentType, file.Size, progress);
                await ApplyAvatarAsync(profile.AvatarUrl);
            }))
            MarkSaved("Avatar updated");
    }

    /// <summary>Sets the avatar from an image on the web: downloads it here, then uses the upload flow.</summary>
    [RelayCommand]
    private async Task AvatarFromUrlAsync()
    {
        var text = await _dialogs.PromptAsync("Avatar from a web address", "Paste the address of a PNG, JPEG or WebP image (up to 2 MB).",
            "https://…");
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
        {
            ErrorMessage = "That isn't a web address.";
            return;
        }
        byte[] bytes;
        string contentType;
        try
        {
            using var http = _httpFactory?.CreateClient("uploads") ?? new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(30);
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
            {
                ErrorMessage = $"Couldn't download that image ({(int)response.StatusCode}).";
                return;
            }
            contentType = response.Content.Headers.ContentType?.MediaType ?? MediaUploader.ContentTypeFor(uri.AbsolutePath);
            if (response.Content.Headers.ContentLength is > SettingsClient.AvatarMaxBytes)
            {
                ErrorMessage = "Avatars can be at most 2 MB.";
                return;
            }
            bytes = await response.Content.ReadAsByteArrayAsync();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            ErrorMessage = "Couldn't download that image. Check the address and your connection.";
            return;
        }
        if (AvatarProblem(contentType, bytes.Length) is { } problem)
        {
            ErrorMessage = problem;
            return;
        }
        var name = Path.GetFileName(uri.AbsolutePath);
        if (string.IsNullOrEmpty(name)) name = "avatar";
        if (await SectionRunAsync(async () =>
            {
                using var stream = new MemoryStream(bytes);
                var profile = await _settings.UploadAvatarAsync(stream, name, contentType, bytes.Length);
                await ApplyAvatarAsync(profile.AvatarUrl);
            }))
            MarkSaved("Avatar updated");
    }

    public static string? AvatarProblem(string contentType, long size)
    {
        if (!SettingsClient.AvatarContentTypes.Contains(contentType, StringComparer.OrdinalIgnoreCase))
            return "Use a PNG, JPEG or WebP image.";
        if (size <= 0 || size > SettingsClient.AvatarMaxBytes) return "Avatars can be at most 2 MB.";
        return null;
    }

    [RelayCommand]
    private async Task RemoveAvatarAsync()
    {
        if (!await _dialogs.ConfirmAsync("Remove avatar", "Remove your avatar? It's removed from every SubstratalApps app.", "Remove", destructive: true))
            return;
        if (await SectionRunAsync(async () =>
            {
                await _settings.RemoveAvatarAsync();
                await ApplyAvatarAsync(null);
            }))
            MarkSaved("Avatar removed");
    }

    private async Task ApplyAvatarAsync(string? url)
    {
        AvatarUrl = url;
        try
        {
            var me = await _account.GetMeAsync();
            _session.Me = me;
            AvatarUrl = me.AvatarUrl ?? url;
        }
        catch (ApiException)
        {
            if (_session.Me is { } current) current.AvatarUrl = url;
        }
    }

    // ── Header ──

    [RelayCommand]
    private async Task UploadHeaderAsync()
    {
        if (!HeaderUploadEnabled) return;
        var picked = await _files.PickFilesAsync([".png", ".jpg", ".jpeg", ".webp", ".gif"], multiple: false);
        if (picked.Count == 0) return;
        var file = picked[0];
        if (!file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "Choose an image for your header.";
            return;
        }
        var limit = _session.Limits?.Limits.ImageMaxBytes ?? 0;
        if (limit > 0 && file.Size > limit)
        {
            ErrorMessage = $"{file.Name} is larger than {limit / 1_000_000:0} MB.";
            return;
        }
        UploadProgress = 0;
        var progress = new Progress<double>(p => UploadProgress = p);
        if (await SectionRunAsync(async () =>
            {
                await using var stream = file.Open();
                var me = await _settings.UploadHeaderAsync(stream, file.Name, file.ContentType, file.Size, progress);
                _session.Me = me;
                HeaderUrl = me.HeaderUrl;
            }))
            MarkSaved("Header updated");
    }

    [RelayCommand]
    private async Task RemoveHeaderAsync()
    {
        if (!await _dialogs.ConfirmAsync("Remove header", "Remove your profile header image?", "Remove", destructive: true)) return;
        if (await SectionRunAsync(async () =>
            {
                var me = await _settings.SetHeaderAsync(null);
                _session.Me = me;
                HeaderUrl = me.HeaderUrl;
            }))
            MarkSaved("Header removed");
    }

    // ── Handle ──

    partial void OnNewHandleChanged(string value)
    {
        HandleAvailable = false;
        HandleStatus = null;
        _ = CheckHandleAsync(value);
    }

    private async Task CheckHandleAsync(string value)
    {
        var handle = value.Trim().TrimStart('@').ToLowerInvariant();
        if (handle.Length == 0) return;
        if (handle == Handle.ToLowerInvariant())
        {
            HandleStatus = "That's your handle now.";
            return;
        }
        if (!System.Text.RegularExpressions.Regex.IsMatch(handle, "^[a-z0-9_]{3,30}$"))
        {
            HandleStatus = "3–30 letters, numbers or underscores.";
            return;
        }
        try
        {
            var result = await _account.CheckHandleAsync(handle);
            if (NewHandle.Trim().TrimStart('@').ToLowerInvariant() != handle) return; // typed on
            HandleAvailable = result.Available;
            HandleStatus = result.Available ? "Available" : result.Reason switch
            {
                "taken" or null => "That handle is taken.",
                "reserved" => "That handle is reserved.",
                var r => r,
            };
        }
        catch (ApiException e)
        {
            HandleStatus = ErrorPresenter.Describe(e);
        }
    }

    [RelayCommand]
    private async Task ChangeHandleAsync()
    {
        var handle = NewHandle.Trim().TrimStart('@').ToLowerInvariant();
        if (handle.Length == 0 || handle == Handle.ToLowerInvariant()) return;
        if (!await _dialogs.ConfirmAsync("Change handle",
                $"Change your handle from @{Handle} to @{handle}? You can change it again in 30 days, and @{Handle} redirects to you for 90 days.",
                "Change handle"))
            return;
        var ok = await SectionRunAsync(async () =>
        {
            var me = await _account.ChangeHandleAsync(handle);
            _session.Me = me;
            Apply(me);
            NewHandle = "";
            HandleStatus = null;
        });
        if (ok)
        {
            MarkSaved("Handle changed");
            return;
        }
        if (LastError is { } e && (e.Is("handle_change_too_soon") || e.Is(ErrorCodes.RateLimited)))
        {
            // GET /v1/me carries the date of the next allowed change; the 429's retry_after is the fallback.
            DateTimeOffset? next = null;
            try
            {
                var me = await _account.GetMeAsync();
                if (DateTimeOffset.TryParse(me.HandleChangeAvailableAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at2))
                    next = at2;
            }
            catch (ApiException)
            {
            }
            if (next is null && RetryAfter(e) is { } wait) next = DateTimeOffset.UtcNow + wait;
            if (next is not null) HandleChangeAvailableAt = next;
            ErrorMessage = HandleChangeAvailableAt is { } at && at > DateTimeOffset.UtcNow
                ? $"You can change your handle once every 30 days. Next change: {at.ToLocalTime().ToString("D", CultureInfo.CurrentCulture)}."
                : "You can change your handle once every 30 days.";
        }
        else if (LastError is { } taken && taken.Is(ErrorCodes.HandleTaken))
        {
            HandleAvailable = false;
            HandleStatus = "That handle is taken.";
        }
    }

    private static TimeSpan? RetryAfter(ApiException e)
    {
        if (e.Details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("retry_after", out var r))
        {
            if (r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out var secs)) return TimeSpan.FromSeconds(secs);
            if (r.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(r.GetString(), out var when)) return when - DateTimeOffset.UtcNow;
        }
        return e.RetryAfter;
    }
}
