using InterlinedList.App.Views.Documents;
using InterlinedList.Presentation.Services;

namespace InterlinedList.App.Views;

public static partial class PageRegistry
{
    static partial void RegisterDocuments(Dictionary<string, Type> map)
    {
        map[Pages.Documents] = typeof(DocumentsWorkspacePage);
        map[Pages.DocumentEditor] = typeof(DocumentEditorPage);
    }
}
