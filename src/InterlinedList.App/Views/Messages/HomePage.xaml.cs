using InterlinedList.App.Services;
using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace InterlinedList.App.Views.Messages;

public abstract class HomePageBase : ViewModelPage<TimelineViewModel> { }

/// <summary>Home (spec §6.1): timeline tabs, inline composer and the new-messages pill.</summary>
public sealed partial class HomePage : HomePageBase
{
    private bool _syncingTab;

    public HomePage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TimelineViewModel.SelectedTab)) DispatcherQueue.TryEnqueue(SyncTab);
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SyncTab();
    }

    private void SyncTab()
    {
        _syncingTab = true;
        Tabs.SelectedItem = Tabs.Items.FirstOrDefault(i => (string)i.Tag == ViewModel.SelectedTab);
        _syncingTab = false;
    }

    private void OnTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncingTab || sender.SelectedItem?.Tag is not string tab) return;
        ViewModel.SelectTabCommand.Execute(tab);
    }

    private void OnRefreshAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ViewModel.RefreshCommand.Execute(null);
        args.Handled = true;
    }

    private void OnNextTabAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ViewModel.NextTabCommand.Execute(null);
        args.Handled = true;
    }

    private async void OnFailuresClick(object sender, RoutedEventArgs e)
    {
        var failures = App.Services.GetRequiredService<CrossPostFailuresViewModel>();
        var dialog = new CrossPostFailuresDialog(failures);
        if (App.Services.GetRequiredService<IDialogService>() is DialogService dialogs)
        {
            var shown = dialogs.ShowAsync(dialog);
            await failures.LoadCommand.ExecuteAsync(null);
            await shown;
        }
    }
}
