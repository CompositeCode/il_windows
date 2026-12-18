using System.Net;

namespace InterlinedList.Core.Links;

/// <summary>Builds the website's "Copy embed code" snippet for a public message (Links and embeds guide).</summary>
public static class EmbedSnippet
{
    public static string Build(string messageId, Uri messageUrl, string content, string displayName, string handle, DateTimeOffset publishedAt)
    {
        var text = content.Length > 280 ? content[..(char.IsHighSurrogate(content[279]) ? 279 : 280)] : content;
        var url = WebUtility.HtmlEncode(messageUrl.ToString());
        return
            $"<blockquote class=\"interlinedlist-embed\" data-id=\"{WebUtility.HtmlEncode(messageId)}\" cite=\"{url}\">\n" +
            $"  <p>{WebUtility.HtmlEncode(text)}</p>\n" +
            $"  &mdash; {WebUtility.HtmlEncode(displayName)} (@{WebUtility.HtmlEncode(handle)}) <a href=\"{url}\">{publishedAt.UtcDateTime.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}</a>\n" +
            "</blockquote>\n" +
            "<script async src=\"https://interlinedlist.com/embed/widgets.js\" charset=\"utf-8\"></script>";
    }
}
