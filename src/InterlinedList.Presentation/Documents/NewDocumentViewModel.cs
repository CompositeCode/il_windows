using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Documents;

/// <summary>
/// The New document dialog (spec §7.2): Title, Folder, Visibility, Start from (Blank or a
/// template). Creates with <c>POST /v1/documents</c> or <c>/from-template</c>.
/// </summary>
public sealed partial class NewDocumentViewModel(DocumentsClient documents, AppSession session) : ViewModelBase
{
    public const int MaxTitleLength = 200;

    private string _idempotencyKey = IdempotencyKey.New();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private string _title = "";

    [ObservableProperty] private FolderOption? _folder;
    [ObservableProperty] private VisibilityOption _visibility = VisibilityOption.All[0];
    [ObservableProperty] private TemplateOption? _startFrom;
    [ObservableProperty] private string? _titleError;

    public ObservableCollection<FolderOption> Folders { get; } = new();
    public ObservableCollection<TemplateOption> Templates { get; } = new();
    public IReadOnlyList<VisibilityOption> Visibilities => VisibilityOption.All;

    /// <summary>The created document, once <see cref="CreateCommand"/> succeeds.</summary>
    public Document? Created { get; private set; }

    public event EventHandler<Document>? DocumentCreated;

    /// <summary>Fills the folder and template choices; <paramref name="folderId"/> preselects a folder.</summary>
    public async Task LoadAsync(IEnumerable<FolderOption> folders, string? folderId, CancellationToken ct = default)
    {
        Folders.Clear();
        Folders.Add(new FolderOption(null, "Top level"));
        foreach (var f in folders) Folders.Add(f);
        Folder = Folders.FirstOrDefault(f => f.Id == folderId) ?? Folders[0];

        Templates.Clear();
        Templates.Add(new TemplateOption(null, "Blank"));
        StartFrom = Templates[0];
        await RunAsync(async () =>
        {
            foreach (var t in (await documents.GetTemplatesAsync(ct)).OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase))
                Templates.Add(new TemplateOption(t.Id, t.Title));
        });
        _idempotencyKey = IdempotencyKey.New();
    }

    private bool CanCreate() => !string.IsNullOrWhiteSpace(Title) && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        TitleError = null;
        var title = Title.Trim();
        if (title.Length > MaxTitleLength)
        {
            TitleError = $"Titles can be up to {MaxTitleLength} characters.";
            return;
        }
        // Say so before trying when the Free plan is full (spec §5.3).
        var gate = session.Gate.Check(Actions.CreateDocument);
        if (!gate.Allowed)
        {
            ErrorMessage = UsageExplanation(gate);
            return;
        }

        await RunAsync(async () =>
        {
            Created = StartFrom?.Id is { } templateId
                ? await documents.CreateFromTemplateAsync(templateId, title, Folder?.Id, Visibility.Value, _idempotencyKey)
                : await documents.CreateAsync(title, Folder?.Id, Visibility.Value, null, _idempotencyKey);
            _idempotencyKey = IdempotencyKey.New();
            _ = session.RefreshCapabilitiesAsync(); // usage "n of 5" moved
            DocumentCreated?.Invoke(this, Created);
        });
    }

    private string UsageExplanation(Gate gate)
    {
        var plan = session.Plan;
        if (gate.Reason == "limit_reached" && plan is not null && plan.FreeLimits.Documents > 0)
            return $"Free plan: {plan.Usage.Documents} of {plan.FreeLimits.Documents} documents used. Upgrade to Standard to create more.";
        return gate.Explanation ?? CapabilityGate.Explain(gate.Reason);
    }
}
