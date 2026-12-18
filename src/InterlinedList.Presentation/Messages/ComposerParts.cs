using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Messages;

/// <summary>One image or video being attached in the composer, with its alt text.</summary>
public sealed partial class ComposerMediaItem : ObservableObject
{
    public ComposerMediaItem(string name, string kind, string contentType, long size)
    {
        Name = name;
        Kind = kind;
        ContentType = contentType;
        Size = size;
    }

    public string Name { get; }
    public string Kind { get; }
    public string ContentType { get; }
    public long Size { get; }
    public bool IsVideo => Kind == "video";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsUploading))] private double _progress;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsReady), nameof(IsUploading), nameof(IsFailed))] private string _status = "uploading";
    [ObservableProperty] private string? _mediaId;
    [ObservableProperty] private string? _url;
    [ObservableProperty] private string _altText = "";
    [ObservableProperty] private string? _error;

    /// <summary>The alt text the server has, so posting only sends changes.</summary>
    internal string? SavedAltText { get; set; }

    public bool IsReady => Status == "ready";
    public bool IsUploading => Status is "uploading" or "processing";
    public bool IsFailed => Status is "failed" or "quarantined";
}

/// <summary>A connected account offered under Options → Cross-post to.</summary>
public sealed partial class CrossPostTargetViewModel : ObservableObject
{
    private readonly Action _changed;

    public CrossPostTargetViewModel(Integration account, bool selected, Action changed)
    {
        Account = account;
        _isSelected = selected;
        _changed = changed;
    }

    public Integration Account { get; }
    public string Id => Account.Id;
    public string Platform => Account.Platform;
    public string PlatformLabel => SyndicationStatusViewModel.PlatformName(Account.Platform);
    public string Label => $"{PlatformLabel} · {Account.Display ?? Account.Handle ?? Account.InstanceHost ?? Account.Id}";

    /// <summary>The account's stored limit (a Mastodon instance's own), else the network's default.</summary>
    public long CharLimit => Account.CharLimit ?? SyndicationStatusViewModel.DefaultCharLimit(Account.Platform);

    public bool NeedsAttention => Account.Health is "expiring_soon";

    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _changed();
}
