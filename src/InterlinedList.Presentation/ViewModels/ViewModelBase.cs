using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Core.Errors;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.ViewModels;

/// <summary>Busy and error state, and a helper that turns API failures into messages.</summary>
public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Every API error a view model shows; the app logs these.</summary>
    public static event Action<ViewModelBase, ApiException>? ErrorObserved;

    /// <summary>The last API error, for tests and conflict handling.</summary>
    public ApiException? LastError { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    /// <summary>Runs <paramref name="work"/>, setting <see cref="IsBusy"/>; returns false on failure.</summary>
    protected async Task<bool> RunAsync(Func<Task> work, bool showBusy = true)
    {
        if (showBusy) IsBusy = true;
        ErrorMessage = null;
        LastError = null;
        try
        {
            await work();
            return true;
        }
        catch (ApiException e)
        {
            LastError = e;
            ErrorMessage = ErrorPresenter.Describe(e);
            ErrorObserved?.Invoke(this, e);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (showBusy) IsBusy = false;
        }
    }

    /// <summary>Called when a page is shown, with its navigation parameter.</summary>
    public virtual Task OnNavigatedToAsync(object? parameter) => Task.CompletedTask;

    /// <summary>Called when a page is left; release realtime tracking here.</summary>
    public virtual void OnNavigatedFrom() { }
}
