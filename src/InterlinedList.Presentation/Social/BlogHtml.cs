using System.Net;
using InterlinedList.Core.Links;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace InterlinedList.Presentation.Social;

/// <summary>
/// Turns a blog post's Markdown into a self-contained, sanitised HTML page for WebView2 (spec §12):
/// raw HTML disabled, only http(s)/mailto links and http(s)/data images, relative links made
/// absolute, a CSP that blocks scripts, reading-width typography and light/dark themes.
/// </summary>
public static class BlogHtml
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    /// <summary>The Markdown body as sanitised HTML (no surrounding page).</summary>
    public static string RenderBody(string markdown)
    {
        var doc = Markdown.Parse(markdown ?? "", Pipeline);
        foreach (var link in doc.Descendants<LinkInline>())
            link.Url = SafeUrl(link.Url, link.IsImage);
        foreach (var auto in doc.Descendants<AutolinkInline>())
            auto.Url = auto.IsEmail ? auto.Url : SafeUrl(auto.Url, false);
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.Render(doc);
        writer.Flush();
        return writer.ToString();
    }

    /// <summary>A complete page: title, byline, hero image with alt text, then the post.</summary>
    public static string RenderPage(string title, string? byline, string? heroUrl, string? heroAlt, string markdown)
    {
        var src = SafeUrl(heroUrl, true);
        var hero = src.StartsWith('#')
            ? ""
            : $"<figure class=\"hero\"><img src=\"{Attr(src)}\" alt=\"{Attr(heroAlt ?? "")}\"></figure>";
        var by = string.IsNullOrWhiteSpace(byline) ? "" : $"<p class=\"byline\">{Text(byline)}</p>";
        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src https: http: data:; media-src https:; style-src 'unsafe-inline'">
            <meta name="color-scheme" content="light dark">
            <title>{{Text(title)}}</title>
            <style>
            :root { color-scheme: light dark; --fg: #1b1b1b; --muted: #5f5f5f; --bg: #ffffff; --link: #005fb8; --code-bg: #f3f3f3; --rule: #e5e5e5; }
            @media (prefers-color-scheme: dark) {
              :root { --fg: #f3f3f3; --muted: #b5b5b5; --bg: #202020; --link: #60cdff; --code-bg: #2b2b2b; --rule: #3a3a3a; }
            }
            html, body { margin: 0; background: var(--bg); color: var(--fg); }
            body { font: 16px/1.65 "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif; }
            main { max-width: 720px; margin: 0 auto; padding: 24px 24px 64px; }
            h1 { font: 600 32px/1.25 "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif; margin: 0 0 8px; }
            h2, h3, h4 { line-height: 1.3; margin: 1.6em 0 0.5em; }
            .byline { color: var(--muted); margin: 0 0 24px; }
            .hero { margin: 0 0 24px; }
            img, video { max-width: 100%; height: auto; border-radius: 8px; }
            a { color: var(--link); }
            pre, code { font-family: "Cascadia Code", Consolas, monospace; font-size: 14px; background: var(--code-bg); border-radius: 4px; }
            code { padding: 1px 4px; }
            pre { padding: 12px 16px; overflow-x: auto; }
            pre code { padding: 0; background: none; }
            blockquote { margin: 1em 0; padding: 0 16px; border-left: 4px solid var(--rule); color: var(--muted); }
            table { border-collapse: collapse; }
            th, td { border: 1px solid var(--rule); padding: 6px 10px; }
            hr { border: 0; border-top: 1px solid var(--rule); }
            </style>
            </head>
            <body>
            <main>
            <h1>{{Text(title)}}</h1>
            {{by}}
            {{hero}}
            <article>
            {{RenderBody(markdown)}}
            </article>
            </main>
            </body>
            </html>
            """;
    }

    /// <summary>Allows http(s), mailto (links only) and data: images; makes site-relative links absolute.</summary>
    public static string SafeUrl(string? url, bool isImage)
    {
        if (string.IsNullOrWhiteSpace(url)) return "#";
        url = url.Trim();
        if (url.StartsWith('#')) return url;
        if (url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal))
            return new Uri(LinkRouter.WebBase, url).ToString();
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "https" or "http") return uri.ToString();
            if (!isImage && uri.Scheme == "mailto") return uri.ToString();
            if (isImage && uri.Scheme == "data" && url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return url;
        }
        return "#";
    }

    private static string Text(string s) => WebUtility.HtmlEncode(s);
    private static string Attr(string s) => WebUtility.HtmlEncode(s);
}
