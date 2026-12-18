using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Lists;

public enum NewListTab { BuildFields, FromTemplate, DescribeIt, GitHub }

/// <summary>
/// The New list wizard (spec §8.2): Build fields, From a template, Describe it (AI, Standard),
/// or a GitHub repository; then title, description, visibility, folder and parent → Create list.
/// </summary>
public sealed partial class NewListWizardViewModel : ViewModelBase
{
    private readonly ListsClient _lists;
    private readonly AiClient _ai;
    private readonly GitHubClient _github;
    private readonly AppSession _session;
    private readonly AiGenerationRunner _runner;
    private CancellationTokenSource? _aiCts;

    public NewListWizardViewModel(ListsClient lists, AiClient ai, GitHubClient github, AppSession session)
    {
        _lists = lists;
        _ai = ai;
        _github = github;
        _session = session;
        _runner = new AiGenerationRunner(ai, session);
        Fields.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanAddField));
            foreach (var f in Fields) f.SetSiblings(Fields.Select(x => x.ToField()));
        };
        _session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSession.Ai) or nameof(AppSession.RealtimeState) or nameof(AppSession.Gate)) NotifyAi();
        };
    }

    /// <summary>For tests: how the AI result is awaited (polling cadence and timeouts).</summary>
    public AiGenerationRunner AiRunner => _runner;

    [ObservableProperty] private NewListTab _tab = NewListTab.BuildFields;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string? _description;
    [ObservableProperty] private string _visibility = "private";
    [ObservableProperty] private string? _folderId;
    [ObservableProperty] private string? _parentListId;

    public IReadOnlyList<Choice> Visibilities => ListSettingsViewModel.Visibilities;
    public ObservableCollection<Choice> Folders { get; } = new();
    public ObservableCollection<Choice> Parents { get; } = new();

    // ── Build fields ──

    public ObservableCollection<FieldEditorViewModel> Fields { get; } = new();
    [ObservableProperty] private FieldEditorViewModel? _selectedField;

    public bool CanAddField => Fields.Count < FieldKeys.MaxFields;

    [RelayCommand]
    private void NewField() => AddField();

    public FieldEditorViewModel AddField(string? label = null, string type = FieldTypes.Text)
    {
        FieldEditorViewModel? field = null;
        field = new FieldEditorViewModel(null, Fields.Select(f => f.ToField()), () => Fields.Where(f => f != field).Select(f => f.Key)) { Type = type };
        if (label is not null) field.Label = label;
        Fields.Add(field);
        SelectedField = field;
        return field;
    }

    [RelayCommand]
    public void RemoveField(FieldEditorViewModel field)
    {
        Fields.Remove(field);
        if (SelectedField == field) SelectedField = Fields.LastOrDefault();
    }

    [RelayCommand]
    public void MoveFieldUp(FieldEditorViewModel field)
    {
        var i = Fields.IndexOf(field);
        if (i > 0) Fields.Move(i, i - 1);
    }

    [RelayCommand]
    public void MoveFieldDown(FieldEditorViewModel field)
    {
        var i = Fields.IndexOf(field);
        if (i >= 0 && i < Fields.Count - 1) Fields.Move(i, i + 1);
    }

    // ── From a template ──

    public ObservableCollection<ListTemplate> Templates { get; } = new();
    [ObservableProperty] private ListTemplate? _selectedTemplate;

    public IReadOnlyList<TemplateField> TemplateFields => SelectedTemplate?.Fields.OrderBy(f => f.DisplayOrder).ToList() ?? [];
    public IReadOnlyList<string> TemplateExampleRows => SelectedTemplate?.SampleRows.Select(r =>
        string.Join(" · ", SelectedTemplate.Fields.Where(f => r.ContainsKey(f.Key)).Select(f => JsonValues.Text(r[f.Key])))).ToList() ?? [];

    partial void OnSelectedTemplateChanged(ListTemplate? value)
    {
        OnPropertyChanged(nameof(TemplateFields));
        OnPropertyChanged(nameof(TemplateExampleRows));
        OnPropertyChanged(nameof(AiButtonText));
        if (value is not null && string.IsNullOrWhiteSpace(Title)) Title = value.Name;
        if (value is not null && string.IsNullOrWhiteSpace(Description)) Description = value.Description;
    }

    public static string TemplateBadge(ListTemplate t) => t.Powered == true ? "Powered" : t.Builtin == true ? "AI" : "";

    // ── Describe it (AI) ──

    [ObservableProperty] private string _aiPrompt = "";
    [ObservableProperty] private string _aiStream = "";
    [ObservableProperty] private bool _isGenerating;
    [ObservableProperty] private bool _includeExampleRows = true;
    [ObservableProperty] private string? _aiError;
    [ObservableProperty] private bool _aiUsedPolling;
    private List<Dictionary<string, JsonElement>> _aiRows = new();

    /// <summary>Standard only, and only when <c>generate_list</c> is a live feature.</summary>
    public bool AiAvailable => _session.Ai is { Enabled: true } ai && ai.Features.Contains("generate_list") && _session.Gate.Can(Actions.UseAi);

    public string AiUnavailableReason => _session.Ai is { Enabled: false } || !_session.Gate.Can(Actions.UseAi)
        ? "Describe it uses AI, which needs InterlinedList Standard."
        : AiAvailable ? "" : "AI list suggestions aren't available right now.";

    /// <summary>"Suggest fields", or "Adapt “template”" when a template is selected.</summary>
    public string AiButtonText => SelectedTemplate is { } t ? $"Adapt “{t.Name}”" : "Suggest fields";

    public string AiQuotaText => _session.Ai is { RemainingToday: { } left, ActionsPerDay: { } per } ? $"{left} of {per} AI actions left today" : "";

    /// <summary>True while realtime is down: results come by polling instead of streaming.</summary>
    public bool AiWillPoll => _session.RealtimeState != RealtimeState.Connected;

    public int ExampleRowCount => _aiRows.Count;

    private void NotifyAi()
    {
        OnPropertyChanged(nameof(AiAvailable));
        OnPropertyChanged(nameof(AiUnavailableReason));
        OnPropertyChanged(nameof(AiQuotaText));
        OnPropertyChanged(nameof(AiWillPoll));
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CreateDenial));
    }

    /// <summary>Starts <c>generate_list</c>, streams <c>ai.delta</c>, and fills the field builder from <c>ai.done</c>.</summary>
    [RelayCommand]
    public async Task<bool> SuggestFieldsAsync()
    {
        if (!AiAvailable) { AiError = AiUnavailableReason; return false; }
        if (string.IsNullOrWhiteSpace(AiPrompt)) { AiError = "Say what you want to track."; return false; }
        _aiCts?.Cancel();
        _aiCts = new CancellationTokenSource();
        var ct = _aiCts.Token;
        AiError = null;
        AiStream = "";
        IsGenerating = true;
        var stream = new StringBuilder();
        AiRunResult? result = null;
        var adapt = SelectedTemplate is { } t ? new { name = t.Name, description = t.Description, fields = t.Fields } : null;
        var ok = await RunAsync(async () =>
        {
            result = await _runner.RunAsync(c => _ai.PreviewListAsync(AiPrompt.Trim(), adapt, _session.Me?.Locale, ct: c),
                delta => { stream.Append(delta); AiStream = stream.ToString(); }, ct);
        });
        IsGenerating = false;
        _ = RefreshAiStatusAsync();
        if (!ok)
        {
            AiError = ErrorMessage;
            return false;
        }
        AiUsedPolling = result!.ViaPolling;
        if (!result.Succeeded)
        {
            AiError = result.ErrorMessage ?? result.ErrorCode switch
            {
                "limit_reached" => "You've used today's AI actions.",
                "validation_failed" => "Say a little more about what you want to track.",
                _ => "The suggestion didn't work. Try again.",
            };
            return false;
        }
        if (AiListSchemaOutput.TryRead(result.Output!.Value) is not { } output)
        {
            AiError = "The suggestion couldn't be read. Try rephrasing.";
            return false;
        }
        ApplySuggestion(output);
        return true;
    }

    /// <summary>Re-reads the remaining AI quota after an action.</summary>
    private async Task RefreshAiStatusAsync()
    {
        try
        {
            var status = await _ai.GetStatusAsync();
            _session.Ai = status;
        }
        catch (ApiException) { }
    }

    [RelayCommand]
    private void CancelSuggest() => _aiCts?.Cancel();

    private void ApplySuggestion(AiListSchemaOutput output)
    {
        Fields.Clear();
        var keys = new List<string>();
        foreach (var f in output.Fields.OrderBy(f => f.DisplayOrder))
        {
            var key = FieldKeys.IsValid(f.Key) && !keys.Contains(f.Key) ? f.Key : FieldKeys.Derive(f.Label, keys);
            keys.Add(key);
            var editor = AddField(f.Label, FieldTypes.All.Contains(f.Type) ? f.Type : FieldTypes.Text);
            editor.Key = key;
            editor.Required = f.Required;
            if (f.Options is { Count: > 0 } && FieldTypes.HasOptions(editor.Type))
            {
                editor.Options.Clear();
                foreach (var o in f.Options) editor.AddOption(o.Value, o.Label, o.Color);
            }
        }
        if (string.IsNullOrWhiteSpace(Title)) Title = output.Title;
        if (string.IsNullOrWhiteSpace(Description)) Description = output.Description;
        _aiRows = output.Rows;
        OnPropertyChanged(nameof(ExampleRowCount));
        Tab = NewListTab.BuildFields;
        SelectedTemplate = null;
    }

    // ── GitHub ──

    public ObservableCollection<GitHubOrg> GitHubOrgs { get; } = new();
    public ObservableCollection<GitHubRepo> GitHubRepos { get; } = new();
    [ObservableProperty] private string? _gitHubOrg;
    [ObservableProperty] private GitHubRepo? _gitHubRepo;
    [ObservableProperty] private string? _gitHubError;

    [RelayCommand]
    public async Task<bool> LoadGitHubAsync()
    {
        GitHubError = null;
        try
        {
            var orgs = await _github.GetOrgsAsync();
            GitHubOrgs.Clear();
            foreach (var o in orgs) GitHubOrgs.Add(o);
            await LoadReposAsync();
            return true;
        }
        catch (ApiException e)
        {
            GitHubError = e.Code == "account_not_configured" ? "Connect GitHub in Settings → Integrations first." : e.Message;
            return false;
        }
    }

    partial void OnGitHubOrgChanged(string? value) => _ = LoadReposAsync();

    private async Task LoadReposAsync()
    {
        try
        {
            var repos = await _github.GetReposAsync(GitHubOrg);
            GitHubRepos.Clear();
            foreach (var r in repos.Where(r => r.HasIssues)) GitHubRepos.Add(r);
        }
        catch (ApiException e) { GitHubError = e.Message; }
    }

    partial void OnGitHubRepoChanged(GitHubRepo? value)
    {
        if (value is not null && string.IsNullOrWhiteSpace(Title)) Title = value.FullName;
    }

    // ── Create ──

    public bool CanCreate => _session.Gate.Can(Actions.CreateList);

    /// <summary>Why creating is blocked, e.g. "Free plan: 1 of 1 lists used — Upgrade".</summary>
    public string CreateDenial => _session.Gate.Check(Actions.CreateList) is { Allowed: false } gate
        ? gate.Reason == "limit_reached" && _session.Plan is { } plan
            ? $"Free plan: {plan.Usage.Lists} of {plan.FreeLimits.Lists} lists used — Upgrade to create more."
            : gate.Explanation ?? ""
        : "";

    /// <summary>The list that was created (navigate to it).</summary>
    [ObservableProperty] private List? _created;

    public async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            var templates = await _lists.GetTemplatesAsync();
            Templates.Clear();
            foreach (var t in templates.Data) Templates.Add(t);
            Folders.Clear();
            Folders.Add(new Choice(null, "No folder"));
            foreach (var f in (await _lists.GetFoldersAsync()).Data.OrderBy(f => f.Name)) Folders.Add(new Choice(f.Id, f.Name));
            Parents.Clear();
            Parents.Add(new Choice(null, "No parent"));
            foreach (var n in (await _lists.GetGraphAsync()).Nodes.Where(n => ListsAccess.CanEdit(n.MyRole)).OrderBy(n => n.Title))
                Parents.Add(new Choice(n.Id, n.Title));
        });
        NotifyAi();
    }

    [RelayCommand]
    public async Task<List?> CreateAsync()
    {
        if (!CanCreate) { ErrorMessage = CreateDenial; return null; }
        if (string.IsNullOrWhiteSpace(Title)) { ErrorMessage = "Give the list a title."; return null; }
        if (Title.Trim().Length > 200) { ErrorMessage = "Use at most 200 characters for the title."; return null; }

        var request = new ListCreateRequest
        {
            Title = Title.Trim(),
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            Visibility = Visibility,
            FolderId = FolderId,
            ParentListId = ParentListId,
        };
        switch (Tab)
        {
            case NewListTab.FromTemplate:
                if (SelectedTemplate is null) { ErrorMessage = "Choose a template."; return null; }
                request.TemplateId = SelectedTemplate.Id;
                break;
            case NewListTab.GitHub:
                if (GitHubRepo is null) { ErrorMessage = "Choose a repository."; return null; }
                request.Source = new GitHubListSource { Owner = GitHubRepo.Owner, Repo = GitHubRepo.Name };
                break;
            default:
                var keys = Fields.Select(f => f.Key).ToList();
                if (FieldKeys.Check(keys) is { Count: > 0 } keyErrors) { ErrorMessage = keyErrors[0]; return null; }
                foreach (var f in Fields)
                    if (f.Validate(keys.Where(k => k != f.Key)) is { } error) { SelectedField = f; ErrorMessage = $"{f.Label}: {error}"; return null; }
                request.Fields = Fields.Select((f, i) => f.ToField(i)).ToList();
                if (IncludeExampleRows && _aiRows.Count > 0)
                {
                    var fields = request.Fields;
                    request.InitialRows = _aiRows
                        .Select(r => r.Where(kv => fields.Any(f => f.Key == kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value))
                        .Where(r => FieldValues.ValidateRow(fields, r).Count == 0)
                        .ToList();
                }
                break;
        }

        List? list = null;
        var ok = await RunAsync(async () => list = await _lists.CreateListAsync(request));
        if (!ok)
        {
            if (LastError is { } e && (e.Is(ErrorCodes.LimitReached) || e.Is(ErrorCodes.PlanRequired)))
                await _session.RefreshCapabilitiesAsync();
            return null;
        }
        Created = list;
        _ = _session.RefreshCapabilitiesAsync();
        return list;
    }
}
