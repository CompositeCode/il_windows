using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class PreferencesSection : UserControl
{
    public PreferencesSection()
    {
        ViewModel = App.Services.GetRequiredService<PreferencesSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
        SettingsUi.BindChoice(VisibilityRadios, PreferencesSectionViewModel.VisibilityChoices, ViewModel,
            nameof(PreferencesSectionViewModel.DefaultVisibility), () => ViewModel.DefaultVisibility, v => ViewModel.DefaultVisibility = v);
        SettingsUi.BindChoice(TimelineCombo, PreferencesSectionViewModel.TimelineChoices, ViewModel,
            nameof(PreferencesSectionViewModel.DefaultTimelineTab), () => ViewModel.DefaultTimelineTab, v => ViewModel.DefaultTimelineTab = v);
        SettingsUi.BindChoice(MotionRadios, PreferencesSectionViewModel.ReducedMotionChoices, ViewModel,
            nameof(PreferencesSectionViewModel.ReducedMotion), () => ViewModel.ReducedMotion, v => ViewModel.ReducedMotion = v);
    }

    public PreferencesSectionViewModel ViewModel { get; }
}
