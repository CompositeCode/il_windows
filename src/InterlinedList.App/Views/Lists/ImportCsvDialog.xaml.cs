using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Lists;

/// <summary>Import CSV into this list: the column-mapping step (spec §8.4).</summary>
public sealed partial class ImportCsvDialog : ContentDialog
{
    public ImportCsvDialog(ImportCsvViewModel import)
    {
        Import = import;
        InitializeComponent();
    }

    public ImportCsvViewModel Import { get; }

    private void OnMappingLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ComboBox box || box.DataContext is not ColumnMappingViewModel mapping || box.Items.Count > 0) return;
        foreach (var choice in Import.FieldChoices) box.Items.Add(choice);
        box.SelectedItem = Import.FieldChoices.FirstOrDefault(c => c.Id == mapping.FieldKey) ?? Import.FieldChoices[0];
    }

    private void OnMappingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: ColumnMappingViewModel mapping, SelectedItem: Choice choice }) mapping.FieldKey = choice.Id;
    }

    private async void OnImportClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try { args.Cancel = !await Import.ImportAsync(); }
        finally { deferral.Complete(); }
    }
}
