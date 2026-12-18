using System.Collections.ObjectModel;
using System.Text.Json;
using InterlinedList.Core.Errors;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Lists;

public sealed partial class ListDetailViewModel
{
    /// <summary>Other people viewing this list (presence).</summary>
    public ObservableCollection<PresencePeer> Peers => _presence?.Peers ?? _noPeers;
    private readonly ObservableCollection<PresencePeer> _noPeers = new();

    internal ListPresence? Presence => _presence;

    private async Task StartPresenceWhenReadyAsync(ListPresence presence)
    {
        OnPropertyChanged(nameof(Peers));
        // Presence can be published once the refreshed ticket lists list/{id}/presence.
        var channel = $"list/{ListId}/presence";
        for (var i = 0; i < 50 && _presence == presence; i++)
        {
            if (_session.Realtime?.PublishableChannels.Contains(channel) == true) break;
            await Task.Delay(100);
        }
        if (_presence == presence) presence.Start();
    }

    /// <summary>Shows who's on which row (row headers) and cell.</summary>
    private void UpdateViewers()
    {
        var peers = _presence?.Peers.ToList() ?? [];
        foreach (var row in Rows)
        {
            var here = peers.Where(p => p.RowId == row.Id).ToList();
            row.Viewers = here.Count == 0 ? null : string.Join(", ", here.Select(p => p.Name));
            foreach (var cell in row.Cells)
                cell.FocusedBy = here.FirstOrDefault(p => p.Field == cell.Key)?.Name;
        }
    }

    private void OnCatchUp(object? sender, EventArgs e) => _ = CatchUpAsync();

    /// <summary>After a (re)connect: re-read the schema, views and the rows on screen (events aren't replayed).</summary>
    public Task<bool> CatchUpAsync() => RunAsync(async () =>
    {
        await ReloadFieldsAsync();
        await LoadViewsAsync(selectInitial: false);
        await LoadRowsAsync();
    }, showBusy: false);

    private void OnRealtimeEvent(object? sender, RealtimeEvent e)
    {
        if (e.Channel != "list/" + ListId) return;
        _ = HandleEventAsync(e);
    }

    private async Task HandleEventAsync(RealtimeEvent e)
    {
        var d = e.Data;
        switch (e.Type)
        {
            case "row.created":
            case "row.updated":
            case "row.deleted":
            case "row.moved":
                if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("row_ids", out _))
                {
                    // Bulk writes send one event for many rows: re-read the page.
                    await RefreshRowsQuietlyAsync();
                    break;
                }
                var rowId = d.TryGetProperty("row_id", out var r) ? r.GetString() : null;
                var version = d.TryGetProperty("version", out var v) && v.TryGetInt64(out var n) ? n : 0;
                if (rowId is null) break;
                // Our own writes echo back: skip versions we already have.
                if (e.Type is "row.updated" or "row.moved" && KnownVersion(rowId) >= version) break;
                var existing = FindRow(rowId);
                if (e.Type == "row.deleted")
                {
                    if (existing is not null && version > existing.Version) Rows.Remove(existing);
                    break;
                }
                if (e.Type is "row.created" or "row.moved")
                {
                    if (existing is null || version > existing.Version) await RefreshRowsQuietlyAsync();
                    if (FindRow(rowId) is { } added && existing is null) Highlight(added);
                    break;
                }
                if (existing is not null && version > existing.Version)
                {
                    try
                    {
                        var row = await _lists.GetRowAsync(ListId, rowId);
                        if (row.Version > existing.Version)
                        {
                            existing.Apply(row);
                            Highlight(existing);
                            if (RowDetails?.Row == existing) RowDetails.Refresh();
                        }
                    }
                    catch (ApiException) { }
                }
                break;
            case "schema.changed":
                await RunAsync(ReloadFieldsAsync, showBusy: false);
                break;
            case "view.changed":
                await RunAsync(() => LoadViewsAsync(selectInitial: false), showBusy: false);
                break;
            case "list.synced":
                StatusMessage = $"Refreshed from GitHub: {Int(d, "created")} new, {Int(d, "updated")} updated, {Int(d, "deleted")} removed.";
                IsSyncing = false;
                await RefreshRowsQuietlyAsync();
                break;
            case "list.sync_failed":
                IsSyncing = false;
                ErrorMessage = "Couldn't refresh from GitHub: " + (d.TryGetProperty("reason", out var reason) ? reason.GetString() : "unknown error") + ".";
                break;
            case "presence":
                UpdateViewers();
                break;
        }
    }

    private readonly Dictionary<string, long> _knownVersions = new(StringComparer.Ordinal);

    /// <summary>Records a row version this client wrote (from any view), so its echo isn't re-fetched.</summary>
    internal void NoteVersion(Core.Models.ListRow row)
    {
        lock (_knownVersions)
            if (!_knownVersions.TryGetValue(row.Id, out var v) || v < row.Version) _knownVersions[row.Id] = row.Version;
    }

    private long KnownVersion(string rowId)
    {
        lock (_knownVersions) return _knownVersions.GetValueOrDefault(rowId);
    }

    private static long Int(JsonElement d, string name) => d.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;

    /// <summary>Briefly highlights a row a collaborator changed.</summary>
    private void Highlight(RowViewModel row)
    {
        row.IsHighlighted = true;
        _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ => _dispatcher.Post(() => row.IsHighlighted = false), TaskScheduler.Default);
    }
}
