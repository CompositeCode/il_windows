using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Lists;

/// <summary>
/// Resolve edit conflict (spec §8.4): Keep mine / Take theirs / Merge per field. Primary saves the
/// choices; Secondary takes theirs for every conflicting field (my other changes are still saved);
/// Close discards my change. The page resolves through the view model.
/// </summary>
public sealed partial class ConflictDialog : ContentDialog
{
    public ConflictDialog(RowConflictViewModel conflict)
    {
        Conflict = conflict;
        InitializeComponent();
    }

    public RowConflictViewModel Conflict { get; }

    private void OnTakeAllTheirs(ContentDialog sender, ContentDialogButtonClickEventArgs args) =>
        Conflict.ChooseAll(ConflictChoice.TakeTheirs);
}
