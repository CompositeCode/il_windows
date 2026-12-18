using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.Presentation;

/// <summary>Each feature registers its API clients and view models in its own file.</summary>
internal static class Features
{
    public static void Register(IServiceCollection services)
    {
        Messages.MessagesFeature.Register(services);
        Documents.DocumentsFeature.Register(services);
        Lists.ListsFeature.Register(services);
        AccountSettings.AccountSettingsFeature.Register(services);
        Social.SocialFeature.Register(services);
    }
}
