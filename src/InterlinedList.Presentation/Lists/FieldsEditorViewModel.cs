using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Lists;

/// <summary>
/// The Fields window (spec §8.3): add, edit, reorder, archive and restore fields; type changes
/// run a dry-run row check first; every write sends <c>If-Match: W/"{schema_version}"</c>.
/// </summary>
public sealed partial class FieldsEditorViewModel(ListsClient lists, IDialogService dialogs, IClipboard clipboard) : ViewModelBase
{
    private List<Field> _all = new();

    public string ListId { get; private set; } = "";

    [ObservableProperty] private long _schemaVersion;
    [ObservableProperty] private FieldEditorViewModel? _selected;
    [ObservableProperty] private FieldTypeCheckResult? _typeCheck;
    [ObservableProperty] private string _schemaJson = "";
    [ObservableProperty] private bool _isReadOnlySchema;

    public ObservableCollection<FieldEditorViewModel> Fields { get; } = new();
    public ObservableCollection<Field> ArchivedFields { get; } = new();

    public bool CanAddField => !IsReadOnlySchema && Fields.Count < FieldKeys.MaxFields;

    /// <summary>The rows that won't fit a pending type change, for the confirmation.</summary>
    public string TypeCheckSummary => TypeCheck is { } t
        ? t.FailingCount == 0 ? "Every row's value fits the new type." : $"{t.FailingCount:N0} rows have values that won't fit. Their data is kept as is."
        : "";

    /// <summary>Raised after a successful write, so the list re-reads its schema.</summary>
    public event EventHandler? SchemaChanged;

    /// <summary>
    /// Replaces the confirmation dialog (title, message, confirm text) — the Fields window is itself a
    /// dialog, and only one ContentDialog can be open, so it confirms inline.
    /// </summary>
    public Func<string, string, string, Task<bool>>? ConfirmOverride { get; set; }

    private Task<bool> ConfirmAsync(string title, string message, string confirm, bool destructive = false) =>
        ConfirmOverride?.Invoke(title, message, confirm) ?? dialogs.ConfirmAsync(title, message, confirm, destructive: destructive);

    partial void OnTypeCheckChanged(FieldTypeCheckResult? value) => OnPropertyChanged(nameof(TypeCheckSummary));

    public async Task LoadAsync(string listId, bool readOnlySchema = false)
    {
        ListId = listId;
        IsReadOnlySchema = readOnlySchema;
        await RunAsync(ReloadAsync);
    }

    private async Task ReloadAsync()
    {
        var result = await lists.GetFieldsAsync(ListId, includeArchived: true);
        SchemaVersion = result.SchemaVersion;
        _all = result.Data;
        var active = _all.Where(f => f.ArchivedAt is null).OrderBy(f => f.DisplayOrder).ToList();
        var selectedKey = Selected?.IsNew == false ? Selected.Key : null;
        Fields.Clear();
        foreach (var f in active) Fields.Add(new FieldEditorViewModel(f, active));
        ArchivedFields.Clear();
        foreach (var f in _all.Where(f => f.ArchivedAt is not null)) ArchivedFields.Add(f);
        Selected = selectedKey is null ? null : Fields.FirstOrDefault(f => f.Key == selectedKey);
        SchemaJson = JsonSerializer.Serialize(new { schema_version = SchemaVersion, fields = active },
            new JsonSerializerOptions(IlJson.Options) { WriteIndented = true });
        OnPropertyChanged(nameof(CanAddField));
    }

    [RelayCommand]
    private void AddField() => NewField();

    public FieldEditorViewModel NewField()
    {
        var active = Fields.Select(f => f.Original!).ToList();
        Selected = new FieldEditorViewModel(null, active, () => _all.Select(f => f.Key));
        TypeCheck = null;
        return Selected;
    }

    [RelayCommand]
    private void Select(FieldEditorViewModel field)
    {
        Selected = field;
        TypeCheck = null;
    }

    /// <summary>Runs <c>PATCH …?dry_run=true</c> for the selected field's pending change.</summary>
    [RelayCommand]
    public async Task<FieldTypeCheckResult?> CheckRowsAsync()
    {
        if (Selected is not { IsNew: false } f) return null;
        FieldTypeCheckResult? result = null;
        await RunAsync(async () =>
        {
            result = await lists.UpdateFieldAsync(ListId, f.OriginalKey!, f.Changes(), SchemaVersion, dryRun: true);
            TypeCheck = result;
        });
        return result;
    }

    /// <summary>Saves the selected field (add or edit). Returns false when it wasn't saved.</summary>
    [RelayCommand]
    public async Task<bool> SaveAsync()
    {
        if (Selected is not { } f || IsReadOnlySchema) return false;
        var others = _all.Where(x => x.Key != f.OriginalKey).Select(x => x.Key);
        if (f.Validate(others) is { } error) { ErrorMessage = error; return false; }

        if (f.IsNew)
        {
            if (Fields.Count >= FieldKeys.MaxFields) { ErrorMessage = "A list has at most 200 fields."; return false; }
            return await WriteAsync(async () =>
            {
                await lists.AddFieldAsync(ListId, f.ToField(Fields.Count == 0 ? 0 : Fields.Max(x => x.DisplayOrder) + 1), SchemaVersion);
                var key = f.Key;
                await ReloadAsync();
                Selected = Fields.FirstOrDefault(x => x.Key == key);
            });
        }

        var changes = f.Changes();
        if (changes.Count == 0) return true;
        if (f.TypeChanged)
        {
            var check = await CheckRowsAsync();
            if (check is null) return false;
            if (check.FailingCount > 0 && !await ConfirmAsync("Change the field type?",
                    $"{check.FailingCount:N0} rows have values that won't fit “{FieldTypes.Label(f.Type)}”. Their data is kept as is and shown as invalid until edited.",
                    "Change type"))
                return false;
        }
        return await WriteAsync(async () =>
        {
            await lists.UpdateFieldAsync(ListId, f.OriginalKey!, changes, SchemaVersion);
            TypeCheck = null;
            await ReloadAsync();
        });
    }

    [RelayCommand]
    public async Task<bool> ArchiveAsync(FieldEditorViewModel field)
    {
        if (field.IsNew) { if (Selected == field) Selected = null; return true; }
        if (!await ConfirmAsync("Archive this field?",
                $"“{field.Label}” is hidden from the list. Its values are kept for 30 days and you can restore it from Archived fields.", "Archive", destructive: true))
            return false;
        return await ArchiveConfirmedAsync(field);
    }

    /// <summary>Archives without asking (the caller confirmed).</summary>
    public async Task<bool> ArchiveConfirmedAsync(FieldEditorViewModel field)
    {
        if (field.IsNew) { if (Selected == field) Selected = null; return true; }
        return await WriteAsync(async () =>
        {
            await lists.ArchiveFieldAsync(ListId, field.OriginalKey!, SchemaVersion);
            if (Selected == field) Selected = null;
            await ReloadAsync();
        });
    }

    [RelayCommand]
    public Task<bool> RestoreAsync(Field field) => WriteAsync(async () =>
    {
        await lists.RestoreFieldAsync(ListId, field.Key, SchemaVersion);
        await ReloadAsync();
    });

    [RelayCommand]
    public Task<bool> MoveUpAsync(FieldEditorViewModel field) => MoveAsync(field, -1);

    [RelayCommand]
    public Task<bool> MoveDownAsync(FieldEditorViewModel field) => MoveAsync(field, +1);

    public async Task<bool> MoveAsync(FieldEditorViewModel field, int delta)
    {
        var keys = Fields.Where(f => !f.IsNew).Select(f => f.Key).ToList();
        var i = keys.IndexOf(field.Key);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= keys.Count) return false;
        (keys[i], keys[j]) = (keys[j], keys[i]);
        return await ReorderAsync(keys);
    }

    /// <summary>Saves a new order (drag-to-reorder): <c>PUT …/fields:order</c>.</summary>
    public Task<bool> ReorderAsync(IReadOnlyList<string> keys) => WriteAsync(async () =>
    {
        await lists.ReorderFieldsAsync(ListId, keys, SchemaVersion);
        await ReloadAsync();
    });

    [RelayCommand]
    private void CopySchemaJson()
    {
        clipboard.SetText(SchemaJson);
        StatusMessage = "Schema JSON copied.";
    }

    /// <summary>Runs a schema write; on a stale schema version re-reads the fields and says so.</summary>
    private async Task<bool> WriteAsync(Func<Task> write)
    {
        var ok = await RunAsync(write);
        if (ok)
        {
            SchemaChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        if (LastError is { } e && e.Is(ErrorCodes.VersionConflict))
        {
            var pending = Selected;
            await RunAsync(ReloadAsync);
            if (pending?.IsNew == true) Selected = pending;
            ErrorMessage = "Someone else changed the fields. They've been reloaded; check your change and save again.";
        }
        else if (LastError is { } e2 && e2.Code == "field_exists")
        {
            ErrorMessage = e2.Message;
        }
        return false;
    }
}
