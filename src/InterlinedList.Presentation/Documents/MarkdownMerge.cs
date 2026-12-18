namespace InterlinedList.Presentation.Documents;

public enum DiffKind { Same, Added, Removed }

/// <summary>One line of a diff between two Markdown texts.</summary>
public sealed record DiffLine(DiffKind Kind, string Text)
{
    public string Prefix => Kind switch { DiffKind.Added => "+ ", DiffKind.Removed => "− ", _ => "  " };
}

/// <summary>
/// Line diffs (the Versions pane's diff toggle) and a three-way merge for Markdown mode: when
/// someone else changed the document since it was loaded, non-overlapping edits are combined
/// and overlapping ones are reported as a conflict (spec §7.3: "reload and merge").
/// </summary>
public static class MarkdownMerge
{
    /// <summary>Above this many line pairs the middle of a diff is shown as removed + added.</summary>
    private const long MaxCells = 16_000_000;

    public static IReadOnlyList<DiffLine> Diff(string before, string after)
    {
        var all = Lines(before);
        var bAll = Lines(after);
        // Common prefix and suffix first: most edits are local.
        var prefix = 0;
        while (prefix < all.Length && prefix < bAll.Length && all[prefix] == bAll[prefix]) prefix++;
        var suffix = 0;
        while (suffix < all.Length - prefix && suffix < bAll.Length - prefix &&
               all[all.Length - 1 - suffix] == bAll[bAll.Length - 1 - suffix]) suffix++;

        var result = new List<DiffLine>();
        result.AddRange(all[..prefix].Select(l => new DiffLine(DiffKind.Same, l)));
        var a = all[prefix..(all.Length - suffix)];
        var b = bAll[prefix..(bAll.Length - suffix)];
        if ((long)a.Length * b.Length > MaxCells)
        {
            result.AddRange(a.Select(l => new DiffLine(DiffKind.Removed, l)));
            result.AddRange(b.Select(l => new DiffLine(DiffKind.Added, l)));
        }
        else
        {
            var lcs = LcsTable(a, b);
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (a[i] == b[j]) { result.Add(new DiffLine(DiffKind.Same, a[i])); i++; j++; }
                else if (lcs[i + 1, j] >= lcs[i, j + 1]) result.Add(new DiffLine(DiffKind.Removed, a[i++]));
                else result.Add(new DiffLine(DiffKind.Added, b[j++]));
            }
            while (i < a.Length) result.Add(new DiffLine(DiffKind.Removed, a[i++]));
            while (j < b.Length) result.Add(new DiffLine(DiffKind.Added, b[j++]));
        }
        result.AddRange(all[(all.Length - suffix)..].Select(l => new DiffLine(DiffKind.Same, l)));
        return result;
    }

    /// <summary>
    /// Merges <paramref name="mine"/> and <paramref name="theirs"/>, both edited from
    /// <paramref name="baseText"/>. Returns null when the same lines changed differently.
    /// </summary>
    public static string? Merge(string baseText, string mine, string theirs)
    {
        if (mine == theirs) return mine;
        if (mine == baseText) return theirs;
        if (theirs == baseText) return mine;

        var o = Lines(baseText);
        var a = Lines(mine);
        var b = Lines(theirs);
        if ((long)o.Length * Math.Max(a.Length, b.Length) > MaxCells) return null; // too big to merge here
        var ma = Matches(o, a);
        var mb = Matches(o, b);

        var output = new List<string>();
        int io = 0, ia = 0, ib = 0;
        while (true)
        {
            // Find the next base line that both sides kept unchanged, in order.
            var next = -1;
            for (var k = io; k < o.Length; k++)
            {
                if (ma[k] >= ia && mb[k] >= ib) { next = k; break; }
            }
            var endO = next < 0 ? o.Length : next;
            var endA = next < 0 ? a.Length : ma[next];
            var endB = next < 0 ? b.Length : mb[next];

            var baseChunk = o[io..endO];
            var chunkA = a[ia..endA];
            var chunkB = b[ib..endB];
            var aChanged = !chunkA.SequenceEqual(baseChunk);
            var bChanged = !chunkB.SequenceEqual(baseChunk);
            if (aChanged && bChanged && !chunkA.SequenceEqual(chunkB)) return null;
            output.AddRange(aChanged ? chunkA : chunkB);

            if (next < 0) break;
            output.Add(o[next]);
            io = next + 1;
            ia = endA + 1;
            ib = endB + 1;
        }
        return string.Join("\n", output);
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

    /// <summary>For each base line, the index of the matching line in <paramref name="other"/> (or -1).</summary>
    private static int[] Matches(string[] baseLines, string[] other)
    {
        var lcs = LcsTable(baseLines, other);
        var map = Enumerable.Repeat(-1, baseLines.Length).ToArray();
        int i = 0, j = 0;
        while (i < baseLines.Length && j < other.Length)
        {
            if (baseLines[i] == other[j]) { map[i] = j; i++; j++; }
            else if (lcs[i + 1, j] >= lcs[i, j + 1]) i++;
            else j++;
        }
        return map;
    }

    private static int[,] LcsTable(string[] a, string[] b)
    {
        var t = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        for (var j = b.Length - 1; j >= 0; j--)
            t[i, j] = a[i] == b[j] ? t[i + 1, j + 1] + 1 : Math.Max(t[i + 1, j], t[i, j + 1]);
        return t;
    }
}
