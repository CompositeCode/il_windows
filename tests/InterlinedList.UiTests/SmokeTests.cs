namespace InterlinedList.UiTests;

/// <summary>UI smoke tests against the real app (spec §16.2). They run one at a time: the app is single-instance.</summary>
[Collection(nameof(AppCollection))]
public sealed class SmokeTests
{
    [Fact]
    public async Task Starts_on_the_sign_in_page_and_closes_cleanly()
    {
        await using var app = await AppUnderTest.LaunchAsync();

        Assert.Equal(AppUnderTest.WindowTitle, app.Window.Title);
        app.WaitFor("Email");
        app.WaitFor("Password");
        app.WaitFor("SignIn");

        app.Close();
        Assert.True(app.App.HasExited);
    }

    [Fact]
    public async Task Wrong_password_keeps_you_on_the_sign_in_page()
    {
        await using var app = await AppUnderTest.LaunchAsync();

        app.SignIn(password: "not the password");

        var error = app.WaitFor("SignInError");
        app.WaitUntil(() => !error.IsOffscreen, "the sign-in error to show");
        Assert.NotNull(app.Find("SignIn"));
        app.Close();
    }

    [Fact]
    public async Task Signs_in_and_reaches_home()
    {
        await using var app = await AppUnderTest.LaunchAsync();

        app.SignIn();

        app.WaitUntilGone("SignIn");
        app.WaitFor("Nav_home");
        app.WaitUntil(() => app.IsSelected("Nav_home"), "Home to be selected");
        app.Close();
    }

    [Fact]
    public async Task Navigates_to_documents_lists_and_settings()
    {
        await using var app = await AppUnderTest.LaunchAsync();
        app.SignIn();
        app.WaitUntil(() => app.IsSelected("Nav_home"), "Home after sign-in");

        app.Navigate("documents");
        app.Navigate("lists");
        app.Navigate("settings");
        app.Navigate("home");

        Assert.False(app.App.HasExited);
        app.Close();
    }
}

[CollectionDefinition(nameof(AppCollection), DisableParallelization = true)]
public sealed class AppCollection;
