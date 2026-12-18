using InterlinedList.Core.Links;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.Presentation.Social;

/// <summary>
/// Starts the Social area with the app: creates the <see cref="NotificationCenter"/> (so toasts and
/// badges work before the inbox is opened) and registers the share-link and invite link handlers.
/// </summary>
internal sealed class SocialStartup(IServiceProvider services, LinkNavigator links) : IAppStartup
{
    private bool _started;

    public void Start()
    {
        if (_started) return;
        _started = true;
        services.GetRequiredService<NotificationCenter>();
        services.GetRequiredService<NotificationsViewModel>();
        links.Register(async route =>
        {
            switch (route)
            {
                case AppRoute.ShareLink s:
                    await services.GetRequiredService<SharedLinkViewModel>().OpenLinkAsync(s.Token);
                    return true;
                case AppRoute.Invite i:
                    await services.GetRequiredService<SharedLinkViewModel>().OpenInviteAsync(i.Token);
                    return true;
                default:
                    return false;
            }
        });
    }
}
