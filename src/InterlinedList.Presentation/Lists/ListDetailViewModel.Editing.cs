using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Lists;

/// <summary>What a paste did, so it can be undone in one step.</summary>
public sealed record PasteResult(IReadOnlyList<string> CreatedRowIds, IReadOnlyDictionary<string, Dictionary<string, JsonElement>> UpdatedOriginals);

public sealed partial class ListDetailViewModel
{
    // ── Editing cells ──

    /// <summary>Validates and saves one cell (Enter). Returns false on a validation error or a conflict.</summary>
    [RelayCommand]
    public async Task<bool> CommitCellAsync(CellViewModel cell)
    {
        var row = Rows.FirstOrDefault(r => r.Cells.Contains(cell));
        if (row is null) return false;
        var parsed = cell.Parse();
        if (!parsed.Ok) return false;
        if (JsonValues.Same(parsed.Value, cell.Value)) { cell.IsEditing = false; return true; }
        if (parsed.Value is null && new RuleEvaluator(Fields).IsRequired(cell.Field, row.Data))
        {
            cell.Error = "This field is required.";
            return false;
        }
        var saved = await SaveChangesAsync(row, new Dictionary<string, JsonElement> { [cell.Key] = parsed.Value ?? JsonValues.Null });
        if (saved) cell.IsEditing = false;
        return saved;
    }

    /// <summary>Sets a cell's text and saves it, as typing and pressing Enter would.</summary>
    public Task<bool> EditCellAsync(RowViewModel row, string key, string text)
    {
        var cell = row.Cell(key) ?? throw new ArgumentException($"No visible column “{key}”.", nameof(key));
        cell.BeginEdit();
        cell.EditText = text;
        return CommitCellAsync(cell);
    }

    [RelayCommand]
    private void CancelCell(CellViewModel cell) => cell.CancelEdit();

    /// <summary>The focused cell changed (presence; ≤ 1 publish per 2 s).</summary>
    public void FocusCell(RowViewModel? row, string? fieldKey) => _presence?.Focus(row?.Id, fieldKey);

    /// <summary>
    /// Saves changed keys with <c>{changes, expect}</c> and the row's version. A stale version
    /// still merges when the server agrees; otherwise <see cref="PendingConflict"/> opens.
    /// </summary>
    public async Task<bool> SaveChangesAsync(RowViewModel row, IReadOnlyDictionary<string, JsonElement> changes)
    {
        var expect = changes.Keys.ToDictionary(k => k, k => row.ValueOf(k) ?? JsonValues.Null);
        RowSaveResult? result = null;
        var ok = await RunAsync(async () => result = await _lists.UpdateRowAsync(ListId, row.Id, changes, expect, row.Version), showBusy: false);
        if (!ok)
        {
            if (LastError is { } e)
                foreach (var (key, message) in e.FieldErrors)
                    if (row.Cell(key) is { } c) c.Error = message;
            return false;
        }
        if (result!.Row is { } saved)
        {
            NoteVersion(saved);
            row.Apply(saved);
            if (FindRow(saved.Id) is { } tableRow && !ReferenceEquals(tableRow, row)) tableRow.Apply(saved);
            return true;
        }
        PendingConflict = new RowConflictViewModel(Fields.ToList(), row, changes, result.Conflict!);
        return false;
    }

    // ── Conflicts ──

    [ObservableProperty] private RowConflictViewModel? _pendingConflict;

    /// <summary>Applies the per-field choices (Keep mine / Take theirs / Merge) and retries on the current version.</summary>
    [RelayCommand]
    public async Task<bool> ResolveConflictAsync()
    {
        if (PendingConflict is not { } conflict) return false;
        if (conflict.Build(out var changes, out var expect) is { } error) { ErrorMessage = error; return false; }
        var row = conflict.Row;
        row.Apply(conflict.Current);
        if (changes.Count == 0) { PendingConflict = null; return true; }
        RowSaveResult? result = null;
        var ok = await RunAsync(async () => result = await _lists.UpdateRowAsync(ListId, row.Id, changes, expect, conflict.Current.Version));
        if (!ok) return false;
        if (result!.Row is { } saved)
        {
            NoteVersion(saved);
            row.Apply(saved);
            PendingConflict = null;
            StatusMessage = "Your change was saved.";
            return true;
        }
        PendingConflict = new RowConflictViewModel(Fields.ToList(), row, changes, result.Conflict!);
        return false;
    }

    /// <summary>Discards my change and shows the row as it is now.</summary>
    [RelayCommand]
    public void DiscardConflict()
    {
        if (PendingConflict is { } c) c.Row.Apply(c.Current);
        PendingConflict = null;
    }

    // ── Add row ──

    [ObservableProperty] private RowFormViewModel? _newRow;
    [ObservableProperty] private bool _addAnother;
    private string? _insertAfterRowId;

    /// <summary>Opens the Add row form, optionally to insert after a row.</summary>
    [RelayCommand]
    private void ShowAddRow(RowViewModel? after) => OpenAddRow(after);

    public RowFormViewModel OpenAddRow(RowViewModel? after = null)
    {
        _insertAfterRowId = after?.Id;
        var form = new RowFormViewModel(Fields.ToList(), null);
        form.Reset(_session.Me?.Id, _time.GetUtcNow());
        NewRow = form;
        return form;
    }

    [RelayCommand]
    public void CloseAddRow() => NewRow = null;

    /// <summary>Creates the row (then moves it if inserting at a position; <c>after_id</c> on create is ignored, G39).</summary>
    [RelayCommand]
    public async Task<ListRow?> SubmitNewRowAsync()
    {
        if (NewRow is not { } form) return null;
        var data = form.TryBuild();
        if (data is null) return null;
        ListRow? created = null;
        var ok = await RunAsync(async () =>
        {
            created = await _lists.CreateRowAsync(ListId, data);
            if (_insertAfterRowId is { } after)
            {
                var moved = await _lists.MoveRowAsync(ListId, created.Id, after, null, created.Version);
                if (moved.Row is { } m) created = m;
            }
        });
        if (!ok)
        {
            if (LastError is { } e)
                foreach (var (key, message) in e.FieldErrors)
                    if (form[key] is { } c) c.Error = message;
            return null;
        }
        StatusMessage = "Row added.";
        if (AddAnother)
        {
            form.Reset(_session.Me?.Id, _time.GetUtcNow());
            if (_insertAfterRowId is not null) _insertAfterRowId = created!.Id;
        }
        else NewRow = null;
        await RefreshRowsQuietlyAsync();
        return created;
    }

    // ── Paste from a spreadsheet ──

    [ObservableProperty] private PasteResult? _lastPaste;
    public ObservableCollection<string> PasteErrors { get; } = new();

    public bool CanUndoPaste => LastPaste is not null;

    partial void OnLastPasteChanged(PasteResult? value) => OnPropertyChanged(nameof(CanUndoPaste));

    /// <summary>
    /// Pastes tab-separated text. Lines fill rows from <paramref name="anchor"/> down (starting at
    /// <paramref name="anchorKey"/>'s column); extra lines become new rows through <c>rows:batch</c>
    /// (≤ 500 per batch, all or nothing). A first line matching the column labels is a header.
    /// Everything is validated first; nothing is written when a value doesn't fit.
    /// </summary>
    public async Task<bool> PasteAsync(string text, RowViewModel? anchor = null, string? anchorKey = null)
    {
        PasteErrors.Clear();
        var table = DelimitedText.ParseTsv(text);
        if (table.Count == 0) return false;
        var columns = ColumnFields().ToList();
        var start = anchorKey is null ? 0 : Math.Max(0, columns.FindIndex(c => c.Key == anchorKey));
        var targets = columns.Skip(start).ToList();
        if (table[0].Count > 0 && table[0].All(h => h.Length > 0) &&
            table[0].All(h => columns.Any(c => string.Equals(c.Label, h.Trim(), StringComparison.OrdinalIgnoreCase) || c.Key == h.Trim())))
        {
            targets = table[0].Select(h => columns.First(c => string.Equals(c.Label, h.Trim(), StringComparison.OrdinalIgnoreCase) || c.Key == h.Trim())).ToList();
            table.RemoveAt(0);
        }

        var parsed = new List<Dictionary<string, JsonElement>>();
        for (var i = 0; i < table.Count; i++)
        {
            var data = new Dictionary<string, JsonElement>();
            for (var c = 0; c < table[i].Count && c < targets.Count; c++)
            {
                var result = FieldValues.Parse(targets[c], table[i][c]);
                if (!result.Ok) PasteErrors.Add($"Line {i + 1}, {targets[c].Label}: {result.Error}");
                else data[targets[c].Key] = result.Value ?? JsonValues.Null;
            }
            parsed.Add(data);
        }

        var anchorIndex = anchor is null ? -1 : Rows.IndexOf(anchor);
        var updates = new List<(RowViewModel Row, Dictionary<string, JsonElement> Changes)>();
        var inserts = new List<Dictionary<string, JsonElement>>();
        for (var i = 0; i < parsed.Count; i++)
        {
            if (anchorIndex >= 0 && anchorIndex + i < Rows.Count) updates.Add((Rows[anchorIndex + i], parsed[i]));
            else inserts.Add(parsed[i].Where(kv => !JsonValues.IsEmpty(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value));
        }
        for (var i = 0; i < inserts.Count; i++)
            foreach (var (key, error) in FieldValues.ValidateRow(Fields.ToList(), inserts[i]))
                PasteErrors.Add($"New row {i + 1}, {Fields.FirstOrDefault(f => f.Key == key)?.Label ?? key}: {error}");
        if (PasteErrors.Count > 0)
        {
            ErrorMessage = $"Nothing was pasted: {PasteErrors.Count} value(s) don't fit. {PasteErrors[0]}";
            return false;
        }

        var created = new List<string>();
        var originals = new Dictionary<string, Dictionary<string, JsonElement>>();
        var ok = await RunAsync(async () =>
        {
            foreach (var (row, changes) in updates)
            {
                var real = changes.Where(kv => !JsonValues.Same(kv.Value, row.ValueOf(kv.Key))).ToDictionary(kv => kv.Key, kv => kv.Value);
                if (real.Count == 0) continue;
                var before = real.Keys.ToDictionary(k => k, k => row.ValueOf(k) ?? JsonValues.Null);
                var result = await _lists.UpdateRowAsync(ListId, row.Id, real, before, row.Version);
                if (result.Row is null)
                {
                    PendingConflict = new RowConflictViewModel(Fields.ToList(), row, real, result.Conflict!);
                    throw new ApiException(System.Net.HttpStatusCode.Conflict, ErrorCodes.VersionConflict, "Someone else changed a row you pasted into. Resolve it, then paste again.");
                }
                originals[row.Id] = before;
                row.Apply(result.Row);
            }
            foreach (var chunk in inserts.Chunk(ListsClient.MaxBatch))
            {
                // One key per batch, reused if the request is retried.
                var key = IdempotencyKey.New();
                RowsBatchResult batch;
                try { batch = await _lists.CreateRowsAsync(ListId, chunk, key); }
                catch (ApiException e) when (e.Is(ErrorCodes.Network) || e.Is(ErrorCodes.IdempotencyInProgress))
                {
                    await Task.Delay(500);
                    batch = await _lists.CreateRowsAsync(ListId, chunk, key);
                }
                created.AddRange(batch.Data.Select(r => r.Id));
            }
        });
        if (!ok)
        {
            if (LastError is { } e)
                foreach (var b in ListsClient.BatchErrors(e))
                    PasteErrors.Add($"New row {b.Index + 1}: {string.Join(", ", (b.Fields ?? new()).Select(f => $"{f.Key} {f.Value}"))}");
            if (created.Count > 0 || originals.Count > 0) LastPaste = new PasteResult(created, originals);
            return false;
        }
        LastPaste = new PasteResult(created, originals);
        StatusMessage = $"Pasted {parsed.Count} row(s).";
        await RefreshRowsQuietlyAsync();
        return true;
    }

    /// <summary>Reverts the last paste: deletes the rows it added and restores the cells it changed.</summary>
    [RelayCommand]
    public async Task<bool> UndoPasteAsync()
    {
        if (LastPaste is not { } paste) return false;
        var ok = await RunAsync(async () =>
        {
            foreach (var chunk in paste.CreatedRowIds.Chunk(ListsClient.MaxBatch))
                await _lists.DeleteRowsAsync(ListId, chunk);
            foreach (var (rowId, original) in paste.UpdatedOriginals)
            {
                var current = await _lists.GetRowAsync(ListId, rowId);
                var expect = original.Keys.ToDictionary(k => k, k => current.Data.TryGetValue(k, out var v) ? v : JsonValues.Null);
                await _lists.UpdateRowAsync(ListId, rowId, original, expect, current.Version);
            }
        });
        if (!ok) return false;
        LastPaste = null;
        StatusMessage = "Paste undone.";
        await RefreshRowsQuietlyAsync();
        return true;
    }

    // ── Delete and restore ──

    public ObservableCollection<RowViewModel> RecentlyDeleted { get; } = new();

    public IReadOnlyList<RowViewModel> SelectedRows => Rows.Where(r => r.IsSelected).ToList();

    /// <summary>Deletes the selected rows (≤ 500 per request); they can be restored.</summary>
    [RelayCommand]
    public async Task<bool> DeleteSelectedAsync()
    {
        var selected = SelectedRows;
        if (selected.Count == 0) return false;
        if (!await _dialogs.ConfirmAsync("Delete rows?", $"Delete {selected.Count} row(s)? You can restore them afterwards.", "Delete", destructive: true))
            return false;
        var ok = await RunAsync(async () =>
        {
            foreach (var chunk in selected.Chunk(ListsClient.MaxBatch))
                await _lists.DeleteRowsAsync(ListId, chunk.Select(r => r.Id).ToList());
        });
        if (!ok) return false;
        foreach (var r in selected)
        {
            r.IsSelected = false;
            Rows.Remove(r);
            RecentlyDeleted.Insert(0, r);
        }
        StatusMessage = $"Deleted {selected.Count} row(s).";
        await RefreshRowsQuietlyAsync();
        return true;
    }

    [RelayCommand]
    public async Task<bool> RestoreRowAsync(RowViewModel row)
    {
        var ok = await RunAsync(() => _lists.RestoreRowAsync(ListId, row.Id));
        if (!ok) return false;
        RecentlyDeleted.Remove(row);
        StatusMessage = "Row restored.";
        await RefreshRowsQuietlyAsync();
        return true;
    }

    // ── Move (Alt+↑/↓) ──

    [RelayCommand]
    public Task<bool> MoveRowUpAsync(RowViewModel row) => MoveRowAsync(row, -1);

    [RelayCommand]
    public Task<bool> MoveRowDownAsync(RowViewModel row) => MoveRowAsync(row, +1);

    private async Task<bool> MoveRowAsync(RowViewModel row, int delta)
    {
        // Rows may have been re-read (realtime) since the caller got the row: work by id.
        if (FindRow(row.Id) is { } current) row = current;
        var i = Rows.IndexOf(row);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= Rows.Count) return false;
        var neighbour = Rows[j];
        RowSaveResult? result = null;
        var ok = await RunAsync(async () =>
            result = delta < 0
                ? await _lists.MoveRowAsync(ListId, row.Id, null, neighbour.Id, row.Version)
                : await _lists.MoveRowAsync(ListId, row.Id, neighbour.Id, null, row.Version), showBusy: false);
        if (!ok) return false;
        if (result!.Row is null)
        {
            // The row changed meanwhile: take the current version and try once more.
            row.Apply(result.Conflict!.Current);
            return await MoveRowAsync(row, delta);
        }
        NoteVersion(result.Row);
        row.Apply(result.Row);
        var from = Rows.IndexOf(row);
        var to = Rows.IndexOf(neighbour);
        if (from >= 0 && to >= 0) Rows.Move(from, to);
        return true;
    }

    // ── Row details ──

    [ObservableProperty] private RowDetailsViewModel? _rowDetails;

    [RelayCommand]
    public async Task<RowDetailsViewModel?> OpenRowDetailsAsync(RowViewModel row)
    {
        var details = new RowDetailsViewModel(this, _lists, row, _session);
        RowDetails = details;
        _presence?.Focus(row.Id, null);
        await details.LoadAsync();
        return details;
    }

    public async Task<RowDetailsViewModel?> OpenRowDetailsByIdAsync(string rowId)
    {
        var row = FindRow(rowId);
        if (row is null)
        {
            ListRow? fetched = null;
            if (!await RunAsync(async () => fetched = await _lists.GetRowAsync(ListId, rowId))) return null;
            row = new RowViewModel(fetched!, ColumnFields());
        }
        return await OpenRowDetailsAsync(row);
    }

    [RelayCommand]
    public void CloseRowDetails()
    {
        RowDetails = null;
        _presence?.Focus(null, null);
    }

    // ── Image and file cells ──

    /// <summary>
    /// Uploads a file for an image/file cell (<c>purpose: list_cell</c>) and saves its <c>md_…</c>
    /// id (added to the list when the field allows several). Form cells (Add row, details) just get the value.
    /// </summary>
    [RelayCommand]
    public async Task<bool> UploadCellAsync(CellViewModel cell)
    {
        if (cell.Type is not (FieldTypes.Image or FieldTypes.File)) return false;
        var extensions = cell.Type == FieldTypes.Image ? new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".heic" } : Array.Empty<string>();
        var picked = await _files.PickFilesAsync(extensions, multiple: false);
        if (picked.Count == 0) return false;
        if (_uploader.Validate(picked[0]) is { } problem) { cell.Error = problem; return false; }
        Media? media = null;
        if (!await RunAsync(async () => media = await _uploader.UploadAsync(picked[0], "list_cell"), showBusy: false))
        {
            cell.Error = ErrorMessage;
            return false;
        }
        if (media!.Status is "failed" or "quarantined") { cell.Error = "The upload couldn't be processed."; return false; }
        var multiple = cell.Field.Validation?.Multiple == true;
        var ids = multiple && cell.Value is { ValueKind: JsonValueKind.Array } existing
            ? existing.EnumerateArray().Select(JsonValues.Text).ToList() : new List<string>();
        ids.Add(media.Id);
        cell.BeginEdit();
        cell.EditText = multiple ? string.Join(", ", ids) : media.Id;
        var row = Rows.FirstOrDefault(r => r.Cells.Contains(cell));
        return row is null || await CommitCellAsync(cell);
    }

    // ── Import CSV into this list ──

    [ObservableProperty] private ImportCsvViewModel? _import;

    /// <summary>Picks a CSV/TSV and opens the column-mapping step.</summary>
    [RelayCommand]
    public async Task<ImportCsvViewModel?> StartImportAsync()
    {
        var files = await _files.PickFilesAsync([".csv", ".tsv", ".txt"], multiple: false);
        if (files.Count == 0) return null;
        var import = new ImportCsvViewModel(this, _lists, _jobs, _uploader);
        await import.LoadFileAsync(files[0]);
        Import = import;
        return import;
    }

    internal void ImportFinished(int created)
    {
        Import = null;
        StatusMessage = $"Imported {created:N0} row(s).";
        _ = RefreshRowsQuietlyAsync();
    }
}
