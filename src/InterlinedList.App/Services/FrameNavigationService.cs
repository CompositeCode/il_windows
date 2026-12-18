using InterlinedList.App.Views;
using InterlinedList.Presentation.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace InterlinedList.App.Services;

/// <summary>Navigates the main Frame by page key (<see cref="Pages"/>), using <see cref="PageRegistry"/>.</summary>
public sealed class FrameNavigationService : INavigationService
{
    private Frame? _frame;

    public string? Current { get; private set; }
    public object? CurrentParameter { get; private set; }
    public event EventHandler<NavigatedEventArgs>? Navigated;

    public bool CanGoBack => _frame?.CanGoBack ?? false;

    public void Attach(Frame frame)
    {
        _frame = frame;
        _frame.Navigated += (_, e) =>
        {
            Current = PageRegistry.KeyFor(e.SourcePageType);
            CurrentParameter = e.Parameter;
            if (Current is not null) Navigated?.Invoke(this, new NavigatedEventArgs(Current, e.Parameter));
        };
    }

    public void NavigateTo(string page, object? parameter = null)
    {
        if (_frame is null) return;
        var type = PageRegistry.TypeFor(page) ?? typeof(PlaceholderPage);
        if (type == typeof(PlaceholderPage)) parameter = page;
        _frame.Navigate(type, parameter, new EntranceNavigationTransitionInfo());
        if (page == Pages.SignIn) _frame.BackStack.Clear();
    }

    public void GoBack()
    {
        if (_frame?.CanGoBack == true) _frame.GoBack();
    }
}
