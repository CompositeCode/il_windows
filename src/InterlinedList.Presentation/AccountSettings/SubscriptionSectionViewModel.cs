using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>Usage against a Free limit.</summary>
public sealed record UsageMeter(string Label, long Used, long Limit)
{
    public double Fraction => Limit <= 0 ? 0 : Math.Min(1, (double)Used / Limit);
    public bool AtLimit => Limit > 0 && Used >= Limit;
    public string Text => $"{Used} of {Limit}";
}

/// <summary>Settings → Subscription (spec §10.3). Native apps don't take payment: Upgrade opens the website.</summary>
public sealed partial class SubscriptionSectionViewModel : SettingsSectionViewModel
{
    private readonly AppSession _session;
    private readonly AccountClient _account;
    private readonly SettingsClient _settings;
    private readonly ILauncher _launcher;

    public SubscriptionSectionViewModel(AppSession session, AccountClient account, SettingsClient settings, ILauncher launcher,
        INavigationService navigation) : base(navigation)
    {
        _session = session;
        _account = account;
        _settings = settings;
        _launcher = launcher;
    }

    public ObservableCollection<UsageMeter> Meters { get; } = new();

    [ObservableProperty] private string _plan = "free";
    [ObservableProperty] private string? _upgradeUrl;
    [ObservableProperty] private bool _isOrganizationProvided;
    [ObservableProperty] private string? _renewalText;
    [ObservableProperty] private string? _aiText;
    [ObservableProperty] private bool _hasOwnSubscription;

    /// <summary>True after Upgrade was opened, until the plan is re-read on the next activation.</summary>
    public bool AwaitingUpgrade { get; private set; }

    public bool IsStandard => Plan == "standard";
    public bool IsFree => !IsStandard;
    public bool CanManageBilling => IsStandard && !IsOrganizationProvided || HasOwnSubscription;

    public string PlanLabel => IsStandard
        ? IsOrganizationProvided ? "Standard (provided by your organization)" : "Standard"
        : "Free";

    partial void OnPlanChanged(string value) => RaisePlan();
    partial void OnIsOrganizationProvidedChanged(bool value) => RaisePlan();
    partial void OnHasOwnSubscriptionChanged(bool value) => RaisePlan();

    private void RaisePlan()
    {
        OnPropertyChanged(nameof(IsStandard));
        OnPropertyChanged(nameof(IsFree));
        OnPropertyChanged(nameof(PlanLabel));
        OnPropertyChanged(nameof(CanManageBilling));
    }

    protected override async Task LoadCoreAsync()
    {
        await LoadPlanAsync();
        try
        {
            var ai = await _account.GetAiStatusAsync();
            _session.Ai = ai;
            ApplyAi(ai);
        }
        catch (ApiException)
        {
            ApplyAi(_session.Ai);
        }
        // Subscription details are a SubstratalApps read; a platform-session error shouldn't hide the plan.
        try
        {
            ApplySubscription(await _settings.GetSubscriptionAsync());
        }
        catch (ApiException e) when (e.Is(ErrorCodes.PlatformSessionRequired))
        {
            NeedsSignInAgain = true;
            StatusMessage = "Sign in again to see billing details.";
        }
    }

    private async Task LoadPlanAsync()
    {
        var plan = await _account.GetPlanAsync();
        _session.Plan = plan;
        ApplyPlan(plan);
    }

    private void ApplyPlan(PlanStatus plan)
    {
        Plan = plan.Plan;
        UpgradeUrl = plan.UpgradeUrl;
        Meters.Clear();
        if (plan.Plan != "standard")
        {
            Meters.Add(new UsageMeter("Lists", plan.Usage.Lists, plan.FreeLimits.Lists));
            Meters.Add(new UsageMeter("Documents", plan.Usage.Documents, plan.FreeLimits.Documents));
            Meters.Add(new UsageMeter("Scheduled messages", plan.Usage.ScheduledMessages, plan.FreeLimits.ScheduledMessages));
        }
    }

    private void ApplyAi(AiStatus? ai)
    {
        if (ai is null)
        {
            AiText = null;
            return;
        }
        if (!ai.Enabled)
        {
            AiText = ai.Reason == "plan_required" ? "AI features are part of Standard." : "AI isn't available right now.";
            return;
        }
        var parts = new List<string>();
        if (ai.RemainingToday is { } left && ai.ActionsPerDay is { } perDay) parts.Add($"{left} of {perDay} AI actions left today");
        if (ai.RemainingBudgetUsd is { } budget && ai.MonthlyBudgetUsd is { } monthly)
            parts.Add($"{budget.ToString("C", CultureInfo.GetCultureInfo("en-US"))} of {monthly.ToString("C", CultureInfo.GetCultureInfo("en-US"))} monthly budget left");
        AiText = parts.Count > 0 ? string.Join(" · ", parts) : "AI is available.";
    }

    private void ApplySubscription(UserSubscription sub)
    {
        if (sub.Plan is { Length: > 0 } p) Plan = p;
        IsOrganizationProvided = sub.PlanSources?.Any(s => s.Type == "organization") == true &&
                                 sub.PlanSources.All(s => s.Type != "user");
        var own = sub.Subscription;
        HasOwnSubscription = own is not null && own.Status is "active" or "trialing" or "past_due";
        RenewalText = null;
        if (own is not null && DateTimeOffset.TryParse(own.CurrentPeriodEnd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end))
        {
            var date = end.ToLocalTime().ToString("D", CultureInfo.CurrentCulture);
            RenewalText = own.CancelAtPeriodEnd == true || own.Status == "canceled" ? $"Ends on {date}" : $"Renews on {date}";
            if (own.Status == "past_due") RenewalText += " · Payment is past due";
        }
    }

    /// <summary>Opens <c>upgrade_url</c> in the browser; the plan is re-read when the app is activated again.</summary>
    [RelayCommand]
    private async Task UpgradeAsync()
    {
        var url = UpgradeUrl ?? _session.Plan?.UpgradeUrl;
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            ErrorMessage = "Upgrading isn't available right now.";
            return;
        }
        AwaitingUpgrade = true;
        await _launcher.OpenAsync(uri);
    }

    /// <summary>
    /// Call when the app window is activated again: after Upgrade (or billing changes) it re-reads
    /// <c>GET /v1/me/plan</c>. The new plan applies to the device token on its next request.
    /// </summary>
    public async Task RefreshOnActivateAsync()
    {
        if (!AwaitingUpgrade && IsLoaded is false) return;
        var ok = await SectionRunAsync(async () =>
        {
            await LoadPlanAsync();
            await _session.RefreshCapabilitiesAsync();
        }, showBusy: false);
        if (ok && IsStandard) AwaitingUpgrade = false;
        if (ok && IsStandard) MarkSaved("You're on Standard.");
    }

    [RelayCommand]
    private async Task ManageBillingAsync()
    {
        RedirectSession? portal = null;
        if (!await SectionRunAsync(async () => portal = await _settings.CreateBillingPortalAsync(SettingsLinks.BillingReturn)) || portal is null)
            return;
        if (Uri.TryCreate(portal.Url, UriKind.Absolute, out var uri))
        {
            AwaitingUpgrade = true; // billing changes are re-read on activation too
            await _launcher.OpenAsync(uri);
        }
    }
}
