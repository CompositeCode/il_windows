namespace InterlinedList.Presentation.Services;

/// <summary>What to share: <c>lists</c>, <c>documents</c>, <c>list-folders</c> or <c>doc-folders</c>.</summary>
public sealed record ShareTarget(string ResourceType, string Id, string Title);

/// <summary>Opens the shared Share dialog (spec §7.9, §8.7, §11).</summary>
public interface IShareDialogService
{
    Task ShowAsync(ShareTarget target);
}
