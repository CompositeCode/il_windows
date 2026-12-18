using InterlinedList.FakeServer.Endpoints.AccountSettings;
using Microsoft.AspNetCore.Builder;

namespace InterlinedList.FakeServer.Endpoints;

/// <summary>
/// Fake Settings endpoints (spec §10): account (email, password, avatar/header, sessions,
/// two-factor, subscription, deletion, devices), privacy (blocks, mutes, muted words, follow
/// requests), notification preferences, developer (tokens, webhooks, usage) and integrations.
/// <c>/v1/me</c>, settings, profile, handle, step-up, media and jobs live in <see cref="CoreEndpoints"/>.
/// State is in <see cref="SettingsStore"/> (<c>State.Store&lt;SettingsStore&gt;()</c>).
/// </summary>
public static class SettingsEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        AccountEndpoints.Map(app, host);
        PrivacyEndpoints.Map(app, host);
        NotificationPreferenceEndpoints.Map(app, host);
        DeveloperEndpoints.Map(app, host);
        IntegrationEndpoints.Map(app, host);
    }
}
