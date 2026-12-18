namespace InterlinedList.Presentation.AccountSettings;

/// <summary>
/// Runs a save after input settles (Settings saves on commit, debounced — spec §10). Each
/// <see cref="Trigger"/> restarts the delay; <see cref="FlushAsync"/> saves now and waits.
/// </summary>
public sealed class Debouncer(Func<Task> action, TimeSpan delay)
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _running = new(1, 1);
    private CancellationTokenSource? _pending;
    private Task _last = Task.CompletedTask;

    public TimeSpan Delay { get; set; } = delay;

    public bool IsPending
    {
        get { lock (_gate) return _pending is not null; }
    }

    public void Trigger()
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            _pending?.Cancel();
            _pending = cts = new CancellationTokenSource();
        }
        _last = WaitThenRunAsync(cts);
    }

    /// <summary>Runs any pending save at once and waits for it (and any save in progress).</summary>
    public async Task FlushAsync()
    {
        CancellationTokenSource? pending;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
        }
        if (pending is not null)
        {
            pending.Cancel();
            await RunAsync();
        }
        else
        {
            await _last;
            await _running.WaitAsync();
            _running.Release();
        }
    }

    private async Task WaitThenRunAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(Delay, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        lock (_gate)
        {
            if (_pending != cts) return;
            _pending = null;
        }
        await RunAsync();
    }

    private async Task RunAsync()
    {
        await _running.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            _running.Release();
        }
    }
}
