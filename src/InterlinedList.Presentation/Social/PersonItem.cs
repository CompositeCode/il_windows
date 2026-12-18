using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Social;

/// <summary>A person in a list (search, who to follow, followers, requests) with their follow state.</summary>
public sealed partial class PersonItem : ObservableObject
{
    public PersonItem(string id, string handle, string displayName, string? avatarUrl, string? bio, bool isPrivate,
        string following, bool followedBy, long followers = 0)
    {
        Id = id;
        Handle = handle;
        DisplayName = displayName;
        AvatarUrl = avatarUrl;
        Bio = bio;
        IsPrivate = isPrivate;
        _following = following;
        FollowedBy = followedBy;
        Followers = followers;
    }

    public static PersonItem From(Profile p) => new(p.Id, p.Handle, p.DisplayName, p.AvatarUrl, p.Bio, p.IsPrivate,
        p.Viewer?.Following ?? "none", p.Viewer?.FollowedBy ?? false, p.Counts.Followers);

    public static PersonItem From(GraphEntry p) => new(p.Id, p.Handle, p.DisplayName, p.AvatarUrl, p.Bio, p.IsPrivate,
        p.Viewer?.Following ?? "none", p.Viewer?.FollowedBy ?? false, p.Counts.Followers);

    public string Id { get; }
    public string Handle { get; }
    public string DisplayName { get; }
    public string? AvatarUrl { get; }
    public string? Bio { get; }
    public bool IsPrivate { get; }
    public bool FollowedBy { get; }
    public long Followers { get; }
    public string HandleText => "@" + Handle;
    public string Initials => DisplayName.Length > 0 ? DisplayName[..1].ToUpperInvariant() : Handle[..1].ToUpperInvariant();

    /// <summary><c>none</c>, <c>pending</c> or <c>accepted</c>.</summary>
    [ObservableProperty] private string _following;

    public string FollowLabel => SocialText.FollowLabel(Following, IsPrivate);
    public bool IsFollowing => Following == "accepted";

    partial void OnFollowingChanged(string value)
    {
        OnPropertyChanged(nameof(FollowLabel));
        OnPropertyChanged(nameof(IsFollowing));
    }
}
