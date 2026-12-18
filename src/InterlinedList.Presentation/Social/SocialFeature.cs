using InterlinedList.Api.Clients;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace InterlinedList.Presentation.Social;

public static class SocialFeature
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<BlogClient>();
        services.AddSingleton<NotificationsClient>();
        services.AddSingleton<SearchClient>();
        services.AddSingleton<UsersClient>();
        services.AddSingleton<SharingClient>();

        // Settings replaces this with its local policy (preferences, quiet hours, pause).
        services.TryAddSingleton<IToastPolicy, AllowAllToastPolicy>();
        services.TryAddSingleton(new BlogOptions());
        services.AddSingleton<ShareTokenStore>();
        services.AddSingleton<NotificationCenter>();
        services.AddSingleton<NotificationsViewModel>();
        services.AddSingleton<IAppStartup, SocialStartup>();

        services.AddTransient<BlogViewModel>();
        services.AddTransient<BlogPostViewModel>();
        services.AddTransient<SearchViewModel>();
        services.AddTransient<ProfileViewModel>();
        services.AddTransient<ShareViewModel>();
        services.AddTransient<SharedLinkViewModel>();
        services.AddTransient<SharedWithMeViewModel>();
    }
}
