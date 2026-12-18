using System.Text;
using System.Text.Json;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Lists;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Lists;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Lists;

public sealed class ListCreationTests
{
    [Fact]
    public async Task New_list_wizard_builds_fields_and_opens_the_list()
    {
        await using var app = await ListsKit.StartAsync();
        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);
        Assert.Equal("0 of 1 lists", workspace.UsageText);

        var wizard = await workspace.NewListAsync();
        Assert.NotNull(wizard);
        wizard!.Title = "Reading";
        var title = wizard.AddField("Book title");
        Assert.Equal("book_title", title.Key); // derived from the label
        title.Required = true;
        var status = wizard.AddField("Status", FieldTypes.Select);
        Assert.Equal("Add at least one option.", status.Validate());
        status.AddOption("to_read", "To read", "#888888");
        status.AddOption("done", "Done");
        var rating = wizard.AddField("Rating", FieldTypes.Rating);
        rating.Max = 10;
        var notes = wizard.AddField("Notes", FieldTypes.Textarea);
        notes.HasVisibilityRule = true;
        notes.Visibility.AddCondition("status", RuleOps.Eq, "Done");

        var list = await wizard.CreateAsync();
        Assert.NotNull(list);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
        Assert.Equal(list!.Id, app.Navigation.CurrentParameter);

        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        Assert.Equal(["book_title", "status", "rating", "notes"], detail.Fields.Select(f => f.Key));
        Assert.True(detail.Fields[0].Required);
        Assert.Equal(10, detail.Fields[2].Validation?.Max);
        Assert.Equal("""{"all":[{"field":"status","op":"eq","value":"done"}]}""", RuleGroups.ToJsonString(RuleGroups.FromModel(detail.Fields[3].Visibility)!));
        Assert.True(detail.IsOwner);
        Assert.Equal("Grid", detail.CurrentView?.Name);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task A_template_creates_its_fields_and_example_rows()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard");
        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);
        var wizard = (await workspace.NewListAsync())!;
        Assert.Contains(wizard.Templates, t => t.Name == "Task tracker" && t.Scope == "global");
        Assert.Equal("Powered", NewListWizardViewModel.TemplateBadge(wizard.Templates.First(t => t.Name == "Reading list")));

        wizard.Tab = NewListTab.FromTemplate;
        wizard.SelectedTemplate = wizard.Templates.First(t => t.Name == "Task tracker");
        Assert.Equal("Task tracker", wizard.Title);
        Assert.Equal(["task", "status", "priority", "due"], wizard.TemplateFields.Select(f => f.Key));
        Assert.Equal(2, wizard.TemplateExampleRows.Count);
        Assert.Equal("Adapt “Task tracker”", wizard.AiButtonText);

        var list = (await wizard.CreateAsync())!;
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        Assert.Equal(2, detail.Rows.Count);
        Assert.Equal("Write the plan", detail.Rows[0].Str("task"));
        Assert.Equal("lt_TASKS0000000000000000000001", list.CreatedFrom!["template_id"].GetString());
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Describe_it_streams_an_ai_suggestion_into_the_field_builder()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard");
        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);
        var wizard = (await workspace.NewListAsync())!;
        Assert.True(wizard.AiAvailable);
        Assert.False(wizard.AiWillPoll);
        Assert.Equal("Suggest fields", wizard.AiButtonText);

        wizard.Tab = NewListTab.DescribeIt;
        wizard.AiPrompt = "books I want to read";
        Assert.True(await wizard.SuggestFieldsAsync());
        Assert.False(wizard.AiUsedPolling);
        Assert.Contains("Reading list", wizard.AiStream); // streamed ai.delta text
        Assert.Equal("Reading list", wizard.Title);
        Assert.Equal(["title", "author", "status", "rating"], wizard.Fields.Select(f => f.Key));
        Assert.Equal(3, wizard.Fields[2].Options.Count);
        Assert.Equal(NewListTab.BuildFields, wizard.Tab);
        Assert.Equal(1, wizard.ExampleRowCount);
        Assert.Contains(app.Server.Realtime.Published, p => p.Channel == "user/" + app.Server.Ada.Usr && p.Json.Contains("ai.delta"));

        var list = (await wizard.CreateAsync())!;
        var create = app.Requests("POST", "/v1/lists").Single(r => r.Path == "/v1/lists");
        Assert.Contains("\"initial_rows\"", create.Body); // example rows, not /ai/confirm
        Assert.Empty(app.Requests("POST", "/v1/ai/confirm"));
        Assert.Equal(1, list.RowCount);
    }

    [Fact]
    public async Task Describe_it_polls_for_the_result_when_realtime_is_down()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard", realtime: false);
        var wizard = new NewListWizardViewModel(app.Lists(), app.Get<AiClient>(), app.Get<GitHubClient>(), app.Session);
        await wizard.LoadAsync();
        wizard.AiRunner.PollInterval = TimeSpan.FromMilliseconds(100);
        Assert.True(wizard.AiAvailable); // not disabled: results are polled
        Assert.True(wizard.AiWillPoll);
        wizard.AiPrompt = "garden chores";
        Assert.True(await wizard.SuggestFieldsAsync());
        Assert.True(wizard.AiUsedPolling);
        Assert.Equal("Garden chores", wizard.Title);
        Assert.Equal(["name", "status", "due", "notes"], wizard.Fields.Select(f => f.Key));
        Assert.NotEmpty(app.Requests("GET", "/v1/ai/generations/"));
    }

    [Fact]
    public async Task A_missed_ai_done_event_falls_back_to_polling_and_errors_are_shown()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard");
        app.Store().DropAiDone = true;
        var wizard = new NewListWizardViewModel(app.Lists(), app.Get<AiClient>(), app.Get<GitHubClient>(), app.Session);
        wizard.AiRunner.EventGrace = TimeSpan.FromMilliseconds(300);
        wizard.AiRunner.PollInterval = TimeSpan.FromMilliseconds(100);
        wizard.AiPrompt = "team offsites";
        Assert.True(await wizard.SuggestFieldsAsync());
        Assert.True(wizard.AiUsedPolling);
        Assert.Equal("Team offsites", wizard.Title);

        app.Store().DropAiDone = false;
        wizard.AiPrompt = "please fail";
        Assert.False(await wizard.SuggestFieldsAsync());
        Assert.Equal("The model couldn't finish. Try again.", wizard.AiError);

        wizard.AiPrompt = " ";
        Assert.False(await wizard.SuggestFieldsAsync());
        Assert.Equal("Say what you want to track.", wizard.AiError);
    }

    [Fact]
    public async Task Ai_is_standard_only_and_confirm_validates_edits()
    {
        await using var app = await ListsKit.StartAsync(plan: "free");
        var wizard = new NewListWizardViewModel(app.Lists(), app.Get<AiClient>(), app.Get<GitHubClient>(), app.Session);
        Assert.False(wizard.AiAvailable);
        Assert.Contains("Standard", wizard.AiUnavailableReason);
        wizard.AiPrompt = "anything";
        Assert.False(await wizard.SuggestFieldsAsync());
        Assert.Empty(app.Requests("POST", "/v1/ai/preview"));
        var ai = app.Get<AiClient>();
        var denied = await Assert.ThrowsAsync<ApiException>(() => ai.PreviewListAsync("x"));
        Assert.Equal(ErrorCodes.PlanRequired, denied.Code);

        // On Standard, a Markdown template preview is confirmed into a list template (ai.applied).
        app.Server.Ada.Plan = "standard";
        await app.Session.RefreshAsync();
        var applied = new TaskCompletionSource<JsonElement>();
        app.Session.RealtimeEvent += (_, e) => { if (e.Type == "ai.applied") applied.TrySetResult(e.Data); };
        var runner = new AiGenerationRunner(ai, app.Session);
        var result = await runner.RunAsync(ct => ai.PreviewListAsync("conference talks", documentTemplate: true, ct: ct), null);
        Assert.Equal(JsonValueKind.String, result.Output!.Value.ValueKind);
        Assert.Throws<ArgumentException>(() => { _ = ai.ConfirmAsync(result.GenerationId, "generate_list", JsonValues.From(new { parts = new[] { "x" } })); });
        var markdown = "# Talks\n\n| Talk | Speaker |\n| --- | --- |\n";
        var applying = await ai.ConfirmAsync(result.GenerationId, "generate_list", JsonValues.From(markdown));
        Assert.Equal("applying", applying.Status);
        var evt = await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var templateId = evt.GetProperty("template_id").GetString();
        var templates = await app.Lists().GetTemplatesAsync();
        Assert.Contains(templates.Data, t => t.Id == templateId && t.Name == "Talks" && t.Fields.Select(f => f.Key).SequenceEqual(["talk", "speaker"]));
        Assert.Equal("applied", (await ai.GetGenerationAsync(result.GenerationId)).Status);
    }

    [Fact]
    public async Task The_free_plan_keeps_one_list()
    {
        await using var app = await ListsKit.StartAsync(plan: "free");
        await app.CreateListAsync("First");
        await app.Session.RefreshCapabilitiesAsync();
        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);

        Assert.True(workspace.IsFreePlan);
        Assert.Equal("1 of 1 lists", workspace.UsageText);
        Assert.False(workspace.CanCreateList);
        Assert.Equal("Free plan: 1 of 1 lists used — Upgrade", workspace.CreateListDenial);
        Assert.Null(await workspace.NewListAsync()); // said before starting
        Assert.Equal(workspace.CreateListDenial, workspace.ErrorMessage);

        var e = await Assert.ThrowsAsync<ApiException>(() => app.CreateListAsync("Second"));
        Assert.Equal(ErrorCodes.LimitReached, e.Code);
        Assert.Equal(403, (int)e.Status);

        // Deleting frees the slot; restoring is refused while it's taken again.
        var first = workspace.Lists.Single();
        app.Dialogs.Answer(true);
        Assert.True(await workspace.DeleteListAsync(first));
        await TestApp.Eventually(() => workspace.CanCreateList);
        Assert.Equal("0 of 1 lists", workspace.UsageText);
    }

    [Fact]
    public async Task Import_csv_creates_a_new_list_without_a_mapping()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard");
        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);
        app.Files.QueueFile("contacts.csv", Encoding.UTF8.GetBytes("Name,Age,Joined\nAda,36,2026-01-02\nGrace,45,2026-03-04\n"));

        var listId = await workspace.ImportCsvAsync();
        Assert.NotNull(listId);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
        var import = app.Requests("POST", "/v1/imports").Single();
        Assert.Contains("\"kind\":\"list_csv\"", import.Body);
        Assert.DoesNotContain("mapping", import.Body);
        Assert.Contains("\"purpose\":\"import\"", app.Requests("POST", "/v1/media/uploads").Single().Body);

        var detail = await app.OpenAsync(listId!, waitForRealtime: false);
        Assert.Equal(["name", "age", "joined"], detail.Fields.Select(f => f.Key));
        Assert.Equal(FieldTypes.Number, detail.Fields[1].Type);
        Assert.Equal(FieldTypes.Date, detail.Fields[2].Type);
        Assert.Equal(2, detail.TotalCount);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task A_github_backed_list_mirrors_issues_and_refreshes()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard");
        var wizard = new NewListWizardViewModel(app.Lists(), app.Get<AiClient>(), app.Get<GitHubClient>(), app.Session);
        await wizard.LoadAsync();
        wizard.Tab = NewListTab.GitHub;
        Assert.True(await wizard.LoadGitHubAsync());
        Assert.Contains(wizard.GitHubOrgs, o => o.Login == "interlined-labs");
        wizard.GitHubRepo = wizard.GitHubRepos.First(r => r.FullName == "interlined-labs/roadmap");
        Assert.Equal("interlined-labs/roadmap", wizard.Title);
        var list = (await wizard.CreateAsync())!;
        Assert.Equal("github", list.Source);

        var detail = await app.OpenAsync(list.Id);
        Assert.True(detail.IsGitHub);
        Assert.Equal(2, detail.Rows.Count);
        Assert.Equal("Offline mode", detail.Rows[0].Str("title"));
        await detail.LoadGitHubPickersAsync();
        Assert.Contains(detail.GitHubLabels, l => l.Name == "bug");
        var fields = await detail.OpenFieldsEditorAsync();
        Assert.True(fields.IsReadOnlySchema);

        // A new issue appears upstream; Refresh from GitHub picks it up via list.synced.
        await app.Get<GitHubClient>().CreateIssueAsync("interlined-labs/roadmap", "Dark mode", "Please");
        Assert.True(await detail.RefreshFromGitHubAsync());
        await TestApp.Eventually(() => !detail.IsSyncing && detail.Rows.Count == 3, TimeSpan.FromSeconds(5));
        Assert.Contains("1 new", detail.StatusMessage);

        // Editing a row edits the issue; deleting closes it.
        Assert.True(await detail.EditCellAsync(detail.Rows[2], "title", "Dark mode everywhere"));
        Assert.Equal("Dark mode everywhere", app.Store().Repos["interlined-labs/roadmap"].Issues.Single(i => i.Number == 3).Title);

        app.Store().NextSyncFailure = "auth_expired";
        await detail.RefreshFromGitHubAsync();
        await TestApp.Eventually(() => detail.ErrorMessage?.Contains("auth_expired") == true, TimeSpan.FromSeconds(5));

        app.Store().GitHubDisconnected.Add(app.Server.Ada.Id);
        var w2 = new NewListWizardViewModel(app.Lists(), app.Get<AiClient>(), app.Get<GitHubClient>(), app.Session);
        Assert.False(await w2.LoadGitHubAsync());
        Assert.Contains("Settings → Integrations", w2.GitHubError);
        await detail.CloseAsync();
    }
}
