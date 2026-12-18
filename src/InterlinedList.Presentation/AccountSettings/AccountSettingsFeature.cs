using InterlinedList.Api.Clients;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace InterlinedList.Presentation.AccountSettings;

public static class AccountSettingsFeature
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<SettingsClient>();
        services.AddSingleton<PrivacyClient>();
        services.AddSingleton<IntegrationsClient>();
        services.AddSingleton<DeveloperClient>();

        // Platform pieces; the WinUI app replaces these (SettingsAppServices.Register).
        services.TryAddSingleton<IAppPreferences, InMemoryAppPreferences>();
        services.TryAddSingleton<IAppMaintenance, HeadlessAppMaintenance>();

        services.AddSingleton<NotificationMatrixStore>();
        services.AddSingleton<LocalToastPolicy>();

        // Sections are singletons: pending account links, shown-once secrets and debounced saves
        // must survive leaving and re-opening the Settings page.
        services.AddSingleton<ProfileSectionViewModel>();
        services.AddSingleton<AccountSectionViewModel>();
        services.AddSingleton<SubscriptionSectionViewModel>();
        services.AddSingleton<PreferencesSectionViewModel>();
        services.AddSingleton<NotificationsSectionViewModel>();
        services.AddSingleton<PrivacySectionViewModel>();
        services.AddSingleton<IntegrationsSectionViewModel>();
        services.AddSingleton<DeveloperSectionViewModel>();
        services.AddSingleton<DataSectionViewModel>();
        services.AddSingleton<AppSectionViewModel>();
        services.AddSingleton<SettingsViewModel>();
    }
}
