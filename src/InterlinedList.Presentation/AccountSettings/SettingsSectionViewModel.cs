using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Errors;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>
/// Base for one Settings section: loads once when shown, shows an inline "Saved" indicator, and
/// turns <c>401 platform_session_required</c> into a "sign in again" prompt while the rest of the
/// app keeps working (spec §5.2, §10.2).
/// </summary>
public abstract partial class SettingsSectionViewModel(INavigationService navigation) : ViewModelBase
{
    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private string? _savedText;
    [ObservableProperty] private bool _needsSignInAgain;

    /// <summary>Loads the section's data the first time it is shown (or again with <paramref name="force"/>).</summary>
    public async Task LoadAsync(bool force = false)
    {
        if (IsLoaded && !force) return;
        if (await SectionRunAsync(LoadCoreAsync)) IsLoaded = true;
    }

    protected abstract Task LoadCoreAsync();

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync(force: true);

    /// <summary>Asks the person to sign in again; the sign-in page replaces this account's tokens.</summary>
    [RelayCommand]
    private void SignInAgain()
    {
        NeedsSignInAgain = false;
        navigation.NavigateTo(Pages.SignIn);
    }

    /// <summary><see cref="ViewModelBase.RunAsync"/>, plus the platform-session check.</summary>
    protected async Task<bool> SectionRunAsync(Func<Task> work, bool showBusy = true)
    {
        var ok = await RunAsync(work, showBusy);
        if (!ok && LastError is { } e && e.Is(ErrorCodes.PlatformSessionRequired))
        {
            NeedsSignInAgain = true;
            ErrorMessage = "Your sign-in for account changes has ended. Sign in again to change these settings; the rest of the app keeps working.";
        }
        return ok;
    }

    /// <summary>Shows "Saved" after a change is stored.</summary>
    protected void MarkSaved(string text = "Saved")
    {
        SavedText = text;
    }
}
