namespace InterlinedList.Presentation.Services;

/// <summary>Logical page keys. The WinUI shell maps each to a Page type.</summary>
public static class Pages
{
    public const string SignIn = "signin";
    public const string Home = "home";
    public const string Compose = "compose";
    public const string Drafts = "drafts";
    public const string Scheduled = "scheduled";
    public const string Bookmarks = "bookmarks";
    public const string Thread = "thread";
    public const string Tag = "tag";
    public const string Documents = "documents";
    public const string DocumentEditor = "document";
    public const string Lists = "lists";
    public const string ListDetail = "list";
    public const string CreateFrom = "create-from";
    public const string Blog = "blog";
    public const string BlogPost = "blog-post";
    public const string Notifications = "notifications";
    public const string Search = "search";
    public const string Profile = "profile";
    public const string Settings = "settings";
}

public interface INavigationService
{
    string? Current { get; }
    object? CurrentParameter { get; }
    event EventHandler<NavigatedEventArgs>? Navigated;
    void NavigateTo(string page, object? parameter = null);
    bool CanGoBack { get; }
    void GoBack();
}

public sealed class NavigatedEventArgs(string page, object? parameter) : EventArgs
{
    public string Page { get; } = page;
    public object? Parameter { get; } = parameter;
}

/// <summary>Records navigation; the app subclasses nothing — its Frame-backed service implements the interface.</summary>
public sealed class NavigationRecorder : INavigationService
{
    private readonly Stack<(string Page, object? Parameter)> _back = new();

    public string? Current { get; private set; }
    public object? CurrentParameter { get; private set; }
    public event EventHandler<NavigatedEventArgs>? Navigated;
    public bool CanGoBack => _back.Count > 0;

    public void NavigateTo(string page, object? parameter = null)
    {
        if (Current is not null) _back.Push((Current, CurrentParameter));
        Current = page;
        CurrentParameter = parameter;
        Navigated?.Invoke(this, new NavigatedEventArgs(page, parameter));
    }

    public void GoBack()
    {
        if (_back.Count == 0) return;
        var (page, parameter) = _back.Pop();
        Current = page;
        CurrentParameter = parameter;
        Navigated?.Invoke(this, new NavigatedEventArgs(page, parameter));
    }
}
