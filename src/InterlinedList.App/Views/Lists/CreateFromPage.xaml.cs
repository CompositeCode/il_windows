using InterlinedList.Presentation.CreateFrom;
using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace InterlinedList.App.Views.Lists;

public abstract class CreateFromPageBase : ViewModelPage<CreateFromViewModel> { }

/// <summary>Create from… (spec §9): choose a result, preview, edit, create.</summary>
public sealed partial class CreateFromPage : CreateFromPageBase
{
    public CreateFromPage()
    {
        InitializeComponent();
        foreach (var t in CreateFromViewModel.Targets) TargetChoices.Items.Add(t);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        TargetChoices.SelectedItem = CreateFromViewModel.Targets.FirstOrDefault(t => t.Id == ViewModel.Target);
    }

    private void OnTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TargetChoices.SelectedItem is Choice { Id: { } id }) ViewModel.Target = id;
    }

    private void OnTypeBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox { DataContext: PreviewFieldViewModel field } box)
            box.SelectedItem = FieldEditorViewModel.TypeChoiceItems.FirstOrDefault(c => c.Id == field.Type);
    }

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: PreviewFieldViewModel field, SelectedItem: Choice { Id: { } type } } && field.Type != type)
            field.Type = type;
    }

    private void OnRemoveColumnClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PreviewFieldViewModel field) ViewModel.RemoveField(field);
    }
}
