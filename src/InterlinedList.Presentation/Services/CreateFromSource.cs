namespace InterlinedList.Presentation.Services;

/// <summary>
/// What "Create from…" starts from (spec §9). Navigate to <see cref="Pages.CreateFrom"/> with one
/// of these as the parameter. Maps to <c>source</c> in <c>POST /v1/materialize/preview</c>.
/// </summary>
public sealed record CreateFromSource(
    string Type,                      // messages | list | rows | document | selection
    IReadOnlyList<string> Ids,        // message ids, row ids, or a document id
    string? ListId = null,
    string? SelectionText = null,
    string? Title = null)
{
    public static CreateFromSource Messages(params string[] ids) => new("messages", ids);
    public static CreateFromSource List(string listId, string? title = null) => new("list", [listId], listId, null, title);
    public static CreateFromSource Rows(string listId, IReadOnlyList<string> rowIds) => new("rows", rowIds, listId);
    public static CreateFromSource Document(string documentId, string? title = null) => new("document", [documentId], null, null, title);
    public static CreateFromSource Selection(string text, string? documentId = null) =>
        new("selection", documentId is null ? [] : [documentId], null, text);
}
