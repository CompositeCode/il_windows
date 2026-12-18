using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace InterlinedList.Presentation.Messages;

public enum MdBlockKind { Paragraph, Heading, Quote, Code, ListItem, Rule }

public enum MdLinkKind { None, Url, Hashtag, Mention }

/// <summary>A run of text with its formatting; links carry what they open.</summary>
public sealed record MdRun(string Text, bool Bold = false, bool Italic = false, bool Strike = false, bool Code = false,
    MdLinkKind Link = MdLinkKind.None, string? Target = null);

/// <summary>A block of a message: a paragraph, list item (with its marker), quote, heading or code block.</summary>
public sealed record MdBlock(MdBlockKind Kind, IReadOnlyList<MdRun> Runs, int Level = 0, string? Marker = null);

/// <summary>
/// Message Markdown (spec §6.1: emphasis, inline code, links, lists, code blocks; auto-linked URLs,
/// <c>@mentions</c> and <c>#hashtags</c>) as a small platform-neutral model the views render natively.
/// </summary>
public static partial class MessageMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAutoLinks().UseEmphasisExtras().Build();

    public static IReadOnlyList<MdBlock> Parse(string? markdown)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrWhiteSpace(markdown)) return blocks;
        var doc = Markdown.Parse(markdown, Pipeline);
        foreach (var block in doc) AddBlock(block, blocks, 0, null);
        return blocks;
    }

    /// <summary>The visible text without formatting (for accessibility names and previews).</summary>
    public static string PlainText(IReadOnlyList<MdBlock> blocks) =>
        string.Join("\n", blocks.Select(b => (b.Marker is null ? "" : b.Marker + " ") + string.Concat(b.Runs.Select(r => r.Text))));

    private static void AddBlock(Block block, List<MdBlock> output, int level, string? marker)
    {
        switch (block)
        {
            case HeadingBlock h:
                output.Add(new MdBlock(MdBlockKind.Heading, Inlines(h.Inline), h.Level));
                break;
            case ParagraphBlock p:
                output.Add(new MdBlock(marker is null ? MdBlockKind.Paragraph : MdBlockKind.ListItem, Inlines(p.Inline), level, marker));
                break;
            case CodeBlock code:
                output.Add(new MdBlock(MdBlockKind.Code, [new MdRun(code.Lines.ToString().TrimEnd('\n', '\r'), Code: true)], level));
                break;
            case QuoteBlock quote:
                foreach (var child in quote)
                {
                    var before = output.Count;
                    AddBlock(child, output, level, null);
                    for (var i = before; i < output.Count; i++) output[i] = output[i] with { Kind = MdBlockKind.Quote };
                }
                break;
            case ListBlock list:
            {
                var n = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var itemMarker = list.IsOrdered ? $"{n++}." : "•";
                    var first = true;
                    foreach (var child in item)
                    {
                        AddBlock(child, output, level + 1, first ? itemMarker : "");
                        first = false;
                    }
                }
                break;
            }
            case ThematicBreakBlock:
                output.Add(new MdBlock(MdBlockKind.Rule, []));
                break;
            case ContainerBlock container:
                foreach (var child in container) AddBlock(child, output, level, marker);
                break;
            case LeafBlock leaf when leaf.Inline is not null:
                output.Add(new MdBlock(MdBlockKind.Paragraph, Inlines(leaf.Inline), level));
                break;
        }
    }

    private static List<MdRun> Inlines(ContainerInline? container)
    {
        var runs = new List<MdRun>();
        if (container is null) return runs;
        foreach (var inline in container) AddInline(inline, runs, new MdRun(""));
        return Merge(runs);
    }

    private static void AddInline(Inline inline, List<MdRun> runs, MdRun style)
    {
        switch (inline)
        {
            case LiteralInline literal:
                AddText(literal.Content.ToString(), runs, style);
                break;
            case CodeInline code:
                runs.Add(style with { Text = code.Content, Code = true });
                break;
            case LineBreakInline:
                runs.Add(style with { Text = "\n" });
                break;
            case AutolinkInline auto:
                runs.Add(style with { Text = auto.Url, Link = MdLinkKind.Url, Target = auto.IsEmail ? "mailto:" + auto.Url : auto.Url });
                break;
            case LinkInline link when !link.IsImage:
            {
                var text = new List<MdRun>();
                foreach (var child in link) AddInline(child, text, style);
                var label = string.Concat(text.Select(t => t.Text));
                runs.Add(style with { Text = label.Length > 0 ? label : link.Url ?? "", Link = MdLinkKind.Url, Target = link.Url });
                break;
            }
            case LinkInline image:
                runs.Add(style with { Text = image.Title ?? "[image]" });
                break;
            case EmphasisInline emphasis:
            {
                var inner = emphasis.DelimiterChar == '~'
                    ? style with { Strike = true }
                    : emphasis.DelimiterCount >= 2 ? style with { Bold = true } : style with { Italic = true };
                foreach (var child in emphasis) AddInline(child, runs, inner);
                break;
            }
            case HtmlInline html:
                runs.Add(style with { Text = html.Tag });
                break;
            case HtmlEntityInline entity:
                runs.Add(style with { Text = entity.Transcoded.ToString() });
                break;
            case ContainerInline container:
                foreach (var child in container) AddInline(child, runs, style);
                break;
        }
    }

    /// <summary>Splits literal text into plain runs and #hashtag / @mention links.</summary>
    private static void AddText(string text, List<MdRun> runs, MdRun style)
    {
        var last = 0;
        foreach (Match m in TokenRegex().Matches(text))
        {
            if (m.Index > last) runs.Add(style with { Text = text[last..m.Index] });
            var isTag = m.Value[0] == '#';
            runs.Add(style with
            {
                Text = m.Value,
                Link = isTag ? MdLinkKind.Hashtag : MdLinkKind.Mention,
                Target = m.Value[1..],
            });
            last = m.Index + m.Length;
        }
        if (last < text.Length) runs.Add(style with { Text = text[last..] });
    }

    /// <summary>Joins neighbouring runs with the same style (Markdig splits literals).</summary>
    private static List<MdRun> Merge(List<MdRun> runs)
    {
        var merged = new List<MdRun>();
        var sb = new StringBuilder();
        MdRun? current = null;
        foreach (var r in runs.Where(r => r.Text.Length > 0))
        {
            if (current is not null && r.Link == MdLinkKind.None && current.Link == MdLinkKind.None && r with { Text = "" } == current with { Text = "" })
            {
                sb.Append(r.Text);
                continue;
            }
            if (current is not null) merged.Add(current with { Text = sb.ToString() });
            current = r;
            sb.Clear().Append(r.Text);
        }
        if (current is not null) merged.Add(current with { Text = sb.ToString() });
        return merged;
    }

    [GeneratedRegex(@"(?<![\w#@])(#[\p{L}\p{N}_]{1,64}|@[A-Za-z0-9_]{3,30})")]
    private static partial Regex TokenRegex();
}
