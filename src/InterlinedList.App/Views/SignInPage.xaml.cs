using InterlinedList.Presentation.Auth;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace InterlinedList.App.Views;

public abstract class SignInPageBase : ViewModelPage<SignInViewModel> { }

public sealed partial class SignInPage : SignInPageBase
{
    public SignInPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SignInViewModel.Step)) ShowStep(); };
        ShowStep();
    }

    private void ShowStep()
    {
        var step = ViewModel.Step;
        CredentialsPanel.Visibility = Show(step == SignInStep.Credentials);
        TwoFactorPanel.Visibility = Show(step == SignInStep.TwoFactor);
        SignUpPanel.Visibility = Show(step == SignInStep.SignUp);
        HandlePanel.Visibility = Show(step == SignInStep.ChooseHandle);
        ForgotPanel.Visibility = Show(step == SignInStep.ForgotPassword);
        NoAccessPanel.Visibility = Show(step == SignInStep.NoAccess);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && ViewModel.SignInCommand.CanExecute(null))
            ViewModel.SignInCommand.Execute(null);
    }
}
