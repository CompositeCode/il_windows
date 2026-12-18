using System.Text;

namespace InterlinedList.Core.Lists;

/// <summary>
/// Parses clipboard text from spreadsheets (tab-separated) and CSV files: quoted cells may hold
/// tabs, commas, newlines and doubled quotes; \r\n, \n and \r end rows; a final empty line is dropped.
/// </summary>
public static class DelimitedText
{
    public static List<List<string>> ParseTsv(string text) => Parse(text, '\t');

    public static List<List<string>> ParseCsv(string text) => Parse(text, Detect(text));

    /// <summary>Guesses the delimiter of a CSV/TSV file from its first line.</summary>
    public static char Detect(string text)
    {
        var firstLine = text.Split('\n', 2)[0];
        var tabs = firstLine.Count(c => c == '\t');
        var commas = firstLine.Count(c => c == ',');
        var semis = firstLine.Count(c => c == ';');
        if (tabs >= commas && tabs >= semis && tabs > 0) return '\t';
        return semis > commas ? ';' : ',';
    }

    public static List<List<string>> Parse(string text, char delimiter)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text)) return rows;
        if (text[0] == '﻿') text = text[1..];

        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        var cellStarted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else inQuotes = false;
                }
                else cell.Append(c);
                continue;
            }

            if (c == '"' && !cellStarted && cell.Length == 0)
            {
                inQuotes = true;
                cellStarted = true;
            }
            else if (c == delimiter)
            {
                row.Add(cell.ToString());
                cell.Clear();
                cellStarted = false;
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                rows.Add(row);
                row = new List<string>();
                cell.Clear();
                cellStarted = false;
            }
            else
            {
                cell.Append(c);
                cellStarted = true;
            }
        }
        if (cell.Length > 0 || row.Count > 0 || cellStarted)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }
        // A trailing newline leaves an empty last row; spreadsheets always add one.
        while (rows.Count > 0 && rows[^1].All(string.IsNullOrEmpty) && rows[^1].Count <= 1) rows.RemoveAt(rows.Count - 1);
        return rows;
    }

    /// <summary>Writes rows as tab-separated text (quoting cells that need it), for copying.</summary>
    public static string ToTsv(IEnumerable<IEnumerable<string>> rows)
    {
        var sb = new StringBuilder();
        foreach (var r in rows)
        {
            sb.AppendJoin('\t', r.Select(Quote));
            sb.Append("\r\n");
        }
        return sb.ToString();

        static string Quote(string s) =>
            s.IndexOfAny(['\t', '\n', '\r', '"']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}

/// <summary>
/// Fractional indexes (row <c>position</c>): strings that sort in byte order, with a key
/// between any two. Digits are 0-9A-Za-z (ASCII order).
/// </summary>
public static class FractionalIndex
{
    private const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>A key strictly between <paramref name="before"/> and <paramref name="after"/> (null = open end).</summary>
    public static string Between(string? before, string? after)
    {
        var a = before ?? "";
        if (after is not null && string.CompareOrdinal(a, after) >= 0)
            throw new ArgumentException($"“{before}” must sort before “{after}”.");
        return Midpoint(a, after);
    }

    public static string After(string? last) => Between(last, null);

    public static string Before(string? first) => Between(null, first);

    private static string Midpoint(string a, string? b)
    {
        if (b is not null)
        {
            var n = 0;
            while (n < b.Length && (n < a.Length ? a[n] : '0') == b[n]) n++;
            if (n > 0) return b[..n] + Midpoint(n < a.Length ? a[n..] : "", b[n..]);
        }
        var da = a.Length > 0 ? Digits.IndexOf(a[0]) : 0;
        var db = b is not null ? Digits.IndexOf(b[0]) : Digits.Length;
        if (db - da > 1) return Digits[(da + db) / 2].ToString();
        if (b is not null && b.Length > 1) return b[..1];
        return Digits[da] + Midpoint(a.Length > 0 ? a[1..] : "", null);
    }
}
