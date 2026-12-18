namespace InterlinedList.Data;

/// <summary>What a cache entry holds (spec §5.6). Keys are chosen by the feature that writes them.</summary>
public static class CacheKinds
{
    public const string Profile = "profile";
    public const string Settings = "settings";
    /// <summary>A timeline page, keyed by tab and cursor (for example <c>home:first</c>).</summary>
    public const string TimelinePage = "timeline_page";
    public const string Draft = "draft";
    public const string Scheduled = "scheduled";
    public const string Bookmarks = "bookmarks";
    /// <summary>List metadata (schema, views), keyed by list id.</summary>
    public const string List = "list";
    /// <summary>A page of rows of a recently opened list, keyed by list id and cursor.</summary>
    public const string ListRows = "list_rows";
    public const string Row = "row";
    /// <summary>The documents tree (folders and documents), usually one entry keyed <c>tree</c>.</summary>
    public const string DocumentTree = "document_tree";
    /// <summary>A recently opened document's Markdown, keyed by document id.</summary>
    public const string DocumentMarkdown = "document_markdown";
    public const string Notifications = "notifications";
}
