using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Messages;

/// <summary>A failed remote delete of one copy, with Retry.</summary>
public sealed record FailedDeleteView(string MessageId, string Excerpt, FailedDeleteFailuresItem Failure)
{
    public string Label => $"{SyndicationStatusViewModel.PlatformName(Failure.Platform)}" +
                           (Failure.Handle is null ? "" : $" (@{Failure.Handle})") +
                           (Failure.ErrorDetail is null ? "" : $": {Failure.ErrorDetail}");
}

/// <summary>
/// "Recent cross-post failures" (spec §6.7) and failed remote deletes (spec §6.4), each with Retry.
/// </summary>
public sealed partial class CrossPostFailuresViewModel(MessageServices services) : ViewModelBase
{
    [ObservableProperty] private int _days = 7;
    [ObservableProperty] private long _failureCount;

    public ObservableCollection<SyndicationFailuresDataItem> Failures { get; } = new();
    public ObservableCollection<FailedDeleteView> FailedDeletes { get; } = new();

    public override Task OnNavigatedToAsync(object? parameter) => LoadAsync();

    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        var failures = services.Messages.GetSyndicationFailuresAsync(Days);
        var deletes = services.Messages.GetFailedDeletesAsync();
        await Task.WhenAll(failures, deletes);
        FailureCount = failures.Result.Count;
        Failures.Clear();
        foreach (var f in failures.Result.Data) Failures.Add(f);
        FailedDeletes.Clear();
        foreach (var d in deletes.Result)
            foreach (var f in d.Failures) FailedDeletes.Add(new FailedDeleteView(d.MessageId, d.Excerpt, f));
    });

    [RelayCommand]
    private Task RetryFailureAsync(SyndicationFailuresDataItem failure) => RunAsync(async () =>
    {
        await services.Messages.RetrySyndicationAsync(failure.MessageId, failure.JobId);
        Failures.Remove(failure);
        FailureCount = Math.Max(0, FailureCount - 1);
        StatusMessage = "Retrying…";
    });

    [RelayCommand]
    private Task RetryDeleteAsync(FailedDeleteView item) => RunAsync(async () =>
    {
        await services.Messages.RetrySyndicationAsync(item.MessageId, item.Failure.JobId);
        FailedDeletes.Remove(item);
        StatusMessage = "Retrying the delete…";
    });

    [RelayCommand]
    private Task DismissFailureAsync(SyndicationFailuresDataItem failure) => RunAsync(async () =>
    {
        await services.Messages.DismissSyndicationAsync(failure.MessageId, failure.JobId);
        Failures.Remove(failure);
        FailureCount = Math.Max(0, FailureCount - 1);
    });
}
