using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>A person on the blocked, muted or follow-request lists.</summary>
public sealed record PersonItem(string Id, string Handle, string DisplayName, string? AvatarUrl, DateTimeOffset? MutedUntil = null)
{
    public string Display => string.IsNullOrEmpty(DisplayName) ? "@" + Handle : $"{DisplayName} (@{Handle})";

    public string? MuteText => MutedUntil is { } until
        ? "Muted until " + until.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : null;

    public static PersonItem From(Profile p) => new(p.Id, p.Handle, p.DisplayName, p.AvatarUrl);

    public static PersonItem From(MutedProfile p) => new(p.Id, p.Handle, p.DisplayName, p.AvatarUrl,
        DateTimeOffset.TryParse(p.MutedUntil, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until) ? until : null);
}

/// <summary>A muted word or hashtag.</summary>
public sealed record MutedWordItem(string Id, string Phrase, bool WholeWord, DateTimeOffset? Until)
{
    public bool IsExpired => Until is { } u && u <= DateTimeOffset.UtcNow;

    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (WholeWord) parts.Add("Whole word");
            parts.Add(Until is { } u
                ? (IsExpired ? "Expired " : "Until ") + u.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                : "Forever");
            return string.Join(" · ", parts);
        }
    }

    public static MutedWordItem From(MutedWord w) => new(w.Id, w.Phrase, w.WholeWord,
        DateTimeOffset.TryParse(w.Until, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var u) ? u : null);
}

/// <summary>Settings → Privacy &amp; Safety (spec §10.6).</summary>
public sealed partial class PrivacySectionViewModel : SettingsSectionViewModel
{
    public const int MutedWordMax = 100;

    public static readonly IReadOnlyList<Choice> DmPolicyChoices =
        [new("mutuals", "People who follow each other"), new("following", "Anyone I follow"), new("anyone", "Anyone")];
    public static readonly IReadOnlyList<Choice> MentionPolicyChoices =
        [new("anyone", "Anyone"), new("following", "People I follow"), new("nobody", "Nobody")];
    public static readonly IReadOnlyList<Choice> DurationChoices =
        [new("24h", "24 hours"), new("7d", "7 days"), new("30d", "30 days"), new("forever", "Forever")];

    private readonly AppSession _session;
    private readonly AccountClient _account;
    private readonly PrivacyClient _privacy;
    private readonly Badges _badges;
    private readonly IDialogService _dialogs;
    private bool _applying;

    public PrivacySectionViewModel(AppSession session, AccountClient account, PrivacyClient privacy, Badges badges, IDialogService dialogs,
        INavigationService navigation) : base(navigation)
    {
        _session = session;
        _account = account;
        _privacy = privacy;
        _badges = badges;
        _dialogs = dialogs;
    }

    public const string PrivateExplanation =
        "When your account is private, people ask to follow you and you approve each request. Only your followers see your " +
        "followers-only messages; public messages stay public.";

    public string PrivateExplanationText => PrivateExplanation;

    public ObservableCollection<PersonItem> Blocked { get; } = new();
    public ObservableCollection<PersonItem> Muted { get; } = new();
    public ObservableCollection<MutedWordItem> MutedWords { get; } = new();
    public ObservableCollection<PersonItem> IncomingRequests { get; } = new();
    public ObservableCollection<PersonItem> OutgoingRequests { get; } = new();

    [ObservableProperty] private bool _isPrivate;
    [ObservableProperty] private string _dmPolicy = "mutuals";
    [ObservableProperty] private string _mentionPolicy = "anyone";
    [ObservableProperty] private bool _discoverable = true;
    [ObservableProperty] private bool _noindex;

    [ObservableProperty] private string _newMutedWord = "";
    [ObservableProperty] private string _newMutedWordDuration = "forever";
    [ObservableProperty] private bool _newMutedWordWholeWord;

    public int IncomingRequestCount => IncomingRequests.Count;

    protected override async Task LoadCoreAsync()
    {
        var settings = await _account.GetSettingsAsync();
        _session.Settings = settings;
        ApplySettings(settings);
        await Task.WhenAll(LoadBlocksAsync(), LoadMutesAsync(), LoadMutedWordsAsync(), LoadFollowRequestsAsync());
    }

    private void ApplySettings(Settings s)
    {
        _applying = true;
        try
        {
            IsPrivate = s.Resolved.PrivateAccount ?? s.Projected.IsPrivate;
            DmPolicy = s.Resolved.DmPolicy ?? s.Projected.DmPolicy;
            MentionPolicy = s.Resolved.MentionPolicy ?? s.Projected.MentionPolicy;
            Discoverable = s.Resolved.Discoverable ?? s.Projected.Discoverable;
            Noindex = s.Resolved.Noindex ?? s.Projected.Noindex;
        }
        finally
        {
            _applying = false;
        }
    }

    // `is_private` is written as is_private and read back as private_account / projected.is_private.
    partial void OnIsPrivateChanged(bool value) => _ = PatchAsync("is_private", value);
    partial void OnDmPolicyChanged(string value) => _ = PatchAsync("dm_policy", value);
    partial void OnMentionPolicyChanged(string value) => _ = PatchAsync("mention_policy", value);
    partial void OnDiscoverableChanged(bool value) => _ = PatchAsync("discoverable", value);
    partial void OnNoindexChanged(bool value) => _ = PatchAsync("noindex", value);

    private Task _lastPatch = Task.CompletedTask;

    /// <summary>Waits for the last settings write.</summary>
    public Task WhenSavedAsync() => _lastPatch;

    private Task PatchAsync(string key, object value)
    {
        if (_applying) return Task.CompletedTask;
        SavedText = null;
        var previous = _lastPatch;
        _lastPatch = Run();
        return _lastPatch;

        async Task Run()
        {
            await previous;
            var ok = await SectionRunAsync(async () =>
            {
                var settings = await _account.PatchSettingsAsync(new Dictionary<string, object?> { [key] = value });
                _session.Settings = settings;
                if (_session.Me is { } me && key == "is_private") me.IsPrivate = settings.Projected.IsPrivate;
            }, showBusy: false);
            if (ok) MarkSaved();
            else if (_session.Settings is { } current) ApplySettings(current);
        }
    }

    // ── Blocks ──

    private async Task LoadBlocksAsync()
    {
        var people = await _privacy.AllAsync(p => _privacy.GetBlocksAsync(p));
        Blocked.Clear();
        foreach (var p in people) Blocked.Add(PersonItem.From(p));
    }

    [RelayCommand]
    private async Task UnblockAsync(PersonItem? person)
    {
        if (person is null) return;
        if (!await _dialogs.ConfirmAsync("Unblock", $"Unblock {person.Display}? They'll be able to see and follow you again.", "Unblock")) return;
        if (await SectionRunAsync(async () =>
            {
                await _privacy.UnblockAsync(person.Id);
                Blocked.Remove(person);
            }))
            MarkSaved($"Unblocked @{person.Handle}.");
    }

    // ── Mutes ──

    private async Task LoadMutesAsync()
    {
        var people = await _privacy.AllAsync(p => _privacy.GetMutesAsync(p));
        Muted.Clear();
        foreach (var p in people) Muted.Add(PersonItem.From(p));
    }

    [RelayCommand]
    private async Task UnmuteAsync(PersonItem? person)
    {
        if (person is null) return;
        if (await SectionRunAsync(async () =>
            {
                await _privacy.UnmuteAsync(person.Id);
                Muted.Remove(person);
            }))
            MarkSaved($"Unmuted @{person.Handle}.");
    }

    /// <summary>Changes how long a person stays muted (<see cref="DurationChoices"/> value).</summary>
    public async Task SetMuteDurationAsync(PersonItem person, string duration)
    {
        var until = UntilFor(duration, DateTimeOffset.UtcNow);
        if (await SectionRunAsync(async () =>
            {
                await _privacy.MuteAsync(person.Id, until);
                var i = Muted.IndexOf(person);
                if (i >= 0) Muted[i] = person with { MutedUntil = until };
            }))
            MarkSaved();
    }

    // ── Muted words ──

    private async Task LoadMutedWordsAsync()
    {
        var words = await _privacy.GetMutedWordsAsync();
        MutedWords.Clear();
        foreach (var w in words.OrderBy(w => w.Phrase, StringComparer.CurrentCultureIgnoreCase)) MutedWords.Add(MutedWordItem.From(w));
    }

    /// <summary>When a muted word or mute with this duration ends; null for forever.</summary>
    public static DateTimeOffset? UntilFor(string duration, DateTimeOffset now) => duration switch
    {
        "24h" => now.AddHours(24),
        "7d" => now.AddDays(7),
        "30d" => now.AddDays(30),
        _ => null,
    };

    [RelayCommand]
    private async Task AddMutedWordAsync()
    {
        var phrase = NewMutedWord.Trim();
        if (phrase.Length == 0)
        {
            ErrorMessage = "Enter a word, phrase or #hashtag to mute.";
            return;
        }
        if (phrase.Length > MutedWordMax)
        {
            ErrorMessage = $"Muted words can be up to {MutedWordMax} characters.";
            return;
        }
        if (MutedWords.Any(w => string.Equals(w.Phrase, phrase, StringComparison.CurrentCultureIgnoreCase) && !w.IsExpired))
        {
            ErrorMessage = $"\"{phrase}\" is already muted.";
            return;
        }
        var until = UntilFor(NewMutedWordDuration, DateTimeOffset.UtcNow);
        if (await SectionRunAsync(async () =>
            {
                var word = await _privacy.AddMutedWordAsync(phrase, NewMutedWordWholeWord, until);
                MutedWords.Add(MutedWordItem.From(word));
                NewMutedWord = "";
                NewMutedWordWholeWord = false;
                NewMutedWordDuration = "forever";
            }))
            MarkSaved($"Muted \"{phrase}\".");
    }

    [RelayCommand]
    private async Task RemoveMutedWordAsync(MutedWordItem? word)
    {
        if (word is null) return;
        if (await SectionRunAsync(async () =>
            {
                await _privacy.RemoveMutedWordAsync(word.Id);
                MutedWords.Remove(word);
            }))
            MarkSaved();
    }

    // ── Follow requests ──

    private async Task LoadFollowRequestsAsync()
    {
        var incoming = _privacy.AllAsync(p => _privacy.GetFollowRequestsAsync("incoming", p));
        var outgoing = _privacy.AllAsync(p => _privacy.GetFollowRequestsAsync("outgoing", p));
        await Task.WhenAll(incoming, outgoing);
        IncomingRequests.Clear();
        foreach (var p in incoming.Result) IncomingRequests.Add(PersonItem.From(p));
        OutgoingRequests.Clear();
        foreach (var p in outgoing.Result) OutgoingRequests.Add(PersonItem.From(p));
        OnPropertyChanged(nameof(IncomingRequestCount));
        await RefreshFollowRequestBadgeAsync();
    }

    /// <summary>Updates the Profile badge from <c>GET /v1/me/follow-requests/count</c>.</summary>
    public async Task RefreshFollowRequestBadgeAsync()
    {
        var counts = await _privacy.GetFollowRequestCountsAsync();
        _badges.FollowRequests = (int)counts.Incoming;
    }

    [RelayCommand]
    private async Task ApproveRequestAsync(PersonItem? person)
    {
        if (person is null) return;
        if (await SectionRunAsync(async () =>
            {
                await _privacy.ApproveFollowRequestAsync(person.Id);
                IncomingRequests.Remove(person);
                OnPropertyChanged(nameof(IncomingRequestCount));
                await RefreshFollowRequestBadgeAsync();
            }))
            MarkSaved($"@{person.Handle} now follows you.");
    }

    [RelayCommand]
    private async Task RejectRequestAsync(PersonItem? person)
    {
        if (person is null) return;
        if (await SectionRunAsync(async () =>
            {
                await _privacy.RejectFollowRequestAsync(person.Id);
                IncomingRequests.Remove(person);
                OnPropertyChanged(nameof(IncomingRequestCount));
                await RefreshFollowRequestBadgeAsync();
            }))
            MarkSaved("Request declined.");
    }
}
