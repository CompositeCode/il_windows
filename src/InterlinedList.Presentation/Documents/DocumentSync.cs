using System.Numerics;
using System.Text;
using System.Text.Json;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Documents;

/// <summary>
/// Document watermarks: integers sent as strings (<c>0</c> = none), shared across documents, so
/// only <c>prev_watermark</c> ahead of what we hold means a missed update.
/// </summary>
public static class Watermark
{
    public const string None = "0";

    public static int Compare(string? a, string? b)
    {
        var x = Parse(a);
        var y = Parse(b);
        if (x is { } xv && y is { } yv) return xv.CompareTo(yv);
        // Not numbers: longer is later, then ordinal (ULID-like ids sort by time).
        a ??= None;
        b ??= None;
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
    }

    public static string Max(string? a, string? b) => Compare(a, b) >= 0 ? a ?? None : b ?? None;

    private static BigInteger? Parse(string? s) =>
        string.IsNullOrWhiteSpace(s) ? BigInteger.Zero : BigInteger.TryParse(s.Trim().Trim('"'), out var v) ? v : null;
}

/// <summary>
/// Yjs updates the editor produced that the server hasn't acknowledged yet, kept per document
/// so they survive closing the document or a dropped connection (spec §5.6: offline document
/// edits are Yjs updates, re-sent after a <c>/state</c> re-fetch; never written as Markdown).
/// </summary>
public sealed class PendingDocumentUpdates
{
    private readonly Dictionary<string, List<byte[]>> _byDocument = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public IReadOnlyList<byte[]> Get(string documentId)
    {
        lock (_gate) return _byDocument.TryGetValue(documentId, out var l) ? l.ToList() : [];
    }

    public int Count(string documentId)
    {
        lock (_gate) return _byDocument.TryGetValue(documentId, out var l) ? l.Count : 0;
    }

    public void Add(string documentId, byte[] update)
    {
        lock (_gate)
        {
            if (!_byDocument.TryGetValue(documentId, out var l)) _byDocument[documentId] = l = new List<byte[]>();
            l.Add(update);
        }
    }

    public byte[]? Peek(string documentId)
    {
        lock (_gate) return _byDocument.TryGetValue(documentId, out var l) && l.Count > 0 ? l[0] : null;
    }

    /// <summary>Removes the update once the server stored it.</summary>
    public void Remove(string documentId, byte[] update)
    {
        lock (_gate)
        {
            if (!_byDocument.TryGetValue(documentId, out var l)) return;
            l.Remove(update);
            if (l.Count == 0) _byDocument.Remove(documentId);
        }
    }
}

/// <summary>
/// The published document schema (<c>/v1/doc-schema.json</c>), fetched once per run, and the
/// check that decides whether a live (Yjs) session may open (spec §5.7).
/// </summary>
public sealed class DocumentSchemaCache(DocumentsClient documents)
{
    private Task<DocSchemaDocument>? _schema;

    public async Task<DocSchemaDocument?> GetAsync(CancellationToken ct = default)
    {
        var task = _schema ??= documents.GetSchemaAsync(CancellationToken.None);
        try
        {
            return await task;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            _schema = null; // try again next time
            return null;
        }
    }

    /// <summary>
    /// True when the bundle, the API and the document all agree. A document with no
    /// <c>schema_version</c> yet is fine.
    /// </summary>
    public static bool Matches(string? bundleVersion, string? serverVersion, string? documentVersion) =>
        !string.IsNullOrEmpty(bundleVersion) &&
        string.Equals(bundleVersion, serverVersion, StringComparison.Ordinal) &&
        (string.IsNullOrEmpty(documentVersion) || string.Equals(documentVersion, serverVersion, StringComparison.Ordinal));

    /// <summary>What Markdown mode drops, from the schema's <c>markdown.lossy</c> list (shown before switching).</summary>
    public static string LossyNotice(DocSchemaDocument? schema)
    {
        var notes = schema?.Markdown?.Lossy?.Select(l => l.Note).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var detail = notes is { Count: > 0 }
            ? string.Join(" ", notes)
            : "Image sizes, link targets, numbered-list styles, merged table cells and table cells with several blocks don't survive.";
        return "This document opens as Markdown: live co-editing isn't available in this version of the app. " +
               "Saving Markdown drops what Markdown can't hold. " + detail;
    }
}

/// <summary>
/// Encodes the y-protocols awareness update that removes our state (a <c>null</c> state with a
/// newer clock), so others drop our caret when the document closes (spec §5.7).
/// </summary>
public static class AwarenessCodec
{
    /// <summary>Reads (client, clock) pairs from an awareness update.</summary>
    public static IReadOnlyList<(long Client, long Clock, string State)> Decode(byte[] update)
    {
        var result = new List<(long, long, string)>();
        var pos = 0;
        var count = ReadVarUint(update, ref pos);
        for (ulong i = 0; i < count; i++)
        {
            var client = (long)ReadVarUint(update, ref pos);
            var clock = (long)ReadVarUint(update, ref pos);
            var len = (int)ReadVarUint(update, ref pos);
            var state = Encoding.UTF8.GetString(update, pos, len);
            pos += len;
            result.Add((client, clock, state));
        }
        return result;
    }

    public static byte[] EncodeRemoval(long client, long clock)
    {
        var buffer = new List<byte>();
        WriteVarUint(buffer, 1);
        WriteVarUint(buffer, (ulong)client);
        WriteVarUint(buffer, (ulong)clock);
        var state = "null"u8.ToArray();
        WriteVarUint(buffer, (ulong)state.Length);
        buffer.AddRange(state);
        return buffer.ToArray();
    }

    /// <summary>Whether the state is a removal (<c>null</c>).</summary>
    public static bool IsRemoval(string state) => state.Trim() == "null";

    private static ulong ReadVarUint(byte[] data, ref int pos)
    {
        ulong value = 0;
        var shift = 0;
        while (true)
        {
            var b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return value;
            shift += 7;
        }
    }

    private static void WriteVarUint(List<byte> buffer, ulong value)
    {
        while (value > 0x7F)
        {
            buffer.Add((byte)(0x80 | (value & 0x7F)));
            value >>= 7;
        }
        buffer.Add((byte)value);
    }

    /// <summary>The <c>user.name</c> in an awareness state, if any.</summary>
    public static string? UserName(string state)
    {
        try
        {
            using var doc = JsonDocument.Parse(state);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("user", out var u) && u.TryGetProperty("name", out var n)
                ? n.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
