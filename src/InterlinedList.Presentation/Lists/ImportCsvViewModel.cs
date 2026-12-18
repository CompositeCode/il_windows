using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Lists;

/// <summary>A CSV column and the field it goes to (null = skip).</summary>
public sealed partial class ColumnMappingViewModel : ObservableObject
{
    public required string Column { get; init; }
    public required string Sample { get; init; }
    [ObservableProperty] private string? _fieldKey;
}

/// <summary>
/// Import CSV into an existing list (spec §8.4): column-mapping dialog, then upload
/// (<c>purpose: import</c>) and <c>POST /v1/lists/{id}/import {media_id, mapping}</c> — all rows
/// validated first, all or nothing.
/// </summary>
public sealed partial class ImportCsvViewModel : ViewModelBase
{
    private readonly ListDetailViewModel _owner;
    private readonly ListsClient _lists;
    private readonly JobsClient _jobs;
    private readonly MediaUploader _uploader;
    private PickedFile? _file;

    public ImportCsvViewModel(ListDetailViewModel owner, ListsClient lists, JobsClient jobs, MediaUploader uploader)
    {
        _owner = owner;
        _lists = lists;
        _jobs = jobs;
        _uploader = uploader;
        FieldChoices = [new Choice(null, "Don't import"), .. owner.Fields.Select(f => new Choice(f.Key, f.Label))];
    }

    public IReadOnlyList<Choice> FieldChoices { get; }
    public ObservableCollection<ColumnMappingViewModel> Mappings { get; } = new();
    public ObservableCollection<string> RowErrors { get; } = new();

    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private int _rowCount;
    [ObservableProperty] private double _progress;

    public async Task LoadFileAsync(PickedFile file)
    {
        _file = file;
        FileName = file.Name;
        string text;
        await using (var stream = file.Open())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            text = await reader.ReadToEndAsync();
        var table = DelimitedText.ParseCsv(text);
        RowCount = Math.Max(0, table.Count - 1);
        Mappings.Clear();
        if (table.Count == 0) return;
        var fields = _owner.Fields.ToList();
        for (var i = 0; i < table[0].Count; i++)
        {
            var header = table[0][i];
            var match = fields.FirstOrDefault(f => f.Key == header.Trim())
                        ?? fields.FirstOrDefault(f => string.Equals(f.Label, header.Trim(), StringComparison.OrdinalIgnoreCase));
            Mappings.Add(new ColumnMappingViewModel
            {
                Column = header,
                Sample = table.Count > 1 && i < table[1].Count ? table[1][i] : "",
                FieldKey = match?.Key,
            });
        }
    }

    public void Map(string column, string? fieldKey)
    {
        if (Mappings.FirstOrDefault(m => m.Column == column) is { } m) m.FieldKey = fieldKey;
    }

    /// <summary>Uploads and imports; waits for the import job.</summary>
    [RelayCommand]
    public async Task<bool> ImportAsync()
    {
        if (_file is null) return false;
        var mapping = Mappings.Where(m => !string.IsNullOrEmpty(m.FieldKey)).ToDictionary(m => m.Column, m => m.FieldKey!);
        if (mapping.Count == 0) { ErrorMessage = "Map at least one column to a field."; return false; }
        if (mapping.Values.Distinct().Count() != mapping.Count) { ErrorMessage = "Map each field from one column only."; return false; }
        RowErrors.Clear();
        Job? job = null;
        var ok = await RunAsync(async () =>
        {
            var media = await _uploader.UploadAsync(_file, "import", new Progress<double>(p => Progress = p), waitForReady: false);
            var started = await _lists.ImportIntoAsync(_owner.ListId, media.Id, mapping);
            job = await _jobs.WaitAsync(started.ImportId, isImport: true);
        });
        if (!ok)
        {
            if (LastError is { } e)
                foreach (var b in ListsClient.BatchErrors(e))
                    RowErrors.Add($"Row {b.Index + 1}: {string.Join(", ", (b.Fields ?? new()).Select(f => $"{Label(f.Key)} — {f.Value}"))}");
            return false;
        }
        if (job!.Status == "failed")
        {
            ErrorMessage = "The import failed: " + string.Join("; ", job.Errors ?? ["unknown error"]);
            return false;
        }
        var created = job.Stats is { } stats && stats.TryGetValue("created", out var c) && c.TryGetInt32(out var n) ? n : RowCount;
        _owner.ImportFinished(created);
        return true;
    }

    private string Label(string key) => _owner.Fields.FirstOrDefault(f => f.Key == key)?.Label ?? key;
}
