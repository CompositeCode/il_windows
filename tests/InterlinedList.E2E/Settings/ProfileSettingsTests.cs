using InterlinedList.E2E.Support;
using InterlinedList.Presentation.AccountSettings;

namespace InterlinedList.E2E.SettingsTests;

public sealed class ProfileSettingsTests
{
    [Fact]
    public async Task Profile_edit_saves_bio_links_pronouns_location_and_pins()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<ProfileSectionViewModel>();
        Assert.Equal("Ada Lovelace", vm.DisplayName);

        vm.Bio = "Writes **notes** on the Analytical Engine.";
        Assert.Equal("Writes notes on the Analytical Engine.", vm.BioPreview);
        vm.AddLinkCommand.Execute(null);
        vm.Links[0].Url = "https://example.com/ada";
        vm.Links[0].Label = "Home";
        vm.Pronouns = "she/her";
        vm.Location = "London";
        vm.AddPinned(ProfileSectionViewModel.ParsePinned("https://interlinedlist.com/@ada/m/m_01JABCDEFGHJKMNPQRSTVWXYZ0")!);
        vm.AddPinned(ProfileSectionViewModel.ParsePinned("l_01JABCDEFGHJKMNPQRSTVWXYZ1")!);
        await vm.SaveProfileCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.Equal("Saved", vm.SavedText);
        var ada = app.Server.Ada;
        Assert.Equal("Writes **notes** on the Analytical Engine.", ada.Bio);
        Assert.Equal(("https://example.com/ada", (string?)"Home"), ada.Links.Single());
        Assert.Equal("she/her", ada.Pronouns);
        Assert.Equal("London", ada.Location);
        Assert.Equal([("message", "m_01JABCDEFGHJKMNPQRSTVWXYZ0"), ("list", "l_01JABCDEFGHJKMNPQRSTVWXYZ1")], ada.Pinned);
        // The display name belongs to the SubstratalApps account and is never sent (D-77).
        Assert.False(app.LastRequest("PATCH", "/v1/me/profile").Body().TryGetProperty("display_name", out _));
        Assert.Equal("she/her", app.Session.Me?.Pronouns);
    }

    [Fact]
    public async Task Profile_validation_stops_bad_values_before_saving()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<ProfileSectionViewModel>();

        vm.Bio = new string('x', 501);
        await vm.SaveProfileCommand.ExecuteAsync(null);
        Assert.Contains("500", vm.ErrorMessage);

        vm.Bio = "ok";
        vm.Pronouns = new string('p', 41);
        await vm.SaveProfileCommand.ExecuteAsync(null);
        Assert.Contains("40", vm.ErrorMessage);

        vm.Pronouns = "";
        vm.AddLinkCommand.Execute(null);
        vm.Links[0].Url = "not a url";
        await vm.SaveProfileCommand.ExecuteAsync(null);
        Assert.Contains("isn't a web address", vm.ErrorMessage);
        Assert.Empty(app.State.RequestsTo("PATCH", "/v1/me/profile"));
    }

    [Fact]
    public async Task Links_are_capped_at_four_and_reorderable_and_pins_at_three()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<ProfileSectionViewModel>();
        for (var i = 0; i < 6; i++) vm.AddLinkCommand.Execute(null);
        Assert.Equal(4, vm.Links.Count);
        Assert.False(vm.CanAddLink);
        for (var i = 0; i < 4; i++) vm.Links[i].Url = $"https://example.com/{i}";
        vm.MoveLinkUpCommand.Execute(vm.Links[2]);
        Assert.Equal("https://example.com/2", vm.Links[1].Url);
        vm.MoveLinkDownCommand.Execute(vm.Links[1]);
        Assert.Equal("https://example.com/2", vm.Links[2].Url);
        vm.RemoveLinkCommand.Execute(vm.Links[0]);
        Assert.True(vm.CanAddLink);

        app.Dialogs.Answer("m_01JABCDEFGHJKMNPQRSTVWXYZ0", "d_01JABCDEFGHJKMNPQRSTVWXYZ2", "l_01JABCDEFGHJKMNPQRSTVWXYZ3", "m_01JABCDEFGHJKMNPQRSTVWXYZ4");
        for (var i = 0; i < 4; i++) await vm.AddPinnedCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Pinned.Count);
        Assert.Contains("up to 3", vm.ErrorMessage);
        Assert.Equal("document", vm.Pinned[1].Type);
        vm.MovePinnedDownCommand.Execute(vm.Pinned[0]);
        Assert.Equal("document", vm.Pinned[0].Type);
    }

    [Fact]
    public async Task Handle_change_checks_availability_then_explains_the_cooldown()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<ProfileSectionViewModel>();
        Assert.True(vm.CanChangeHandle);

        vm.NewHandle = "grace";
        await TestApp.Eventually(() => vm.HandleStatus is not null);
        Assert.False(vm.HandleAvailable);
        Assert.Equal("That handle is taken.", vm.HandleStatus);

        vm.NewHandle = "ada_l";
        await TestApp.Eventually(() => vm.HandleAvailable);
        app.Dialogs.Answer(true);
        await vm.ChangeHandleCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("ada_l", vm.Handle);
        Assert.Equal("ada_l", app.Session.Me?.Handle);
        Assert.False(vm.CanChangeHandle);
        Assert.NotNull(vm.HandleChangeAvailableAt);
        Assert.InRange((vm.HandleChangeAvailableAt!.Value - DateTimeOffset.UtcNow).TotalDays, 29, 31);
        Assert.Contains("again on", vm.HandleRuleText);

        vm.NewHandle = "ada_again";
        await TestApp.Eventually(() => vm.HandleStatus is not null);
        app.Dialogs.Answer(true);
        await vm.ChangeHandleCommand.ExecuteAsync(null);
        Assert.Contains("once every 30 days", vm.ErrorMessage);
        Assert.Equal("ada_l", app.Server.Ada.Handle);
    }

    [Fact]
    public async Task Avatar_upload_and_remove()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<ProfileSectionViewModel>();

        app.Files.QueueFile("huge.png", new byte[3_000_000]);
        await vm.ChangeAvatarCommand.ExecuteAsync(null);
        Assert.Equal("Avatars can be at most 2 MB.", vm.ErrorMessage);
        app.Files.QueueFile("anim.gif", new byte[100]);
        await vm.ChangeAvatarCommand.ExecuteAsync(null);
        Assert.Equal("Use a PNG, JPEG or WebP image.", vm.ErrorMessage);

        app.Files.QueueFile("me.png", new byte[2048]);
        await vm.ChangeAvatarCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Contains("/fake-media/avatar-upl_", vm.AvatarUrl);
        Assert.Equal(vm.AvatarUrl, app.Session.Me?.AvatarUrl);
        Assert.Single(app.State.RequestsTo("POST", "/v1/me/avatar/uploads/"));
        Assert.Contains("\"content_length\":2048", app.LastRequest("POST", "/v1/me/avatar/uploads").Body);

        app.Dialogs.Answer(true);
        await vm.RemoveAvatarCommand.ExecuteAsync(null);
        Assert.Null(vm.AvatarUrl);
        Assert.Null(app.Server.Ada.AvatarUrl);
    }

    [Fact]
    public async Task Avatar_from_a_web_address_uses_the_upload_flow()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<ProfileSectionViewModel>();

        app.Dialogs.Answer(new Uri(app.Server.BaseUrl, "/fake-media/portrait.png").ToString());
        await vm.AvatarFromUrlCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.NotNull(app.Server.Ada.AvatarUrl);
        Assert.Single(app.State.RequestsTo("POST", "/v1/me/avatar/uploads/"));
    }

    [Fact]
    public async Task Header_upload_attaches_and_removes_the_header()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<ProfileSectionViewModel>();
        Assert.True(vm.ShowHeaderUpload);

        app.Files.QueueFile("header.jpg", new byte[10_000]);
        await vm.UploadHeaderCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.NotNull(vm.HeaderUrl);
        Assert.Equal(vm.HeaderUrl, app.Server.Ada.HeaderUrl);
        Assert.Contains("header_media_id", app.LastRequest("PATCH", "/v1/me/profile").Body);

        app.Dialogs.Answer(true);
        await vm.RemoveHeaderCommand.ExecuteAsync(null);
        Assert.Null(vm.HeaderUrl);
        Assert.Null(app.Server.Ada.HeaderUrl);
    }
}
