using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Lists;

/// <summary>The field editor (spec §8.3): label, key, type, flags, defaults, options, validation and the visibility rule.</summary>
public sealed partial class FieldEditorPanel : UserControl
{
    public static readonly DependencyProperty FieldProperty = DependencyProperty.Register(
        nameof(Field), typeof(FieldEditorViewModel), typeof(FieldEditorPanel),
        new PropertyMetadata(null, (d, e) => ((FieldEditorPanel)d).Root.Visibility = e.NewValue is null ? Visibility.Collapsed : Visibility.Visible));

    public FieldEditorPanel()
    {
        InitializeComponent();
    }

    public FieldEditorViewModel? Field
    {
        get => (FieldEditorViewModel?)GetValue(FieldProperty);
        set => SetValue(FieldProperty, value);
    }

    private void OnRemoveOptionClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FieldOptionViewModel option) Field?.RemoveOptionCommand.Execute(option);
    }
}
