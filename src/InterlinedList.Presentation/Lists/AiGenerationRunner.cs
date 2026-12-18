using System.Text.Json;
using InterlinedList.Api.Clients;
using InterlinedList.Presentation.Services;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Lists;

/// <summary>The end of an AI generation: the output, or why it failed.</summary>
public sealed record AiRunResult(string GenerationId, JsonElement? Output, string? ErrorCode, string? ErrorMessage, bool ViaPolling)
{
    public bool Succeeded => Output is not null;
}

/// <summary>
/// Runs an AI preview: streams <c>ai.delta</c> while the realtime socket is up and finishes on
/// <c>ai.done</c>/<c>ai.error</c>; when the socket is down, or <c>ai.done</c> doesn't arrive in
/// time, it polls <c>GET /v1/ai/generations/{id}</c> for the same result.
/// </summary>
public sealed class AiGenerationRunner(AiClient ai, AppSession session)
{
    /// <summary>How often to poll while realtime is unavailable.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>With realtime up, how long to wait for an event before polling too.</summary>
    public TimeSpan EventGrace { get; set; } = TimeSpan.FromSeconds(8);

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Starts the generation with <paramref name="start"/> and waits for its result.</summary>
    public async Task<AiRunResult> RunAsync(Func<CancellationToken, Task<Core.Models.AiGenerationStarted>> start,
        Action<string>? onDelta, CancellationToken ct = default)
    {
        var gate = new object();
        var events = new List<RealtimeEvent>();
        var signal = new SemaphoreSlim(0);
        void Handler(object? sender, RealtimeEvent e)
        {
            if (!e.Type.StartsWith("ai.", StringComparison.Ordinal)) return;
            lock (gate) events.Add(e);
            signal.Release();
        }

        // Listen before starting so no event is missed.
        session.RealtimeEvent += Handler;
        try
        {
            var started = await start(ct);
            var id = started.GenerationId;
            var deltas = new SortedDictionary<long, string>();
            var nextSeq = 0L;
            var deadline = DateTimeOffset.UtcNow + Timeout;
            var lastEvent = DateTimeOffset.UtcNow;
            var nextPoll = session.RealtimeState == RealtimeState.Connected ? DateTimeOffset.UtcNow + EventGrace : DateTimeOffset.UtcNow;

            while (true)
            {
                List<RealtimeEvent> batch;
                lock (gate) { batch = events.ToList(); events.Clear(); }
                foreach (var e in batch)
                {
                    if (GenerationOf(e) != id) continue;
                    lastEvent = DateTimeOffset.UtcNow;
                    switch (e.Type)
                    {
                        case "ai.delta":
                            var seq = e.Data.TryGetProperty("seq", out var s) && s.TryGetInt64(out var n) ? n : nextSeq;
                            deltas[seq] = e.Data.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                            while (deltas.Remove(nextSeq, out var text))
                            {
                                onDelta?.Invoke(text);
                                nextSeq++;
                            }
                            break;
                        case "ai.done":
                            // Flush any out-of-order deltas, then finish.
                            foreach (var rest in deltas.Values) onDelta?.Invoke(rest);
                            return new AiRunResult(id, e.Data.TryGetProperty("output", out var o) ? o.Clone() : null, null, null, false);
                        case "ai.error":
                            return new AiRunResult(id, null,
                                e.Data.TryGetProperty("code", out var c) ? c.GetString() : "ai_failed",
                                e.Data.TryGetProperty("message", out var m) ? m.GetString() : null, false);
                    }
                }

                var now = DateTimeOffset.UtcNow;
                if (now > deadline) return new AiRunResult(id, null, "timeout", "The suggestion took too long. Try again.", false);

                var connected = session.RealtimeState == RealtimeState.Connected;
                if (!connected || now >= nextPoll)
                {
                    var generation = await ai.GetGenerationAsync(id, ct);
                    switch (generation.Status)
                    {
                        case "done":
                        case "applying":
                        case "applied":
                            if (generation.Output is { } output)
                            {
                                if (nextSeq == 0) onDelta?.Invoke(output.ValueKind == JsonValueKind.String ? output.GetString()! : output.GetRawText());
                                return new AiRunResult(id, output, null, null, true);
                            }
                            break;
                        case "failed":
                            return new AiRunResult(id, null, generation.Error?.Code ?? "ai_failed", generation.Error?.Message, true);
                    }
                    nextPoll = now + (connected && now - lastEvent < EventGrace ? EventGrace : PollInterval);
                }

                var wait = connected ? Min(nextPoll - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(1)) : PollInterval;
                await signal.WaitAsync(wait < TimeSpan.Zero ? TimeSpan.Zero : wait, ct);
            }
        }
        finally
        {
            session.RealtimeEvent -= Handler;
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static string? GenerationOf(RealtimeEvent e) =>
        e.Data.ValueKind == JsonValueKind.Object && e.Data.TryGetProperty("generation_id", out var g) ? g.GetString() : null;
}
