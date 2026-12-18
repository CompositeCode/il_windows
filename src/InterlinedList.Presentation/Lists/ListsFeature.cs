using InterlinedList.Api.Clients;
using InterlinedList.Presentation.CreateFrom;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.Presentation.Lists;

/// <summary>Lists (spec §8), Create from… (§9) and AI list generation.</summary>
public static class ListsFeature
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<ListsClient>();
        services.AddSingleton<MaterializeClient>();
        services.AddSingleton<AiClient>();
        services.AddSingleton<GitHubClient>();

        services.AddTransient<ListsWorkspaceViewModel>();
        services.AddTransient<ListDetailViewModel>();
        services.AddTransient<NewListWizardViewModel>();
        services.AddTransient<FieldsEditorViewModel>();
        services.AddTransient<CreateFromViewModel>();
    }
}
