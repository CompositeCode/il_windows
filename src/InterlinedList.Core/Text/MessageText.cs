using System.Globalization;
using System.Text.RegularExpressions;

namespace InterlinedList.Core.Text;

/// <summary>Counting helpers for the composer. The server enforces the real limits.</summary>
public static partial class MessageText
{
    /// <summary>Length as people perceive it: user-visible characters (grapheme clusters).</summary>
    public static int Length(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var e = StringInfo.GetTextElementEnumerator(text);
        var n = 0;
        while (e.MoveNext()) n++;
        return n;
    }

    public static IReadOnlyList<string> Hashtags(string? text) =>
        text is null ? [] : HashtagRegex().Matches(text).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().ToList();

    public static IReadOnlyList<string> Mentions(string? text) =>
        text is null ? [] : MentionRegex().Matches(text).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().ToList();

    /// <summary>Splits "a, b ,c" into trimmed, distinct extra tags.</summary>
    public static List<string> ParseExtraTags(string? input) =>
        (input ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The word being typed at <paramref name="caret"/> if it starts with <paramref name="trigger"/>.</summary>
    public static (int Start, string Query)? TokenAt(string text, int caret, char trigger)
    {
        if (caret < 0 || caret > text.Length) return null;
        var start = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        // A caret right before the trigger isn't inside the token.
        if (start == caret || start >= text.Length || text[start] != trigger) return null;
        return (start, text[(start + 1)..caret]);
    }

    [GeneratedRegex(@"(?<![\w#])#([\p{L}\p{N}_]{1,64})")]
    private static partial Regex HashtagRegex();

    [GeneratedRegex(@"(?<![\w@])@([A-Za-z0-9_]{3,30})")]
    private static partial Regex MentionRegex();
}
