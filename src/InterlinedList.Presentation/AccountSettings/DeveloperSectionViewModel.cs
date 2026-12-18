using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>A checkbox for a token scope or webhook event.</summary>
public sealed partial class OptionItem(string value) : ObservableObject
{
    public string Value { get; } = value;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>A personal access token on the list.</summary>
public sealed record TokenItem(ApiToken Token)
{
    public string Id => Token.Id;
    public string Name => Token.Name;
    public string Scopes => string.Join(", ", Token.Scopes);
    public bool IsRevoked => Token.RevokedAt is not null;
    public bool IsExpired => Parse(Token.ExpiresAt) is { } e && e <= DateTimeOffset.UtcNow;
    public bool CanRevoke => !IsRevoked && !IsExpired;

    public string Detail
    {
        get
        {
            var parts = new List<string> { Token.Prefix + "…" };
            if (IsRevoked) parts.Add("Revoked");
            else if (Parse(Token.ExpiresAt) is { } e) parts.Add((IsExpired ? "Expired " : "Expires ") + e.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
            else parts.Add("Never expires");
            parts.Add(Parse(Token.LastUsedAt) is { } u ? "Last used " + u.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "Never used");
            return string.Join(" · ", parts);
        }
    }

    internal static DateTimeOffset? Parse(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}

/// <summary>A webhook on the list.</summary>
public sealed record WebhookItem(Webhook Webhook)
{
    public string Id => Webhook.Id;
    public string Url => Webhook.Url;
    public string Status => Webhook.Status;
    public bool IsPaused => Webhook.Status == "paused";
    public bool IsDisabled => Webhook.Status == "disabled";
    public string Events => string.Join(", ", Webhook.Events);

    public string StatusText => Webhook.Status switch
    {
        "active" => Webhook.FailureCount > 0 ? $"Active · {Webhook.FailureCount} failed deliveries" : "Active",
        "paused" => "Paused",
        "disabled" => "Turned off after repeated failures — resume to try again",
        var s => s,
    };
}

/// <summary>One delivery attempt.</summary>
public sealed record DeliveryItem(WebhookDelivery Delivery)
{
    public string Id => Delivery.Id;
    public bool Succeeded => Delivery.StatusCode is >= 200 and < 300;

    public string Text =>
        $"{(TokenItem.Parse(Delivery.CreatedAt) is { } at ? at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "")} · " +
        $"{(Delivery.StatusCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "No response")} · attempt {Delivery.Attempt}" +
        (Delivery.DurationMs is { } ms ? $" · {ms} ms" : "");
}

/// <summary>One row of the usage table.</summary>
public sealed record UsageRow(string Label, long Requests, long Errors)
{
    public string Summary => $"{Requests:N0} requests · {Errors:N0} errors";
}

/// <summary>Settings → Developer (spec §10.8): tokens, webhooks and usage.</summary>
public sealed partial class DeveloperSectionViewModel : SettingsSectionViewModel
{
    public static readonly IReadOnlyList<int> ExpiryChoices = [30, 90, 365];
    public static readonly IReadOnlyList<string> SyncPresetScopes = ["documents:read", "documents:write"];

    public const string TwoFactorNote =
        "Creating tokens and webhooks needs two-factor authentication: you'll be asked for a code from your authenticator app. " +
        "Turn it on in Settings → Account first.";

    public string TwoFactorNoteText => TwoFactorNote;

    private readonly AppSession _session;
    private readonly DeveloperClient _client;
    private readonly StepUpService _stepUp;
    private readonly IDialogService _dialogs;
    private readonly IClipboard _clipboard;
    private readonly ILauncher _launcher;

    public DeveloperSectionViewModel(AppSession session, DeveloperClient client, StepUpService stepUp, IDialogService dialogs,
        IClipboard clipboard, ILauncher launcher, INavigationService navigation) : base(navigation)
    {
        _session = session;
        _client = client;
        _stepUp = stepUp;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _launcher = launcher;
        foreach (var s in DeveloperClient.TokenScopes) Scopes.Add(new OptionItem(s));
        foreach (var e in DeveloperClient.WebhookEvents) WebhookEvents.Add(new OptionItem(e));
    }

    public int MaxTokens => (int)(_session.Limits?.Limits.ApiTokens is > 0 ? _session.Limits.Limits.ApiTokens : 20);
    public int MaxWebhooks => (int)(_session.Limits?.Limits.OutboundWebhooks is > 0 ? _session.Limits.Limits.OutboundWebhooks : 5);

    // ── Tokens ──

    public ObservableCollection<TokenItem> Tokens { get; } = new();
    public ObservableCollection<OptionItem> Scopes { get; } = new();

    [ObservableProperty] private string _newTokenName = "";
    [ObservableProperty] private int _newTokenExpiryDays = 90;

    /// <summary>The new <c>ilp_…</c> token, shown once.</summary>
    [ObservableProperty] private string? _createdToken;

    public int ActiveTokenCount => Tokens.Count(t => t.CanRevoke);

    [RelayCommand]
    private void ApplySyncPreset()
    {
        foreach (var s in Scopes) s.IsSelected = SyncPresetScopes.Contains(s.Value);
        if (string.IsNullOrWhiteSpace(NewTokenName)) NewTokenName = "Sync app";
    }

    [RelayCommand]
    private async Task CreateTokenAsync()
    {
        var name = NewTokenName.Trim();
        var scopes = Scopes.Where(s => s.IsSelected).Select(s => s.Value).ToList();
        if (name.Length is 0 or > 80)
        {
            ErrorMessage = "Give the token a name (up to 80 characters).";
            return;
        }
        if (scopes.Count == 0)
        {
            ErrorMessage = "Choose at least one scope.";
            return;
        }
        if (ActiveTokenCount >= MaxTokens)
        {
            ErrorMessage = $"You can have up to {MaxTokens} active tokens. Revoke one first.";
            return;
        }
        if (!ExpiryChoices.Contains(NewTokenExpiryDays)) NewTokenExpiryDays = 90;
        ApiTokenCreated? created = null;
        if (!await SectionRunAsync(async () => created = await _stepUp.RunAsync(() => _client.CreateTokenAsync(name, scopes, NewTokenExpiryDays)))
            || created is null)
            return;
        CreatedToken = created.Token;
        NewTokenName = "";
        foreach (var s in Scopes) s.IsSelected = false;
        await SectionRunAsync(LoadTokensAsync, showBusy: false);
        MarkSaved("Token created. Copy it now — it won't be shown again.");
    }

    [RelayCommand]
    private void CopyCreatedToken()
    {
        if (CreatedToken is null) return;
        _clipboard.SetText(CreatedToken);
        StatusMessage = "Token copied.";
    }

    [RelayCommand]
    private void DismissCreatedToken() => CreatedToken = null;

    [RelayCommand]
    private async Task RevokeTokenAsync(TokenItem? token)
    {
        if (token is null) return;
        if (!await _dialogs.ConfirmAsync("Revoke token", $"Revoke \"{token.Name}\"? Apps using it stop working at once.", "Revoke", destructive: true))
            return;
        if (await SectionRunAsync(async () =>
            {
                await _client.RevokeTokenAsync(token.Id);
                await LoadTokensAsync();
            }))
            MarkSaved("Token revoked.");
    }

    private async Task LoadTokensAsync()
    {
        var tokens = await _client.ListTokensAsync();
        Tokens.Clear();
        foreach (var t in tokens) Tokens.Add(new TokenItem(t));
        OnPropertyChanged(nameof(ActiveTokenCount));
    }

    // ── Webhooks ──

    public ObservableCollection<WebhookItem> Webhooks { get; } = new();
    public ObservableCollection<OptionItem> WebhookEvents { get; } = new();
    public ObservableCollection<DeliveryItem> Deliveries { get; } = new();

    [ObservableProperty] private string _newWebhookUrl = "";

    /// <summary>The signing secret of a new webhook or a rotated one, shown once.</summary>
    [ObservableProperty] private string? _shownSecret;

    [ObservableProperty] private WebhookItem? _selectedWebhook;
    [ObservableProperty] private string _editWebhookUrl = "";

    /// <summary>Events chosen while editing the selected webhook.</summary>
    public ObservableCollection<OptionItem> EditWebhookEvents { get; } = new();

    private async Task LoadWebhooksAsync()
    {
        var list = await _client.ListWebhooksAsync();
        if (list.Events.Count > 0 && !list.Events.SequenceEqual(WebhookEvents.Select(e => e.Value)))
        {
            var selected = WebhookEvents.Where(e => e.IsSelected).Select(e => e.Value).ToHashSet();
            WebhookEvents.Clear();
            foreach (var e in list.Events) WebhookEvents.Add(new OptionItem(e) { IsSelected = selected.Contains(e) });
        }
        var selectedId = SelectedWebhook?.Id;
        Webhooks.Clear();
        foreach (var w in list.Data) Webhooks.Add(new WebhookItem(w));
        if (selectedId is not null) SelectedWebhook = Webhooks.FirstOrDefault(w => w.Id == selectedId);
    }

    [RelayCommand]
    private async Task CreateWebhookAsync()
    {
        var url = NewWebhookUrl.Trim();
        var events = WebhookEvents.Where(e => e.IsSelected).Select(e => e.Value).ToList();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
        {
            ErrorMessage = "Webhook addresses must start with https://.";
            return;
        }
        if (events.Count == 0)
        {
            ErrorMessage = "Choose at least one event.";
            return;
        }
        if (Webhooks.Count >= MaxWebhooks)
        {
            ErrorMessage = $"You can have up to {MaxWebhooks} webhooks. Delete one first.";
            return;
        }
        WebhookCreated? created = null;
        if (!await SectionRunAsync(async () => created = await _stepUp.RunAsync(() => _client.CreateWebhookAsync(url, events))) || created is null)
            return;
        ShownSecret = created.Secret;
        NewWebhookUrl = "";
        foreach (var e in WebhookEvents) e.IsSelected = false;
        await SectionRunAsync(LoadWebhooksAsync, showBusy: false);
        MarkSaved("Webhook added. Copy the signing secret now — it won't be shown again.");
    }

    [RelayCommand]
    private void CopySecret()
    {
        if (ShownSecret is null) return;
        _clipboard.SetText(ShownSecret);
        StatusMessage = "Signing secret copied.";
    }

    [RelayCommand]
    private void DismissSecret() => ShownSecret = null;

    partial void OnSelectedWebhookChanged(WebhookItem? value)
    {
        EditWebhookEvents.Clear();
        Deliveries.Clear();
        if (value is null)
        {
            EditWebhookUrl = "";
            return;
        }
        EditWebhookUrl = value.Url;
        foreach (var e in WebhookEvents.Select(e => e.Value).Union(value.Webhook.Events))
            EditWebhookEvents.Add(new OptionItem(e) { IsSelected = value.Webhook.Events.Contains(e) });
        _ = SectionRunAsync(() => LoadDeliveriesAsync(value), showBusy: false);
    }

    [RelayCommand]
    private async Task SaveWebhookAsync()
    {
        if (SelectedWebhook is not { } hook) return;
        var url = EditWebhookUrl.Trim();
        var events = EditWebhookEvents.Where(e => e.IsSelected).Select(e => e.Value).ToList();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
        {
            ErrorMessage = "Webhook addresses must start with https://.";
            return;
        }
        if (events.Count == 0)
        {
            ErrorMessage = "Choose at least one event.";
            return;
        }
        if (await SectionRunAsync(async () =>
            {
                var updated = await _client.UpdateWebhookAsync(hook.Id, url, events);
                ReplaceWebhook(updated);
            }))
            MarkSaved();
    }

    [RelayCommand]
    private async Task ToggleWebhookPausedAsync(WebhookItem? hook)
    {
        if (hook is null) return;
        var status = hook.Status == "active" ? "paused" : "active";
        if (await SectionRunAsync(async () => ReplaceWebhook(await _client.UpdateWebhookAsync(hook.Id, status: status))))
            MarkSaved(status == "paused" ? "Webhook paused." : "Webhook resumed.");
    }

    private void ReplaceWebhook(Webhook updated)
    {
        var i = Webhooks.ToList().FindIndex(w => w.Id == updated.Id);
        var item = new WebhookItem(updated);
        if (i >= 0) Webhooks[i] = item;
        if (SelectedWebhook?.Id == updated.Id) SelectedWebhook = item;
    }

    [RelayCommand]
    private async Task DeleteWebhookAsync(WebhookItem? hook)
    {
        if (hook is null) return;
        if (!await _dialogs.ConfirmAsync("Delete webhook", $"Delete the webhook for {hook.Url}?", "Delete", destructive: true)) return;
        if (await SectionRunAsync(async () =>
            {
                await _client.DeleteWebhookAsync(hook.Id);
                if (SelectedWebhook?.Id == hook.Id) SelectedWebhook = null;
                await LoadWebhooksAsync();
            }))
            MarkSaved("Webhook deleted.");
    }

    [RelayCommand]
    private async Task SendTestAsync(WebhookItem? hook)
    {
        hook ??= SelectedWebhook;
        if (hook is null) return;
        if (await SectionRunAsync(async () =>
            {
                await _client.SendTestAsync(hook.Id);
                if (SelectedWebhook?.Id == hook.Id) await LoadDeliveriesAsync(hook);
            }))
            MarkSaved("Test event sent.");
    }

    [RelayCommand]
    private async Task RotateSecretAsync(WebhookItem? hook)
    {
        hook ??= SelectedWebhook;
        if (hook is null) return;
        if (!await _dialogs.ConfirmAsync("Rotate signing secret",
                "Make a new signing secret? The current one stops working at once, so update your receiver right away.", "Rotate"))
            return;
        WebhookSecret? secret = null;
        if (await SectionRunAsync(async () => secret = await _client.RotateSecretAsync(hook.Id)) && secret is not null)
        {
            ShownSecret = secret.Secret;
            MarkSaved("New signing secret. Copy it now — it won't be shown again.");
        }
    }

    private async Task LoadDeliveriesAsync(WebhookItem hook)
    {
        var deliveries = await _client.ListDeliveriesAsync(hook.Id);
        if (SelectedWebhook?.Id != hook.Id) return;
        Deliveries.Clear();
        foreach (var d in deliveries) Deliveries.Add(new DeliveryItem(d));
    }

    [RelayCommand]
    private async Task RedeliverAsync(DeliveryItem? delivery)
    {
        if (delivery is null || SelectedWebhook is not { } hook) return;
        if (await SectionRunAsync(async () =>
            {
                await _client.RedeliverAsync(hook.Id, delivery.Id);
                await LoadDeliveriesAsync(hook);
            }))
            MarkSaved("Queued for redelivery.");
    }

    // ── Usage ──

    public ObservableCollection<UsageRow> UsageRows { get; } = new();

    [ObservableProperty] private string _usageGroupBy = "token";
    [ObservableProperty] private string? _usageSummary;

    partial void OnUsageGroupByChanged(string value)
    {
        if (IsLoaded) _ = SectionRunAsync(LoadUsageAsync, showBusy: false);
    }

    private async Task LoadUsageAsync()
    {
        var usage = await _client.GetUsageAsync(UsageGroupBy);
        UsageRows.Clear();
        foreach (var row in usage.Data)
        {
            var label = row.TryGetProperty("route", out var r) ? r.GetString() ?? ""
                : row.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? ""
                : row.TryGetProperty("token_id", out var t) ? t.GetString() ?? "" : "";
            UsageRows.Add(new UsageRow(label, Long(row, "requests"), Long(row, "errors")));
        }
        UsageSummary =
            $"AI: {usage.Ai.Actions} actions ({usage.Ai.CostUsd.ToString("C", CultureInfo.GetCultureInfo("en-US"))}) · " +
            $"Storage: {Bytes(usage.MediaStorageBytes)} of {Bytes(usage.MediaStorageLimitBytes)}. " +
            "Only personal access tokens are counted; this app and the website aren't.";
    }

    private static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt64(out var l) ? l : 0;

    public static string Bytes(double bytes) => bytes switch
    {
        >= 1e9 => $"{bytes / 1e9:0.#} GB",
        >= 1e6 => $"{bytes / 1e6:0.#} MB",
        >= 1e3 => $"{bytes / 1e3:0.#} KB",
        _ => $"{bytes:0} bytes",
    };

    [RelayCommand]
    private Task OpenApiReferenceAsync() => _launcher.OpenAsync(SettingsLinks.ApiReference);

    protected override async Task LoadCoreAsync()
    {
        await LoadTokensAsync();
        await LoadWebhooksAsync();
        await LoadUsageAsync();
    }
}
