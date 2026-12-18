using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using InterlinedList.FakeServer;

namespace InterlinedList.UiTests;

/// <summary>
/// The installed or published InterlinedList.exe, started in test mode against a fake API
/// (an in-process <see cref="FakeServerHost"/>, or <c>IL_API_BASE_URL</c> when it's set).
/// </summary>
public sealed class AppUnderTest : IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    public const string WindowTitle = "InterlinedList";

    private readonly FakeServerHost? _server;

    private AppUnderTest(Application app, UIA3Automation automation, Window window, FakeServerHost? server, Uri apiBaseUrl)
    {
        App = app;
        Automation = automation;
        Window = window;
        _server = server;
        ApiBaseUrl = apiBaseUrl;
    }

    public Application App { get; }
    public UIA3Automation Automation { get; }
    public Window Window { get; }
    public Uri ApiBaseUrl { get; }

    /// <summary>
    /// The app to test: <c>IL_APP_EXE</c>, else the CI publish folder, else the Release publish
    /// folders of src/InterlinedList.App. Null when none exists.
    /// </summary>
    public static string? FindExe()
    {
        if (Environment.GetEnvironmentVariable("IL_APP_EXE") is { Length: > 0 } configured)
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;

        var root = RepoRoot();
        if (root is null) return null;
        string[] candidates =
        [
            Path.Combine(root, "artifacts", "app-x64", "InterlinedList.exe"),
            Path.Combine(root, "src", "InterlinedList.App", "bin", "x64", "Release", "net10.0-windows10.0.26100.0", "win-x64", "publish", "InterlinedList.exe"),
            Path.Combine(root, "src", "InterlinedList.App", "bin", "Release", "net10.0-windows10.0.26100.0", "win-x64", "publish", "InterlinedList.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Skips the calling test when it can't run here.</summary>
    public static string RequireExe()
    {
        Assert.SkipUnless(System.OperatingSystem.IsWindows(), "UI tests need Windows.");
        var exe = FindExe();
        Assert.SkipWhen(exe is null, "InterlinedList.exe wasn't found. Publish the app or set IL_APP_EXE.");
        return exe!;
    }

    public static async Task<AppUnderTest> LaunchAsync()
    {
        var exe = RequireExe();

        FakeServerHost? server = null;
        Uri baseUrl;
        if (Environment.GetEnvironmentVariable("IL_API_BASE_URL") is { Length: > 0 } external)
        {
            baseUrl = new Uri(external);
        }
        else
        {
            server = await FakeServerHost.StartAsync();
            baseUrl = server.BaseUrl;
        }

        // The app is single-instance: a leftover copy would swallow this launch.
        KillRunning(exe);

        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        start.Environment["IL_TEST_MODE"] = "1";
        start.Environment["IL_API_BASE_URL"] = baseUrl.ToString();

        var app = Application.Launch(start);
        var automation = new UIA3Automation();
        try
        {
            var window = Retry.WhileNull(() => FindWindow(app, automation), Timeout, TimeSpan.FromMilliseconds(500),
                throwOnTimeout: true, ignoreException: true, timeoutMessage: $"The \"{WindowTitle}\" window didn't appear.").Result!;
            return new AppUnderTest(app, automation, window, server, baseUrl);
        }
        catch
        {
            automation.Dispose();
            if (!app.HasExited) app.Kill();
            app.Dispose();
            if (server is not null) await server.DisposeAsync();
            throw;
        }
    }

    private static Window? FindWindow(Application app, UIA3Automation automation)
    {
        if (app.HasExited) throw new InvalidOperationException($"InterlinedList exited early (code {app.ExitCode}).");
        var main = app.GetMainWindow(automation, TimeSpan.FromSeconds(1));
        if (main is not null && main.Title == WindowTitle) return main;
        return automation.GetDesktop()
            .FindAllChildren(cf => cf.ByProcessId(app.ProcessId))
            .Select(e => e.AsWindow())
            .FirstOrDefault(w => w.Title == WindowTitle);
    }

    // ── Finding and driving elements ──

    public AutomationElement? Find(string automationId) =>
        Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));

    public AutomationElement WaitFor(string automationId, TimeSpan? timeout = null) =>
        Retry.WhileNull(() => Find(automationId), timeout ?? Timeout, TimeSpan.FromMilliseconds(250),
            throwOnTimeout: true, ignoreException: true, timeoutMessage: $"No element with AutomationId '{automationId}'.").Result!;

    public void WaitUntilGone(string automationId, TimeSpan? timeout = null)
    {
        var gone = Retry.WhileFalse(() => Find(automationId) is not { IsOffscreen: false }, timeout ?? Timeout, TimeSpan.FromMilliseconds(250),
            throwOnTimeout: false, ignoreException: true).Result;
        if (!gone) throw new TimeoutException($"'{automationId}' is still on screen. Visible text: {VisibleText()}");
    }

    /// <summary>Every visible text on the window, for failure messages (shows error banners).</summary>
    public string VisibleText()
    {
        try
        {
            return string.Join(" | ", Window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text))
                .Where(e => !e.IsOffscreen)
                .Select(e => e.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Take(40));
        }
        catch (Exception e)
        {
            return "(couldn't read: " + e.Message + ")";
        }
    }

    public void WaitUntil(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        var ok = Retry.WhileFalse(condition, timeout ?? Timeout, TimeSpan.FromMilliseconds(250),
            throwOnTimeout: false, ignoreException: true).Result;
        if (!ok) throw new TimeoutException($"Timed out waiting for {what}. Visible text: {VisibleText()}");
    }

    /// <summary>Sets a text box through the Value pattern, or types when the control doesn't offer one (PasswordBox).</summary>
    public void EnterText(string automationId, string text)
    {
        var element = WaitFor(automationId);
        if (element.Patterns.Value.TryGetPattern(out var value) && !value.IsReadOnly.Value && !element.Properties.IsPassword.ValueOrDefault)
        {
            value.SetValue(text);
            return;
        }
        element.Focus();
        Keyboard.Type(text);
    }

    /// <summary>Invokes a button or navigation item the way a person would.</summary>
    public void Activate(string automationId)
    {
        var element = WaitFor(automationId);
        if (element.Patterns.Invoke.TryGetPattern(out var invoke)) invoke.Invoke();
        else if (element.Patterns.SelectionItem.TryGetPattern(out var select)) select.Select();
        else element.Click();
    }

    /// <summary>True when the element is the selected item (navigation items), or present when it can't be selected.</summary>
    public bool IsSelected(string automationId)
    {
        var element = Find(automationId);
        if (element is null) return false;
        return !element.Patterns.SelectionItem.TryGetPattern(out var item) || item.IsSelected.Value;
    }

    // ── Flows ──

    public void SignIn(string email = "ada@example.com", string password = FakeServerHost.AdaPassword)
    {
        EnterText("Email", email);
        EnterText("Password", password);
        Activate("SignIn");
    }

    public void Navigate(string page)
    {
        var id = "Nav_" + page;
        Activate(id);
        WaitUntil(() => IsSelected(id), $"{page} to be selected");
    }

    /// <summary>Closes the window like a person would and waits for the process to end.</summary>
    public void Close()
    {
        if (App.HasExited) return;
        Window.Close();
        WaitUntil(() => App.HasExited, "InterlinedList to exit", TimeSpan.FromSeconds(20));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!App.HasExited) App.Close(killIfCloseFails: true);
        }
        catch (Exception)
        {
            if (!App.HasExited) App.Kill();
        }
        App.Dispose();
        Automation.Dispose();
        if (_server is not null) await _server.DisposeAsync();
    }

    private static void KillRunning(string exe)
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(10_000);
                }
            }
            catch (Exception) { }
            finally { p.Dispose(); }
        }
    }

    private static string? RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "InterlinedList.Windows.slnx"))) return dir.FullName;
        return null;
    }
}
