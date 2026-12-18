using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class SubscriptionSection : UserControl
{
    public SubscriptionSection()
    {
        ViewModel = App.Services.GetRequiredService<SubscriptionSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
    }

    public SubscriptionSectionViewModel ViewModel { get; }
}
