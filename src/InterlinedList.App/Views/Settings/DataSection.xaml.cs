using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class DataSection : UserControl
{
    public DataSection()
    {
        ViewModel = App.Services.GetRequiredService<DataSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
        SettingsUi.BindChoice(FormatRadios, DataSectionViewModel.FormatChoices, ViewModel, nameof(DataSectionViewModel.Format),
            () => ViewModel.Format, v => ViewModel.Format = v);
        SettingsUi.BindChoice(ScopeRadios, DataSectionViewModel.ScopeChoices, ViewModel, nameof(DataSectionViewModel.Scope),
            () => ViewModel.Scope, v => ViewModel.Scope = v);
        // Markdown can't be chosen while follows or bookmarks are included.
        SettingsUi.Track(this, ViewModel, nameof(DataSectionViewModel.IsMarkdownAllowed), () =>
        {
            if (FormatRadios.ContainerFromIndex(2) is RadioButton md) md.IsEnabled = ViewModel.IsMarkdownAllowed;
        });
    }

    public DataSectionViewModel ViewModel { get; }

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void OnDownload(object sender, RoutedEventArgs e) => ViewModel.DownloadCommand.Execute(Item<ExportItem>(sender));
    private void OnGetLink(object sender, RoutedEventArgs e) => ViewModel.GetLinkCommand.Execute(Item<ExportItem>(sender));
    private void OnImport(object sender, RoutedEventArgs e) => ViewModel.ImportCommand.Execute(Item<ImportKind>(sender));
}
