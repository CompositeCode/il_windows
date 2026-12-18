using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>What an export can include, with its record count for the chosen scope.</summary>
public sealed partial class ExportKindOption(string key, string label, bool supportsMarkdown) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public bool SupportsMarkdown { get; } = supportsMarkdown;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private long _count;
    public string Display => $"{Label} ({Count:N0})";
    partial void OnCountChanged(long value) => OnPropertyChanged(nameof(Display));
}

/// <summary>An export on the recent list.</summary>
public sealed record ExportItem(Job Job)
{
    public string Id => Job.Id;
    public string Status => Job.Status;
    public bool IsReady => Job.Status == "ready";
    public string Title => (Job.Kinds is { Count: > 0 } k ? string.Join(", ", k) : "Export") + (Job.Format is { } f ? $" · {f.ToUpperInvariant()}" : "");

    public string Detail
    {
        get
        {
            var created = DateTimeOffset.TryParse(Job.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var c)
                ? c.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "";
            var status = Job.Status switch { "queued" => "Queued", "running" => "Preparing", "ready" => "Ready", "failed" => "Failed", var s => s };
            return string.IsNullOrEmpty(created) ? status : $"{status} · {created}";
        }
    }
}

/// <summary>An import file type.</summary>
public sealed record ImportKind(string Kind, string Label, string Description, IReadOnlyList<string> Extensions);

/// <summary>Settings → Data (spec §10.9): exports and imports.</summary>
public sealed partial class DataSectionViewModel : SettingsSectionViewModel
{
    public static readonly IReadOnlyList<Choice> FormatChoices = [new("csv", "CSV"), new("json", "JSON"), new("md", "Markdown")];
    public static readonly IReadOnlyList<Choice> ScopeChoices = [new("mine", "Mine"), new("shared", "Shared with me"), new("all", "Everything")];

    public static readonly IReadOnlyList<ImportKind> ImportKinds =
    [
        new("list_csv", "CSV or TSV → new list", "Columns come from the header row.", [".csv", ".tsv"]),
        new("markdown_zip", "Zip of Markdown → documents", "Each .md file becomes a document.", [".zip"]),
        new("mastodon_archive", "Mastodon archive → messages", "The archive from Mastodon's Import and export page.", [".zip", ".tar.gz", ".tgz", ".gz"]),
        new("bluesky_car", "Bluesky repository → messages", "The .car file from Bluesky's Export my data.", [".car"]),
    ];

    public const string ImportPrivacyNote = "Imported messages are private (only you can see them) until you change them.";

    private readonly AppSession _session;
    private readonly JobsClient _jobs;
    private readonly MediaUploader _uploader;
    private readonly IFilePicker _files;
    private readonly IClipboard _clipboard;
    private readonly INotifier _notifier;
    private readonly IHttpClientFactory? _httpFactory;

    public DataSectionViewModel(AppSession session, JobsClient jobs, MediaUploader uploader, IFilePicker files, IClipboard clipboard,
        INotifier notifier, INavigationService navigation, IHttpClientFactory? httpFactory = null) : base(navigation)
    {
        _session = session;
        _jobs = jobs;
        _uploader = uploader;
        _files = files;
        _clipboard = clipboard;
        _notifier = notifier;
        _httpFactory = httpFactory;
        ExportKinds =
        [
            new("messages", "Messages", true), new("lists", "Lists (schema)", true), new("list_rows", "List rows", true),
            new("documents", "Documents", true), new("follows", "Follows", false), new("bookmarks", "Bookmarks", false),
            new("blog", "Blog posts", true),
        ];
        foreach (var k in ExportKinds) k.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ExportKindOption.IsSelected)) OnKindsChanged(); };
        _session.RealtimeEvent += OnRealtimeEvent;
    }

    public IReadOnlyList<ExportKindOption> ExportKinds { get; }

    public IReadOnlyList<ImportKind> ImportKindItems => ImportKinds;

    public string ImportPrivacyNoteText => ImportPrivacyNote;
    public ObservableCollection<ExportItem> Exports { get; } = new();

    [ObservableProperty] private string _format = "json";
    [ObservableProperty] private string _scope = "mine";
    [ObservableProperty] private bool _includePlatformBundle;
    [ObservableProperty] private string? _activeExportId;
    [ObservableProperty] private string? _exportStatus;
    [ObservableProperty] private double _importProgress;
    [ObservableProperty] private string? _importStatus;
    [ObservableProperty] private bool _isImporting;

    /// <summary>Markdown can't hold follows or bookmarks.</summary>
    public bool IsMarkdownAllowed => !ExportKinds.Any(k => k.IsSelected && !k.SupportsMarkdown);

    public bool CanStartExport => ExportKinds.Any(k => k.IsSelected) && (Format != "md" || IsMarkdownAllowed) && ActiveExportId is null;

    private void OnKindsChanged()
    {
        if (Format == "md" && !IsMarkdownAllowed) Format = "json";
        OnPropertyChanged(nameof(IsMarkdownAllowed));
        OnPropertyChanged(nameof(CanStartExport));
    }

    partial void OnFormatChanged(string value) => OnPropertyChanged(nameof(CanStartExport));
    partial void OnActiveExportIdChanged(string? value) => OnPropertyChanged(nameof(CanStartExport));

    partial void OnScopeChanged(string value)
    {
        if (IsLoaded) _ = SectionRunAsync(LoadCountsAsync, showBusy: false);
    }

    protected override async Task LoadCoreAsync()
    {
        await LoadCountsAsync();
        await LoadExportsAsync();
    }

    private async Task LoadCountsAsync()
    {
        var counts = await _jobs.GetExportCountsAsync(Scope);
        var c = counts.Counts;
        foreach (var k in ExportKinds)
        {
            k.Count = k.Key switch
            {
                "messages" => c.Messages,
                "lists" => c.Lists,
                "list_rows" => c.ListRows,
                "documents" => c.Documents,
                "follows" => c.Follows,
                "bookmarks" => c.Bookmarks,
                "blog" => c.Blog,
                _ => 0,
            };
        }
    }

    private async Task LoadExportsAsync()
    {
        var page = await _jobs.ListExportsAsync(new PageRequest(50));
        Exports.Clear();
        foreach (var j in page.Data) Exports.Add(new ExportItem(j));
    }

    // ── Export ──

    [RelayCommand]
    private async Task StartExportAsync()
    {
        var kinds = ExportKinds.Where(k => k.IsSelected).Select(k => k.Key).ToList();
        if (kinds.Count == 0)
        {
            ErrorMessage = "Choose what to include.";
            return;
        }
        if (Format == "md" && !IsMarkdownAllowed)
        {
            ErrorMessage = "Markdown isn't available for Follows or Bookmarks. Choose CSV or JSON.";
            return;
        }
        ExportStarted? started = null;
        if (!await SectionRunAsync(async () => started = await _jobs.StartExportAsync(kinds, Format, Scope, IncludePlatformBundle)) || started is null)
            return;
        ActiveExportId = started.ExportId;
        ExportStatus = "Preparing your export…";
        await SectionRunAsync(LoadExportsAsync, showBusy: false);
        _ = TrackExportAsync(started.ExportId);
    }

    /// <summary>Waits for an export to finish (polling; <c>export.ready</c> over realtime finishes it sooner).</summary>
    public async Task<Job?> TrackExportAsync(string exportId)
    {
        Job? job = null;
        await SectionRunAsync(async () => job = await _jobs.WaitAsync(exportId, isImport: false), showBusy: false);
        if (job is not null) OnExportFinished(job);
        return job;
    }

    private void OnExportFinished(Job job)
    {
        if (ActiveExportId != job.Id) return;
        ActiveExportId = null;
        var i = Exports.ToList().FindIndex(e => e.Id == job.Id);
        if (i >= 0) Exports[i] = new ExportItem(job);
        else Exports.Insert(0, new ExportItem(job));
        if (job.Status == "ready")
        {
            ExportStatus = "Your export is ready to download.";
            _notifier.Show("Your export is ready", "Open Settings → Data to download it.", "/settings/data");
        }
        else
        {
            ExportStatus = "The export failed." + (job.Errors is { Count: > 0 } errors ? " " + string.Join(" ", errors) : "");
        }
    }

    private void OnRealtimeEvent(object? sender, RealtimeEvent e)
    {
        if (e.Type != "export.ready") return;
        var id = e.Data.ValueKind == JsonValueKind.Object
            ? (e.Data.TryGetProperty("export_id", out var x) ? x.GetString() : e.Data.TryGetProperty("id", out var y) ? y.GetString() : null)
            : null;
        if (id is null || id != ActiveExportId) return;
        _ = SectionRunAsync(async () => OnExportFinished(await _jobs.GetExportAsync(id)), showBusy: false);
    }

    /// <summary>Copies a fresh 24-hour download link (each read mints a new one).</summary>
    [RelayCommand]
    private async Task GetLinkAsync(ExportItem? export)
    {
        if (export is null) return;
        Job? job = null;
        if (!await SectionRunAsync(async () => job = await _jobs.GetExportAsync(export.Id)) || job is null) return;
        if (job.DownloadUrl is not { Length: > 0 } url)
        {
            ErrorMessage = job.Status == "ready" ? "This export has expired." : "This export isn't ready yet.";
            return;
        }
        _clipboard.SetText(url);
        StatusMessage = "Download link copied. It works for 24 hours.";
    }

    /// <summary>Downloads an export to a file the person chooses.</summary>
    [RelayCommand]
    private async Task DownloadAsync(ExportItem? export)
    {
        if (export is null) return;
        Job? job = null;
        if (!await SectionRunAsync(async () => job = await _jobs.GetExportAsync(export.Id)) || job is null) return;
        if (job.DownloadUrl is not { Length: > 0 } url)
        {
            ErrorMessage = job.Status == "ready" ? "This export has expired." : "This export isn't ready yet.";
            return;
        }
        var extension = ExtensionFor(url, job.Format);
        var target = await _files.PickSaveAsync($"interlinedlist-export-{DateTime.Now:yyyy-MM-dd}{extension}", extension);
        if (target is null) return;
        IsBusy = true;
        try
        {
            using var http = _httpFactory?.CreateClient("uploads") ?? new HttpClient();
            http.Timeout = TimeSpan.FromMinutes(10);
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
            {
                ErrorMessage = $"The download failed ({(int)response.StatusCode}). Try Get link to download it in your browser.";
                return;
            }
            await using (target)
            await using (var source = await response.Content.ReadAsStreamAsync())
                await source.CopyToAsync(target);
            StatusMessage = "Export downloaded.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
        {
            ErrorMessage = "The download didn't finish. Check your connection and try again.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public static string ExtensionFor(string url, string? format)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        var ext = Path.GetExtension(path);
        if (!string.IsNullOrEmpty(ext) && ext.Length <= 5) return ext;
        return ".zip";
    }

    // ── Import ──

    [RelayCommand]
    private async Task ImportAsync(ImportKind? kind)
    {
        if (kind is null || IsImporting) return;
        var picked = await _files.PickFilesAsync(kind.Extensions, multiple: false);
        if (picked.Count == 0) return;
        var file = picked[0];
        if (!kind.Extensions.Any(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorMessage = $"Choose a {string.Join(" or ", kind.Extensions)} file.";
            return;
        }
        IsImporting = true;
        ImportProgress = 0;
        ImportStatus = $"Uploading {file.Name}…";
        try
        {
            var progress = new Progress<double>(p => ImportProgress = p);
            Job? job = null;
            var ok = await SectionRunAsync(async () =>
            {
                // Import uploads stay pending; the import starts without waiting for media.ready.
                var media = await _uploader.UploadAsync(file, "import", progress, waitForReady: false);
                ImportStatus = "Importing…";
                var started = await _jobs.StartImportAsync(kind.Kind, media.Id);
                job = await _jobs.WaitAsync(started.ImportId, isImport: true);
            }, showBusy: false);
            ImportStatus = !ok ? null : Summarize(kind, job);
            if (ok && job?.Status == "done") await _session.RefreshCapabilitiesAsync();
        }
        finally
        {
            IsImporting = false;
        }
    }

    public static string Summarize(ImportKind kind, Job? job)
    {
        if (job is null) return "The import didn't finish.";
        var notes = job.Errors is { Count: > 0 } errors ? " " + string.Join(" ", errors) : "";
        return job.Status switch
        {
            "done" => kind.Kind switch
            {
                "list_csv" => "Import finished: your new list is in Lists.",
                "markdown_zip" => "Import finished: your documents are in Documents.",
                _ => "Import finished. " + ImportPrivacyNote,
            } + notes,
            "failed" => "The import failed." + notes,
            _ => "The import is still running. It continues on the server; check back later.",
        };
    }
}
