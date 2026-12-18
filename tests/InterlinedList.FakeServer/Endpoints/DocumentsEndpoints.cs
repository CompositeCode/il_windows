using InterlinedList.FakeServer.Endpoints.Documents;
using Microsoft.AspNetCore.Builder;

namespace InterlinedList.FakeServer.Endpoints;

/// <summary>
/// Fake Documents endpoints: documents, folders, templates, versions, comments, export, blog
/// publishing, sync and live collaboration. Yjs updates are merged with YDotNet (y-crdt) so
/// <c>GET /state</c> returns one real v1 update; Markdown is derived from (and written into) the
/// <c>default</c> XmlFragment as paragraphs and headings only.
/// </summary>
public static class DocumentsEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Store<DocStore>();

        state.DocumentCount = u => store.OwnedCount(u.Id);
        var otherChannels = state.CanSeeChannel;
        state.CanSeeChannel = (u, channel) =>
        {
            if (!channel.StartsWith("doc/", StringComparison.Ordinal)) return otherChannels(u, channel);
            var doc = store.Find(channel.Split('/')[1]);
            return doc is { DeletedAt: null } && DocStore.RoleOf(doc, u.Id) is not null;
        };

        DocumentRoutes.Map(app, host);
        CollabRoutes.Map(app, host);
        DocumentExtrasRoutes.Map(app, host);
        FolderRoutes.Map(app, host);
    }
}
