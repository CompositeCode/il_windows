using InterlinedList.Api.Clients;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.Presentation.Documents;

public static class DocumentsFeature
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<DocumentsClient>();
        services.AddSingleton<DocumentActions>();
        services.AddSingleton<DocumentSchemaCache>();
        services.AddSingleton<EditorBundleInfo>();
        services.AddSingleton<PendingDocumentUpdates>();

        services.AddTransient<DocumentsWorkspaceViewModel>();
        services.AddTransient<DocumentEditorViewModel>();
        services.AddTransient<NewDocumentViewModel>();
        services.AddTransient<DocumentCommentsViewModel>();
        services.AddTransient<DocumentVersionsViewModel>();
        services.AddTransient<PublishDialogViewModel>();
        services.AddSingleton<Func<NewDocumentViewModel>>(sp => () => sp.GetRequiredService<NewDocumentViewModel>());
        services.AddSingleton<Func<PublishDialogViewModel>>(sp => () => sp.GetRequiredService<PublishDialogViewModel>());
    }
}
