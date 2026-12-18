using InterlinedList.Api.Clients;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.Presentation.Messages;

public static class MessagesFeature
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<MessagesClient>();
        services.AddSingleton<TimelineClient>();
        services.AddSingleton<DraftsClient>();
        services.AddSingleton<TagsClient>();

        services.AddSingleton<MessageServices>();
        // Home is one instance so its "N new messages" badge keeps counting on other pages.
        services.AddSingleton<TimelineViewModel>();
        services.AddTransient<ComposerViewModel>();
        services.AddTransient<ThreadViewModel>();
        services.AddTransient<DraftsViewModel>();
        services.AddTransient<ScheduledViewModel>();
        services.AddTransient<BookmarksViewModel>();
        services.AddTransient<TagViewModel>();
        services.AddTransient<CrossPostFailuresViewModel>();
    }
}
