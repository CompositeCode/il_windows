using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Links;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Social;

/// <summary>
/// Search (spec §13): tabs for messages, people, tags, lists and documents. Only messages page;
/// the other tabs show the best matches and "narrow your search" when more matched. With no
/// query, shows trending tags and who to follow. Navigation parameter: a query string or <see cref="AppRoute.Search"/>.
/// </summary>
public sealed partial class SearchViewModel : ViewModelBase
{
    public const int Limit = 25;

    private readonly SearchClient _search;
    private readonly UsersClient _users;
    private readonly INavigationService _navigation;
    private readonly LinkNavigator _links;
    private string? _cursor;
    private string _searchedQuery = "";

    public SearchViewModel(SearchClient search, UsersClient users, INavigationService navigation, LinkNavigator links)
    {
        _search = search;
        _users = users;
        _navigation = navigation;
        _links = links;
    }

    public IReadOnlyList<FilterOption> TypeOptions { get; } =
    [
        new("messages", "Messages"),
        new("people", "People"),
        new("tags", "Tags"),
        new("lists", "Lists"),
        new("documents", "Documents"),
    ];

    public string OperatorsHelp => SocialText.SearchOperatorsHelp;

    public ObservableCollection<Message> Messages { get; } = new();
    public ObservableCollection<PersonItem> People { get; } = new();
    public ObservableCollection<SearchTag> Tags { get; } = new();
    public ObservableCollection<List> Lists { get; } = new();
    public ObservableCollection<DocumentMeta> Documents { get; } = new();

    public ObservableCollection<TrendingTagsDataItem> Trending { get; } = new();
    public ObservableCollection<PersonItem> WhoToFollow { get; } = new();

    [ObservableProperty] private string _query = "";
    /// <summary><c>messages</c>, <c>people</c>, <c>tags</c>, <c>lists</c> or <c>documents</c>.</summary>
    [ObservableProperty] private string _selectedType = "messages";
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _showNarrowHint;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _hasSearched;

    public bool CanLoadMore => SelectedType == "messages" && _cursor is not null;

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        var q = parameter switch
        {
            AppRoute.Search s => s.Query,
            string s => s,
            _ => null,
        };
        var explore = LoadExploreAsync();
        if (!string.IsNullOrWhiteSpace(q))
        {
            Query = q;
            await SearchAsync();
        }
        await explore;
    }

    [RelayCommand]
    public Task SearchAsync()
    {
        var q = Query.Trim();
        if (q.Length == 0)
        {
            Clear();
            _searchedQuery = "";
            HasSearched = false;
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var type = SelectedType;
            var results = await _search.SearchAsync(q, type, page: new PageRequest(Limit));
            Clear();
            _searchedQuery = q;
            HasSearched = true;
            Fill(results);
        });
    }

    [RelayCommand]
    private Task LoadMoreAsync() => !CanLoadMore ? Task.CompletedTask : RunAsync(async () =>
    {
        Fill(await _search.SearchAsync(_searchedQuery, "messages", page: new PageRequest(Limit, _cursor)));
    });

    /// <summary>Trending tags and who to follow.</summary>
    [RelayCommand]
    public Task LoadExploreAsync() => RunAsync(async () =>
    {
        var trending = _search.GetTrendingTagsAsync("day", 10);
        var suggestions = _users.GetSuggestionsAsync(10);
        await Task.WhenAll(trending, suggestions);
        Trending.Clear();
        foreach (var t in trending.Result.Data) Trending.Add(t);
        WhoToFollow.Clear();
        foreach (var p in suggestions.Result.Data) WhoToFollow.Add(PersonItem.From(p));
    }, showBusy: false);

    /// <summary>Switches tab and searches it.</summary>
    [RelayCommand]
    private Task SelectTypeAsync(string type)
    {
        if (type == SelectedType && HasSearched) return Task.CompletedTask;
        SelectedType = type;
        return Query.Trim().Length > 0 ? SearchAsync() : Task.CompletedTask;
    }

    /// <summary>Follow / Request to follow / Unfollow a person in results or suggestions.</summary>
    [RelayCommand]
    private Task ToggleFollowAsync(PersonItem person) => RunAsync(async () =>
    {
        if (person.Following == "none")
            person.Following = (await _users.FollowAsync(person.Id)).Status;
        else
        {
            await _users.UnfollowAsync(person.Id);
            person.Following = "none";
        }
    }, showBusy: false);

    [RelayCommand]
    private void OpenMessage(Message message) => _navigation.NavigateTo(Pages.Thread, message.Id);

    [RelayCommand]
    private void OpenPerson(PersonItem person) => _navigation.NavigateTo(Pages.Profile, person.Handle);

    [RelayCommand]
    private void OpenTag(string tag) => _navigation.NavigateTo(Pages.Tag, tag.TrimStart('#'));

    [RelayCommand]
    private Task OpenListAsync(List list) => _links.TryOpenAsync(list.Route);

    [RelayCommand]
    private Task OpenDocumentAsync(DocumentMeta doc) => _links.TryOpenAsync(doc.Route);

    private void Fill(SearchResults results)
    {
        switch (results.Type)
        {
            case "messages": foreach (var m in results.Messages()) Messages.Add(m); break;
            case "people": foreach (var p in results.People()) People.Add(PersonItem.From(p)); break;
            case "tags": foreach (var t in results.Tags()) Tags.Add(t); break;
            case "lists": foreach (var l in results.Lists()) Lists.Add(l); break;
            case "documents": foreach (var d in results.Documents()) Documents.Add(d); break;
        }
        var isMessages = results.Type == "messages";
        _cursor = isMessages && results.PageInfo.HasMore ? results.PageInfo.NextCursor : null;
        HasMore = results.PageInfo.HasMore;
        ShowNarrowHint = !isMessages && results.PageInfo.HasMore;
        IsEmpty = Messages.Count + People.Count + Tags.Count + Lists.Count + Documents.Count == 0;
        OnPropertyChanged(nameof(CanLoadMore));
    }

    private void Clear()
    {
        Messages.Clear();
        People.Clear();
        Tags.Clear();
        Lists.Clear();
        Documents.Clear();
        _cursor = null;
        HasMore = false;
        ShowNarrowHint = false;
        IsEmpty = false;
        OnPropertyChanged(nameof(CanLoadMore));
    }
}
