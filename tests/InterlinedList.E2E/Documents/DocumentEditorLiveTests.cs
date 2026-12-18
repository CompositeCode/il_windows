using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.FakeServer.Endpoints.Documents;
using InterlinedList.Presentation.Documents;

namespace InterlinedList.E2E.Documents;

/// <summary>Live (Yjs) editing through the bridge, realtime and the fake API.</summary>
public sealed class DocumentEditorLiveTests
{
    private static async Task<TestApp> SignedInAsync()
    {
        var app = await TestApp.StartAsync();
        await app.SignInAsync();
        return app;
    }

    [Fact]
    public async Task Opens_live_with_the_state_and_watermark_and_tracks_the_doc_channel()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);

        Assert.Equal(EditorMode.Live, editor.Mode);
        var load = Assert.IsType<EditorLoad>(bridge.Loaded);
        Assert.Equal(doc.Id, load.DocId);
        Assert.Equal("owner", load.Role);
        Assert.Equal(doc.Watermark, load.Watermark);
        Assert.Equal(DocStore.DefaultSchemaVersion, load.SchemaVersion);
        Assert.Equal("Ada Lovelace", load.User.Name);
        Assert.Equal("Hello", bridge.Text);
        Assert.Contains($"doc/{doc.Id}", app.Session.Realtime!.GrantedChannels);
    }

    [Fact]
    public async Task Load_waits_for_the_editor_to_be_ready()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello");
        app.Get<EditorBundleInfo>().SchemaVersion = DocStore.DefaultSchemaVersion;
        var editor = app.Get<DocumentEditorViewModel>();
        var bridge = new FakeEditorBridge(ready: false);
        await editor.AttachBridgeAsync(bridge);
        await editor.OnNavigatedToAsync(doc.Id);
        Assert.Null(bridge.Loaded);

        bridge.SayReady();
        await TestApp.Eventually(() => bridge.Loaded is not null);
        Assert.Equal("Hello", bridge.Text);
    }

    [Fact]
    public async Task Local_updates_are_posted_and_reach_other_editors()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello", grants: (app.Server.Grace, "editor"));
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);
        var before = editor.CurrentWatermark;

        bridge.Type(", world");
        await TestApp.Eventually(() => editor.SaveStatus == SaveStatus.Saved && editor.PendingUpdates == 0);

        var post = Assert.Single(app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/updates"));
        Assert.Equal("application/octet-stream", post.Headers["Content-Type"]);
        Assert.Equal("Hello, world\n", doc.Markdown);
        Assert.True(Watermark.Compare(editor.CurrentWatermark, before) > 0);
        // Grace (another editor) gets it as doc.update.
        Assert.Contains(app.Server.Realtime.Published, p => p.Channel == $"doc/{doc.Id}" && p.Json.Contains("\"doc.update\""));
        Assert.Equal(0, editor.StateFetches);
    }

    [Fact]
    public async Task Remote_doc_updates_are_applied_in_the_editor()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello", grants: (app.Server.Grace, "editor"));
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);

        using var grace = new YjsPeer(doc.Yjs.EncodeState());
        await app.PostUpdateAsAsync(app.Server.Grace, doc.Id, grace.AddParagraph("From Grace"));

        await TestApp.Eventually(() => bridge.Text == "Hello\nFrom Grace", TimeSpan.FromSeconds(5), "Grace's paragraph");
        Assert.Single(bridge.Of<EditorApplyRemoteUpdate>());
        Assert.Equal(doc.Watermark, editor.CurrentWatermark);
        Assert.Equal(0, editor.StateFetches);
    }

    [Fact]
    public async Task A_watermark_gap_refetches_the_state()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello", grants: (app.Server.Grace, "editor"));
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);
        var statesBefore = app.Count("GET", $"/v1/documents/{doc.Id}/state");

        // Grace's first update is stored, but its event never reaches us…
        using var grace = new YjsPeer(doc.Yjs.EncodeState());
        var missed = grace.AddParagraph("Missed");
        Assert.True(doc.Yjs.TryApply(missed));
        var store = app.Docs();
        var previous = doc.Watermark;
        doc.Watermark = store.NextWatermark();
        // …and the next event says it came after a watermark we never saw.
        var next = grace.AddParagraph("Next");
        Assert.True(doc.Yjs.TryApply(next));
        var gapPrevious = doc.Watermark;
        doc.Watermark = store.NextWatermark();
        app.Server.Realtime.Publish($"doc/{doc.Id}", "doc.update", new
        {
            update = Convert.ToBase64String(next), watermark = doc.Watermark, prev_watermark = gapPrevious, actor = app.Server.Grace.Id,
        });

        await TestApp.Eventually(() => bridge.Text == "Hello\nMissed\nNext", TimeSpan.FromSeconds(5), "the re-fetched state");
        Assert.Equal(1, editor.StateFetches);
        Assert.Equal(statesBefore + 1, app.Count("GET", $"/v1/documents/{doc.Id}/state"));
        Assert.Equal(doc.Watermark, editor.CurrentWatermark);
        Assert.NotEqual(previous, editor.CurrentWatermark);
    }

    [Fact]
    public async Task Reconnecting_catches_up_by_refetching_the_state()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello", grants: (app.Server.Grace, "editor"));
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);

        app.Server.Realtime.DropAll();
        // While we're disconnected, Grace edits (we get no event for it).
        using var grace = new YjsPeer(doc.Yjs.EncodeState());
        Assert.True(doc.Yjs.TryApply(grace.AddParagraph("While you were away")));
        doc.Watermark = app.Docs().NextWatermark();

        await TestApp.Eventually(() => editor.StateFetches >= 1, TimeSpan.FromSeconds(10), "catch-up");
        await TestApp.Eventually(() => bridge.Text.Contains("While you were away"));
    }

    [Fact]
    public async Task Failed_updates_are_kept_and_retried()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);

        app.State.Faults.Enqueue(new InjectedFault("POST", $"/v1/documents/{doc.Id}/updates", 503, "unavailable", "Try again."));
        bridge.Type("!");
        await TestApp.Eventually(() => app.Count("POST", $"/v1/documents/{doc.Id}/updates") >= 2, TimeSpan.FromSeconds(5), "the retry");
        await TestApp.Eventually(() => editor.SaveStatus == SaveStatus.Saved && editor.PendingUpdates == 0);
        Assert.Equal("Hello!\n", doc.Markdown);
    }

    [Fact]
    public async Task Updates_left_unsent_go_out_when_the_document_opens_again()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);
        editor.InitialRetryDelay = TimeSpan.FromMinutes(5); // no automatic retry in this test

        app.State.Faults.Enqueue(new InjectedFault("POST", $"/v1/documents/{doc.Id}/updates", 502, "bad_gateway", "Down."));
        bridge.Type(" again");
        await TestApp.Eventually(() => editor.SaveStatus == SaveStatus.NotSaved);
        Assert.Equal("Not saved", editor.StatusText);
        editor.OnNavigatedFrom();
        Assert.Equal(1, app.Get<PendingDocumentUpdates>().Count(doc.Id));

        var (reopened, _) = await app.OpenEditorAsync(doc.Id);
        await TestApp.Eventually(() => reopened.PendingUpdates == 0 && reopened.SaveStatus == SaveStatus.Saved);
        Assert.Equal("Hello again\n", doc.Markdown);
    }

    [Fact]
    public async Task Awareness_is_published_at_most_once_a_second_and_own_echoes_are_ignored()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Hello", grants: (app.Server.Grace, "editor"));
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);
        var channel = $"doc/{doc.Id}/awareness";
        var mine = $"\"client\":{bridge.Client}";
        int Published() { lock (app.Server.Realtime.Published) return app.Server.Realtime.Published.Count(p => p.Channel == channel && p.Json.Contains(mine)); }

        // The caret moves ten times in quick succession.
        for (var i = 0; i < 10; i++)
            bridge.Raise(EditorMessage.Awareness(AwarenessUpdate(bridge.Client, i + 1, $"{{\"user\":{{\"name\":\"Ada\"}},\"cursor\":{i}}}"), bridge.Client));
        await TestApp.Eventually(() => Published() == 1);
        await Task.Delay(400);
        Assert.Equal(1, Published());
        await TestApp.Eventually(() => Published() == 2, TimeSpan.FromSeconds(3), "the trailing publish");
        await Task.Delay(1300);
        Assert.Equal(2, Published());
        Assert.Equal(2, editor.AwarenessPublishes);

        // Our own echo isn't applied; Grace's state is, and she shows as present.
        Assert.Empty(bridge.Of<EditorApplyAwareness>());
        app.Server.Realtime.Publish(channel, "awareness", new
        {
            update = Convert.ToBase64String(AwarenessUpdate(777, 1, "{\"user\":{\"name\":\"Grace Hopper\",\"color\":\"#0f0\"}}")),
            client = 777,
        });
        await TestApp.Eventually(() => bridge.Of<EditorApplyAwareness>().Count == 1);
        Assert.True(editor.OthersEditing);
        Assert.Equal("Grace Hopper has this document open.", editor.OthersText);

        // Leaving removes our caret for everyone.
        editor.OnNavigatedFrom();
        await TestApp.Eventually(() => Published() == 3);
        string last;
        lock (app.Server.Realtime.Published) last = app.Server.Realtime.Published.Last(p => p.Channel == channel && p.Json.Contains(mine)).Json;
        using var json = System.Text.Json.JsonDocument.Parse(last);
        var removal = AwarenessCodec.Decode(Convert.FromBase64String(json.RootElement.GetProperty("data").GetProperty("update").GetString()!));
        Assert.Equal((bridge.Client, 11L, "null"), Assert.Single(removal));
        Assert.Single(bridge.Of<EditorClose>());
    }

    [Fact]
    public async Task Viewers_get_a_read_only_editor_and_commenters_comment_only()
    {
        await using var app = await SignedInAsync();
        var viewed = app.Seed(app.Server.Grace, "Viewed", "Read me", grants: (app.Server.Ada, "viewer"));
        var (viewer, viewerBridge) = await app.OpenEditorAsync(viewed.Id);
        Assert.Equal(EditorMode.Live, viewer.Mode);
        Assert.Equal("viewer", viewerBridge.Loaded!.Role);
        Assert.False(viewer.CanEdit);
        Assert.False(viewer.CanComment);
        viewerBridge.Raise(EditorMessage.LocalUpdate([0, 0]));
        await Task.Delay(100);
        Assert.Empty(app.State.RequestsTo("POST", $"/v1/documents/{viewed.Id}/updates"));

        var commented = app.Seed(app.Server.Grace, "Commented", "Discuss", grants: (app.Server.Ada, "commenter"));
        var (commenter, commenterBridge) = await app.OpenEditorAsync(commented.Id);
        Assert.Equal("commenter", commenterBridge.Loaded!.Role);
        Assert.True(commenter.CanComment);
        Assert.False(commenter.CanEdit);
    }

    [Fact]
    public async Task Insert_image_uploads_with_purpose_document_and_inserts_it()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Pics", "Hello");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);

        app.Dialogs.Answer("A red square");
        bridge.Raise(EditorMessage.ImageRequest("square.png", "image/png", [0x89, 0x50, 0x4E, 0x47]));
        await TestApp.Eventually(() => bridge.Of<EditorInsertImage>().Count == 1);

        var upload = Assert.Single(app.State.RequestsTo("POST", "/v1/media/uploads"));
        Assert.Contains("\"purpose\":\"document\"", upload.Body);
        var insert = bridge.Of<EditorInsertImage>().Single();
        Assert.Contains("/fake-media/", insert.Src);
        Assert.Equal("A red square", insert.Alt);
        Assert.Null(editor.ErrorMessage);
    }

    [Fact]
    public async Task Size_warning_at_ninety_percent_of_two_megabytes()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Big", "Hello");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);
        Assert.Null(editor.SizeWarning);

        bridge.Raise(EditorMessage.Status("saved", 1_850_000));
        Assert.True(editor.IsNearSizeLimit);
        Assert.Equal("This document is 1.9 MB of the 2 MB limit.", editor.SizeWarning);
        bridge.Raise(EditorMessage.Status("saved", 2_100_000));
        Assert.True(editor.IsOverSizeLimit);
    }

    [Fact]
    public async Task Selection_feeds_comments_and_create_from()
    {
        await using var app = await SignedInAsync();
        var doc = app.Seed(app.Server.Ada, "Notes", "Hello there");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);

        bridge.Raise(EditorMessage.Selection("Hello"));
        await editor.CommentOnSelectionCommand.ExecuteAsync(null);
        Assert.True(editor.ShowComments);
        Assert.Equal("Hello", editor.Comments.DraftQuote);

        editor.CreateFromCommand.Execute(null);
        var source = Assert.IsType<InterlinedList.Presentation.Services.CreateFromSource>(app.Navigation.CurrentParameter);
        Assert.Equal("selection", source.Type);
        Assert.Equal("Hello", source.SelectionText);
        Assert.Equal([doc.Id], source.Ids);

        // The editor's own Comment button answers with commentQuote.
        bridge.Raise(EditorMessage.CommentQuote(new string('q', 600)[..500]));
        Assert.Equal(500, editor.Comments.DraftQuote!.Length);

        // Ctrl+Alt+M inside the editor toggles the pane.
        bridge.Raise(new EditorMessage { Type = "shortcut", Action = "toggleComments" });
        Assert.False(editor.ShowComments);
    }

    /// <summary>A y-protocols awareness update for one client.</summary>
    private static byte[] AwarenessUpdate(long client, long clock, string state)
    {
        var bytes = new List<byte>();
        void Var(ulong v) { while (v > 0x7F) { bytes.Add((byte)(0x80 | (v & 0x7F))); v >>= 7; } bytes.Add((byte)v); }
        Var(1);
        Var((ulong)client);
        Var((ulong)clock);
        var s = System.Text.Encoding.UTF8.GetBytes(state);
        Var((ulong)s.Length);
        bytes.AddRange(s);
        return bytes.ToArray();
    }
}
