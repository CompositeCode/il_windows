using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class AppSection : UserControl
{
    public AppSection()
    {
        ViewModel = App.Services.GetRequiredService<AppSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
    }

    public AppSectionViewModel ViewModel { get; }
}
