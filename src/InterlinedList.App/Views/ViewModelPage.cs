using InterlinedList.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace InterlinedList.App.Views;

/// <summary>
/// Base for pages bound to a view model from DI. Subclasses call InitializeComponent and bind
/// with <c>x:Bind ViewModel.…</c>. Navigation parameters go to <see cref="ViewModelBase.OnNavigatedToAsync"/>.
/// </summary>
public abstract class ViewModelPage<TViewModel> : Page where TViewModel : ViewModelBase
{
    protected ViewModelPage()
    {
        ViewModel = App.Services.GetRequiredService<TViewModel>();
    }

    public TViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.OnNavigatedToAsync(e.Parameter);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.OnNavigatedFrom();
    }
}
