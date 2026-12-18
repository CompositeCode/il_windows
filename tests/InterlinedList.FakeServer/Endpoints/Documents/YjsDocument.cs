using System.Text;
using System.Text.RegularExpressions;
using YDotNet.Document;
using YDotNet.Document.Cells;
using YDotNet.Document.Types.XmlElements;
using YDotNet.Document.Types.XmlFragments;

namespace InterlinedList.FakeServer.Endpoints.Documents;

/// <summary>
/// A document's Yjs state on the fake server (YDotNet / y-crdt): merges v1 updates for
/// <c>GET /state</c>, rejects bytes that aren't an update, and maps the <c>default</c>
/// XmlFragment to and from simple Markdown (paragraphs and headings) the way the real API diffs
/// Markdown writes into the Yjs document. Not thread-safe: callers lock.
/// </summary>
public sealed class YjsDocument : IDisposable
{
    private readonly Doc _doc = new();
    private readonly XmlFragment _fragment;

    public YjsDocument()
    {
        _fragment = _doc.XmlFragment("default");
    }

    /// <summary>The whole document as one v1 update.</summary>
    public byte[] EncodeState()
    {
        using var tx = _doc.ReadTransaction();
        return tx.StateDiffV1(null!);
    }

    /// <summary>Applies a v1 update; false when the bytes aren't a valid update.</summary>
    public bool TryApply(byte[] update)
    {
        if (update.Length == 0) return false;
        try
        {
            using var tx = _doc.WriteTransaction();
            return tx.ApplyV1(update) == YDotNet.Document.Transactions.TransactionUpdateResult.Ok;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsEmpty
    {
        get
        {
            using var tx = _doc.ReadTransaction();
            return _fragment.ChildLength(tx) == 0;
        }
    }

    /// <summary>The fragment as Markdown: one block per child, headings keep their level, marks are dropped.</summary>
    public string ToMarkdown()
    {
        using var tx = _doc.ReadTransaction();
        var blocks = new List<string>();
        var count = _fragment.ChildLength(tx);
        for (uint i = 0; i < count; i++)
        {
            var child = _fragment.Get(tx, i);
            if (child?.XmlElement is { } element)
            {
                var tag = element.Tag(tx);
                var text = Regex.Replace(element.String(tx), "<[^>]+>", "");
                text = System.Net.WebUtility.HtmlDecode(text);
                if (tag == "heading")
                {
                    var level = int.TryParse(element.GetAttribute(tx, "level")?.Trim('"'), out var l) ? Math.Clamp(l, 1, 6) : 1;
                    blocks.Add(new string('#', level) + " " + text);
                }
                else if (tag == "horizontalRule") blocks.Add("---");
                else blocks.Add(text);
            }
            else if (child?.XmlText is { } xmlText)
            {
                blocks.Add(xmlText.String(tx));
            }
        }
        var markdown = string.Join("\n\n", blocks);
        return markdown.Length > 0 ? markdown + "\n" : "";
    }

    /// <summary>
    /// Replaces the content with Markdown (paragraphs and headings) in one transaction and
    /// returns the update it produced (what <c>doc.update</c> carries), or null if nothing changed.
    /// </summary>
    public byte[]? ReplaceWithMarkdown(string markdown)
    {
        if (ToMarkdown() == Normalize(markdown)) return null;
        byte[]? produced = null;
        using (_doc.ObserveUpdatesV1(e => produced = e.Update))
        {
            using var tx = _doc.WriteTransaction();
            var length = _fragment.ChildLength(tx);
            if (length > 0) _fragment.RemoveRange(tx, 0, length);
            uint index = 0;
            foreach (var block in Blocks(markdown))
            {
                var heading = Regex.Match(block, "^(#{1,6}) (.*)$", RegexOptions.Singleline);
                XmlElement element;
                string text;
                if (heading.Success)
                {
                    element = _fragment.InsertElement(tx, index++, "heading");
                    element.InsertAttribute(tx, "level", heading.Groups[1].Value.Length.ToString());
                    text = heading.Groups[2].Value;
                }
                else
                {
                    element = _fragment.InsertElement(tx, index++, "paragraph");
                    text = block;
                }
                if (text.Length > 0) element.InsertText(tx, 0).Insert(tx, 0, text, null);
            }
        }
        return produced;
    }

    /// <summary>A brand-new document holding <paramref name="markdown"/>.</summary>
    public static YjsDocument FromMarkdown(string? markdown)
    {
        var doc = new YjsDocument();
        if (!string.IsNullOrEmpty(markdown)) doc.ReplaceWithMarkdown(markdown);
        return doc;
    }

    private static IEnumerable<string> Blocks(string markdown) =>
        markdown.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(b => b.Trim('\n'))
            .Where(b => b.Length > 0);

    private static string Normalize(string markdown)
    {
        var joined = string.Join("\n\n", Blocks(markdown));
        return joined.Length > 0 ? joined + "\n" : "";
    }

    public void Dispose() => _doc.Dispose();
}

/// <summary>Builds small Yjs updates for tests (a stand-in for another person's editor).</summary>
public sealed class YjsPeer : IDisposable
{
    private readonly Doc _doc = new();
    private readonly XmlFragment _fragment;

    public YjsPeer(byte[]? state = null)
    {
        _fragment = _doc.XmlFragment("default");
        if (state is { Length: > 0 }) Apply(state);
    }

    public void Apply(byte[] update)
    {
        using var tx = _doc.WriteTransaction();
        tx.ApplyV1(update);
    }

    /// <summary>Appends a paragraph and returns the update.</summary>
    public byte[] AddParagraph(string text)
    {
        byte[]? produced = null;
        using (_doc.ObserveUpdatesV1(e => produced = e.Update))
        {
            using var tx = _doc.WriteTransaction();
            var element = _fragment.InsertElement(tx, _fragment.ChildLength(tx), "paragraph");
            element.InsertText(tx, 0).Insert(tx, 0, text, null);
        }
        return produced ?? [];
    }

    /// <summary>Appends text to the first paragraph's text and returns the update.</summary>
    public byte[] TypeInFirstParagraph(string text)
    {
        byte[]? produced = null;
        using (_doc.ObserveUpdatesV1(e => produced = e.Update))
        {
            using var tx = _doc.WriteTransaction();
            var first = _fragment.Get(tx, 0)?.XmlElement ?? throw new InvalidOperationException("No first paragraph.");
            var xmlText = first.ChildLength(tx) > 0 ? first.Get(tx, 0)?.XmlText : null;
            xmlText ??= first.InsertText(tx, 0);
            xmlText.Insert(tx, xmlText.Length(tx), text, null);
        }
        return produced ?? [];
    }

    /// <summary>The plain text of every block, joined with newlines.</summary>
    public string Text
    {
        get
        {
            using var tx = _doc.ReadTransaction();
            var sb = new StringBuilder();
            var count = _fragment.ChildLength(tx);
            for (uint i = 0; i < count; i++)
            {
                if (_fragment.Get(tx, i)?.XmlElement is { } e)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(Regex.Replace(e.String(tx), "<[^>]+>", ""));
                }
            }
            return sb.ToString();
        }
    }

    public void Dispose() => _doc.Dispose();
}
