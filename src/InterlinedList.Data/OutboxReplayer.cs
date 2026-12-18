using System.Net;
using InterlinedList.Core.Errors;

namespace InterlinedList.Data;

/// <summary>Why a replay pass ended.</summary>
public enum OutboxReplayStop
{
    /// <summary>Everything queued was sent.</summary>
    Empty,
    /// <summary>Offline or a transient server error; try again on the next reconnect.</summary>
    Transient,
    /// <summary>The head operation was refused (conflict, validation…) and waits for the person.</summary>
    Blocked,
    /// <summary>The session ended or access lapsed; nothing more can be sent as this account.</summary>
    SessionEnded,
    /// <summary>Another pass was already running.</summary>
    AlreadyRunning,
}

public sealed record OutboxReplayResult(int Sent, OutboxReplayStop Stop, OutboxOperation? StoppedAt, Exception? Error);

/// <summary>An operation the server refused during a replay.</summary>
public sealed class OutboxFailedEventArgs(OutboxOperation operation, string error) : EventArgs
{
    public OutboxOperation Operation { get; } = operation;
    public string Error { get; } = error;
}

/// <summary>
/// Replays the <see cref="Outbox"/> in order on reconnect. Sends one operation at a time through
/// <c>send</c> (wire it to <c>ApiClient.SendAsync</c> with the operation's
/// <c>Idempotency-Key</c> and <c>If-Match</c>). Stops at the first transient error so order is
/// kept; a refused operation is marked failed and blocks the queue until it's retried or
/// discarded. Document content writes are never replayed (spec §5.6).
/// </summary>
public sealed class OutboxReplayer
{
    private readonly Outbox _outbox;
    private readonly Func<OutboxOperation, CancellationToken, Task> _send;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OutboxReplayer(Outbox outbox, Func<OutboxOperation, CancellationToken, Task> send)
    {
        _outbox = outbox;
        _send = send;
    }

    /// <summary>
    /// After this many transient server failures (5xx, 429) an operation is marked failed so it
    /// can't block the queue forever. Network errors don't count: being offline isn't the operation's fault.
    /// </summary>
    public int MaxServerAttempts { get; init; } = 8;

    public event EventHandler<OutboxOperation>? Sent;

    public event EventHandler<OutboxFailedEventArgs>? Failed;

    public bool IsRunning => _gate.CurrentCount == 0;

    public async Task<OutboxReplayResult> ReplayAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
            return new OutboxReplayResult(0, OutboxReplayStop.AlreadyRunning, null, null);
        try
        {
            var sent = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var op = await _outbox.PeekAsync(ct).ConfigureAwait(false);
                if (op is null) return new OutboxReplayResult(sent, OutboxReplayStop.Empty, null, null);
                if (op.Status == OutboxStatus.Failed)
                    return new OutboxReplayResult(sent, OutboxReplayStop.Blocked, op, null);

                if (Outbox.IsDocumentContentWrite(op.Method, op.Path))
                {
                    const string reason = "Document content isn't replayed; reopen the document to merge offline edits.";
                    await _outbox.MarkFailedAsync(op.Id, reason, CancellationToken.None).ConfigureAwait(false);
                    Failed?.Invoke(this, new OutboxFailedEventArgs(op, reason));
                    return new OutboxReplayResult(sent, OutboxReplayStop.Blocked, op, null);
                }

                try
                {
                    await _send(op, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (ApiException e)
                {
                    switch (Classify(e))
                    {
                        case Outcome.SessionEnded:
                            return new OutboxReplayResult(sent, OutboxReplayStop.SessionEnded, op, e);
                        case Outcome.Transient:
                            var counts = e.Code != ErrorCodes.Network;
                            if (counts && op.Attempts + 1 >= MaxServerAttempts)
                            {
                                await _outbox.MarkFailedAsync(op.Id, e.Message, CancellationToken.None).ConfigureAwait(false);
                                Failed?.Invoke(this, new OutboxFailedEventArgs(op, e.Message));
                                return new OutboxReplayResult(sent, OutboxReplayStop.Blocked, op, e);
                            }
                            await _outbox.RecordAttemptAsync(op.Id, e.Message, CancellationToken.None).ConfigureAwait(false);
                            return new OutboxReplayResult(sent, OutboxReplayStop.Transient, op, e);
                        default:
                            await _outbox.MarkFailedAsync(op.Id, e.Message, CancellationToken.None).ConfigureAwait(false);
                            Failed?.Invoke(this, new OutboxFailedEventArgs(op, e.Message));
                            return new OutboxReplayResult(sent, OutboxReplayStop.Blocked, op, e);
                    }
                }
                catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
                {
                    await _outbox.RecordAttemptAsync(op.Id, e.Message, CancellationToken.None).ConfigureAwait(false);
                    return new OutboxReplayResult(sent, OutboxReplayStop.Transient, op, e);
                }

                await _outbox.MarkDoneAsync(op.Id, CancellationToken.None).ConfigureAwait(false);
                sent++;
                Sent?.Invoke(this, op);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private enum Outcome { Transient, Refused, SessionEnded }

    private static Outcome Classify(ApiException e)
    {
        if (e.Code is ErrorCodes.Unauthenticated or ErrorCodes.SubscriptionRequired or ErrorCodes.PlatformSessionRequired ||
            e.Status == HttpStatusCode.Unauthorized)
            return Outcome.SessionEnded;
        if (e.Code is ErrorCodes.Network or ErrorCodes.RateLimited or ErrorCodes.IdempotencyInProgress)
            return Outcome.Transient;
        var status = (int)e.Status;
        if (status == 0 || status == 408 || status == 429 || status >= 500) return Outcome.Transient;
        return Outcome.Refused;
    }
}
