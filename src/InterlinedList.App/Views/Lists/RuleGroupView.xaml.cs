using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Lists;

/// <summary>
/// The rule-group builder (spec §11 RuleGroupBuilder): all/any, rules and nested groups up to
/// 8 levels. Used by field visibility rules and view filters.
/// </summary>
public sealed partial class RuleGroupView : UserControl
{
    public static readonly DependencyProperty GroupProperty = DependencyProperty.Register(
        nameof(Group), typeof(RuleGroupItemViewModel), typeof(RuleGroupView), new PropertyMetadata(null, (d, _) => ((RuleGroupView)d).Bind()));

    public RuleGroupView()
    {
        InitializeComponent();
    }

    public RuleGroupItemViewModel? Group
    {
        get => (RuleGroupItemViewModel?)GetValue(GroupProperty);
        set => SetValue(GroupProperty, value);
    }

    private void Bind()
    {
        var group = Group;
        ItemsHost.ItemsSource = group?.Items;
        if (group is null) return;
        MatchBox.SelectedIndex = group.MatchIndex;
        AddGroupButton.IsEnabled = group.CanAddGroup;
        RemoveGroupButton.Visibility = group.Parent is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnMatchChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Group is { } g && MatchBox.SelectedIndex >= 0) g.MatchIndex = MatchBox.SelectedIndex;
    }

    private void OnAddRuleClick(object sender, RoutedEventArgs e) => Group?.AddConditionCommand.Execute(null);

    private void OnAddGroupClick(object sender, RoutedEventArgs e)
    {
        if (Group is { CanAddGroup: true } g) g.AddGroupCommand.Execute(null);
    }

    private void OnRemoveGroupClick(object sender, RoutedEventArgs e) => Group?.RemoveCommand.Execute(null);
}
