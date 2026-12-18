using System.Text.Json;
using System.Text.Json.Serialization;

namespace InterlinedList.Presentation.Documents;

/// <summary>
/// The app side of the editor bridge (spec §5.7). The WinUI page implements it over WebView2
/// (<c>PostWebMessageAsJson</c> / <c>WebMessageReceived</c>); tests use a fake. Messages from
/// the editor arrive through <see cref="MessageReceived"/> on the UI thread.
/// </summary>
public interface IEditorBridge
{
    /// <summary>True once the editor has said <c>ready</c>.</summary>
    bool IsReady { get; }

    event EventHandler<EditorMessage>? MessageReceived;

    Task SendAsync(EditorHostMessage message);
}

/// <summary>JSON for bridge messages: camelCase, as the TypeScript side expects.</summary>
public static class EditorBridgeJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(EditorHostMessage message) => JsonSerializer.Serialize(message, message.GetType(), Options);

    public static EditorMessage? Parse(string json)
    {
        try
        {
            var message = JsonSerializer.Deserialize<EditorMessage>(json, Options);
            return message is { Type.Length: > 0 } ? message : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

// ── C# → JS ──

/// <summary>A message to the editor.</summary>
public abstract record EditorHostMessage
{
    [JsonPropertyOrder(-1)]
    public abstract string Type { get; }
}

/// <summary>Opens a document: the <c>/state</c> update (base64), watermark and how to show it.</summary>
public sealed record EditorLoad(
    string DocId,
    string State,
    string Watermark,
    string Role,
    string Theme,
    string Locale,
    string SchemaVersion,
    EditorUser User,
    bool ShowToolbar = false) : EditorHostMessage
{
    public override string Type => "load";
}

public sealed record EditorUser(string Name, string Color);

public sealed record EditorApplyRemoteUpdate(string Update) : EditorHostMessage
{
    public override string Type => "applyRemoteUpdate";
}

public sealed record EditorApplyAwareness(string Update) : EditorHostMessage
{
    public override string Type => "applyAwareness";
}

public sealed record EditorSetTheme(string Theme) : EditorHostMessage
{
    public override string Type => "setTheme";
}

public sealed record EditorInsertImage(string Src, string? Alt, string? Title = null) : EditorHostMessage
{
    public override string Type => "insertImage";
}

/// <summary>Runs a toolbar command (<c>bold</c>, <c>heading2</c>, <c>insertTable</c>, <c>undo</c>, <c>comment</c>, …).</summary>
public sealed record EditorExec(string Command, IReadOnlyDictionary<string, object?>? Args = null) : EditorHostMessage
{
    public override string Type => "exec";
}

/// <summary>Asks for the selection; the editor answers with <c>commentQuote</c>.</summary>
public sealed record EditorGetSelection : EditorHostMessage
{
    public override string Type => "getSelection";
}

/// <summary>Asks for the document as Markdown; the editor answers with <c>markdown</c>.</summary>
public sealed record EditorGetMarkdown : EditorHostMessage
{
    public override string Type => "getMarkdown";
}

/// <summary>The document is closing: the editor sends what it holds and removes its caret.</summary>
public sealed record EditorClose : EditorHostMessage
{
    public override string Type => "close";
}

// ── JS → C# ──

/// <summary>
/// A message from the editor. One flat shape covers every type: <c>ready {schemaVersion}</c>,
/// <c>loaded {docId, client}</c>, <c>localUpdate {update}</c>, <c>status {state, bytes}</c>,
/// <c>selectionChanged {text, hasSelection}</c>, <c>requestImageUpload {name?, contentType?, data?}</c>,
/// <c>awareness {update, client}</c>, <c>commentQuote {quote}</c>, <c>markdown {text}</c>,
/// <c>shortcut {action}</c>, <c>openLink {href}</c>, <c>error {message}</c>.
/// </summary>
public sealed record EditorMessage
{
    public string Type { get; init; } = "";
    public string? SchemaVersion { get; init; }
    public string? DocId { get; init; }
    public long? Client { get; init; }
    public string? Update { get; init; }
    public string? State { get; init; }
    public long? Bytes { get; init; }
    public string? Text { get; init; }
    public bool? HasSelection { get; init; }
    public string? Quote { get; init; }
    public string? Name { get; init; }
    public string? ContentType { get; init; }
    public string? Data { get; init; }
    public string? Action { get; init; }
    public string? Href { get; init; }
    public string? Message { get; init; }

    public static EditorMessage Ready(string schemaVersion) => new() { Type = "ready", SchemaVersion = schemaVersion };
    public static EditorMessage Loaded(string docId, long client) => new() { Type = "loaded", DocId = docId, Client = client };
    public static EditorMessage LocalUpdate(byte[] update) => new() { Type = "localUpdate", Update = Convert.ToBase64String(update) };
    public static EditorMessage Awareness(byte[] update, long client) => new() { Type = "awareness", Update = Convert.ToBase64String(update), Client = client };
    public static EditorMessage Selection(string text) => new() { Type = "selectionChanged", Text = text, HasSelection = text.Length > 0 };
    public static EditorMessage CommentQuote(string quote) => new() { Type = "commentQuote", Quote = quote };
    public static EditorMessage Markdown(string text) => new() { Type = "markdown", Text = text };
    public static EditorMessage Status(string state, long? bytes = null) => new() { Type = "status", State = state, Bytes = bytes };
    public static EditorMessage ImageRequest(string? name = null, string? contentType = null, byte[]? data = null) =>
        new() { Type = "requestImageUpload", Name = name, ContentType = contentType, Data = data is null ? null : Convert.ToBase64String(data) };
}

/// <summary>
/// The document schema version the bundled editor was built for. The app reads
/// <c>Editor/schema-version.txt</c> at start-up; the editor also reports it in <c>ready</c>.
/// </summary>
public sealed class EditorBundleInfo
{
    public string? SchemaVersion { get; set; }
}
