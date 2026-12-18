using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Presentation.Services;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Lists;

/// <summary>Someone else viewing the list, and the cell they're on.</summary>
public sealed partial class PresencePeer : ObservableObject
{
    public required string UserId { get; init; }
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string? _avatar;
    [ObservableProperty] private string? _rowId;
    [ObservableProperty] private string? _field;
    public DateTimeOffset LastSeen { get; set; }

    public string Initials => string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Initials));
}

/// <summary>
/// List presence (spec §5.4): publishes to <c>list/{id}/presence</c> — a heartbeat every 20 s,
/// focus changes throttled to one per 2 s, and <c>left: true</c> on leave — and keeps the peers
/// it hears from (dropping one after 45 s of silence; announcing itself to new peers).
/// Publishing is lossy and our own echoes are ignored.
/// </summary>
public sealed class ListPresence : IDisposable
{
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(45);

    private readonly AppSession _session;
    private readonly IDispatcher _dispatcher;
    private readonly TimeProvider _time;
    private readonly string _channel;
    private readonly string _listChannel;
    private readonly object _gate = new();
    private ITimer? _heartbeat;
    private ITimer? _trailing;
    private DateTimeOffset _lastPublish = DateTimeOffset.MinValue;
    private string? _rowId;
    private string? _field;
    private bool _stopped = true;

    public ListPresence(AppSession session, IDispatcher dispatcher, string listId, TimeProvider? time = null)
    {
        _session = session;
        _dispatcher = dispatcher;
        _time = time ?? TimeProvider.System;
        _listChannel = "list/" + listId;
        _channel = _listChannel + "/presence";
    }

    public ObservableCollection<PresencePeer> Peers { get; } = new();

    /// <summary>Raised when peers join, leave or move.</summary>
    public event EventHandler? PeersChanged;

    /// <summary>How many presence messages were handed to the socket (for diagnostics and tests).</summary>
    public int PublishCount { get; private set; }

    public string? MyUserId => _session.Me?.Id;

    public void Start()
    {
        lock (_gate)
        {
            if (!_stopped) return;
            _stopped = false;
            _heartbeat = _time.CreateTimer(_ => OnHeartbeat(), null, Heartbeat, Heartbeat);
        }
        _session.RealtimeEvent += OnRealtimeEvent;
        _ = PublishNowAsync();
    }

    /// <summary>The focused cell changed (null row = none). Throttled to one publish per 2 s; the latest focus wins.</summary>
    public void Focus(string? rowId, string? field)
    {
        lock (_gate)
        {
            if (_stopped) return;
            _rowId = rowId;
            _field = field;
            var since = _time.GetUtcNow() - _lastPublish;
            if (since >= MinInterval && _trailing is null)
            {
                _ = PublishNowAsync();
                return;
            }
            _trailing ??= _time.CreateTimer(_ =>
            {
                lock (_gate) { _trailing?.Dispose(); _trailing = null; }
                _ = PublishNowAsync();
            }, null, MinInterval - (since < TimeSpan.Zero ? TimeSpan.Zero : since > MinInterval ? MinInterval : since), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Publishes <c>left: true</c> and stops.</summary>
    public async Task LeaveAsync()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            _heartbeat?.Dispose();
            _heartbeat = null;
            _trailing?.Dispose();
            _trailing = null;
        }
        _session.RealtimeEvent -= OnRealtimeEvent;
        await PublishAsync(left: true);
        _dispatcher.Post(() => Peers.Clear());
    }

    private void OnHeartbeat()
    {
        _ = PublishNowAsync();
        var cutoff = _time.GetUtcNow() - PeerTimeout;
        _dispatcher.Post(() =>
        {
            var removed = false;
            foreach (var stale in Peers.Where(p => p.LastSeen < cutoff).ToList()) { Peers.Remove(stale); removed = true; }
            if (removed) PeersChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private async Task PublishNowAsync()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _lastPublish = _time.GetUtcNow();
        }
        await PublishAsync(left: false);
    }

    private async Task PublishAsync(bool left)
    {
        var me = _session.Me;
        var rt = _session.Realtime;
        if (me is null || rt is null) return;
        var payload = new Dictionary<string, object?>
        {
            ["type"] = "presence",
            ["usr"] = me.Id,
            ["name"] = string.IsNullOrEmpty(me.DisplayName) ? me.Handle : me.DisplayName,
            ["avatar"] = me.AvatarUrl,
        };
        if (left) payload["left"] = true;
        else
        {
            string? row, field;
            lock (_gate) { row = _rowId; field = _field; }
            payload["row_id"] = row;
            payload["field"] = field;
        }
        try
        {
            if (await rt.PublishAsync(_channel, payload)) PublishCount++;
        }
        catch (Exception)
        {
            // Lossy by design.
        }
    }

    private void OnRealtimeEvent(object? sender, RealtimeEvent e)
    {
        if (e.Type != "presence" || e.Channel != _listChannel) return;
        var d = e.Data;
        var usr = Str(d, "usr");
        if (usr is null || usr == MyUserId) return; // own echo
        var left = d.TryGetProperty("left", out var l) && l.ValueKind == JsonValueKind.True;
        var peer = Peers.FirstOrDefault(p => p.UserId == usr);
        if (left)
        {
            if (peer is not null) Peers.Remove(peer);
            PeersChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        var isNew = peer is null;
        peer ??= new PresencePeer { UserId = usr };
        peer.Name = Str(d, "name") ?? usr;
        peer.Avatar = Str(d, "avatar");
        peer.RowId = Str(d, "row_id");
        peer.Field = Str(d, "field");
        peer.LastSeen = _time.GetUtcNow();
        if (isNew)
        {
            Peers.Add(peer);
            // Announce ourselves to the newcomer.
            Focus(_rowId, _field);
        }
        PeersChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public void Dispose()
    {
        lock (_gate)
        {
            _stopped = true;
            _heartbeat?.Dispose();
            _trailing?.Dispose();
        }
        _session.RealtimeEvent -= OnRealtimeEvent;
    }
}
