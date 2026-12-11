using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hashiko.Presence;

public sealed record DesktopTarget(string InstanceId, string AgentId, string SessionId,
    int ContextGeneration, int RouteRevision)
{
    public bool Matches(DesktopMedia media) => string.Equals(InstanceId, media.InstanceId, StringComparison.OrdinalIgnoreCase)
        && AgentId == media.AgentId && SessionId == media.SessionId && ContextGeneration == media.ContextGeneration;
}
public sealed record DesktopIntent(string RequestId, string Action, DesktopTarget Target,
    DateTimeOffset ExpiresAt, string CallId = "");
public sealed record DesktopReceipt(string RequestId, string BridgeId, string Result, string ErrorCode = "", DesktopMedia? Media = null);
public sealed record DesktopMedia(string InstanceId, string AgentId, string SessionId,
    int ContextGeneration, string CallId, string Transport, string Phase, bool Active, bool Muted);
public sealed record DesktopPoll(string BridgeId, string[] Instances, DesktopMedia? Media = null);

/// <summary>Local delivery only. HASHI and Workbench retain target and call authority.</summary>
public sealed class WorkbenchBridge : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed class Lease
    {
        public required DesktopPoll Poll;
        public DateTimeOffset Until;
        public TaskCompletionSource<DesktopIntent?>? Waiting;
    }
    private sealed class Pending(DesktopIntent intent, string preferredBridge)
    {
        public readonly DesktopIntent Intent = intent;
        public readonly string PreferredBridge = preferredBridge;
        public string Bridge = "";
        public readonly TaskCompletionSource<DesktopReceipt> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    // Dispatch expires at ExpiresAt; only a bound receipt gets this transport grace.
    private static readonly TimeSpan ReceiptGrace = TimeSpan.FromSeconds(3);
    private readonly object _gate = new();
    private readonly Dictionary<string, Lease> _leases = new();
    private readonly Dictionary<string, Pending> _pending = new();
    private readonly Func<DateTimeOffset> _now;
    private bool _closed;
    public event Action? Changed;
    public WorkbenchBridge(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.UtcNow);
    private static bool Id(string? value) => value is { Length: > 0 and <= 160 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || "_.:-".Contains(c));
    private static void Validate(DesktopPoll poll)
    {
        if (!Id(poll.BridgeId) || poll.Instances == null || poll.Instances.Length > 16 || poll.Instances.Any(x => !Id(x)))
            throw new ArgumentException("desktop_poll_invalid");
        if (poll.Media is { } media && (!Id(media.InstanceId) || !Id(media.AgentId) || !Id(media.SessionId)
            || !Id(media.CallId) || !Id(media.Phase) || media.ContextGeneration < 1
            || media.Transport is not ("phone" or "call")))
            throw new ArgumentException("desktop_media_invalid");
    }
    private void Prune()
    {
        foreach (var id in _leases.Where(x => x.Value.Until <= _now()).Select(x => x.Key).ToArray())
        { _leases[id].Waiting?.TrySetResult(null); _leases.Remove(id); }
        foreach (var id in _pending.Where(x => x.Value.Intent.ExpiresAt + ReceiptGrace <= _now()).Select(x => x.Key).ToArray())
        {
            var p = _pending[id];
            p.Done.TrySetResult(new(id, p.Bridge, "failed", p.Bridge.Length == 0 ? "desktop_intent_expired" : "desktop_outcome_unknown"));
            _pending.Remove(id);
        }
    }
    private string[] Routes(string instance) => _leases.Where(x =>
        x.Value.Poll.Instances.Contains(instance, StringComparer.OrdinalIgnoreCase)).Select(x => x.Key).ToArray();
    /// <summary>F29: the last target is reusable only for the same instance; opening is local, verification is not.</summary>
    public static DesktopTarget? ReusableOpenTarget(DesktopTarget? cached, string instanceId)
        => cached != null && string.Equals(cached.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)
            ? cached : null;
    public string UniqueBridge(string instance)
    { lock (_gate) { Prune(); var routes = Routes(instance); return routes.Length == 1 ? routes[0] : ""; } }
    public IReadOnlyList<DesktopMediaSnapshot> MediaSnapshots()
    { lock (_gate) { Prune(); return _leases.Where(x => x.Value.Poll.Media != null)
        .Select(x => new DesktopMediaSnapshot(x.Key, x.Value.Poll.Media!)).ToArray(); } }
    public bool Ambiguous(string instance)
    { lock (_gate) { Prune(); return Routes(instance).Length > 1; } }
    public bool Available(string instance)
    { lock (_gate) { Prune(); return !_closed && Routes(instance).Length == 1; } }
    public (string BridgeId, DesktopMedia Media)? MediaFor(string instance)
    {
        lock (_gate)
        {
            Prune(); var routes = Routes(instance);
            if (routes.Length != 1 || _leases[routes[0]].Poll.Media is not { } media
                || !string.Equals(media.InstanceId, instance, StringComparison.OrdinalIgnoreCase)) return null;
            return (routes[0], media);
        }
    }
    private void Deliver()
    {
        foreach (var p in _pending.Values.Where(p => !p.Done.Task.IsCompleted && p.Bridge.Length == 0 && p.Intent.ExpiresAt > _now()))
        {
            var matches = p.PreferredBridge.Length > 0
                ? (_leases.ContainsKey(p.PreferredBridge) ? new[] { p.PreferredBridge } : Array.Empty<string>())
                : Routes(p.Intent.Target.InstanceId);
            if (matches.Length != 1) continue;
            var lease = _leases[matches[0]];
            if (lease.Waiting is not { } waiting) continue;
            p.Bridge = matches[0]; lease.Waiting = null; waiting.TrySetResult(p.Intent);
        }
    }
    public void Update(DesktopPoll poll)
    {
        Validate(poll);
        lock (_gate)
        {
            Prune();
            if (!_leases.TryGetValue(poll.BridgeId, out var lease)) throw new InvalidOperationException("desktop_bridge_not_registered");
            lease.Poll = poll; Deliver();
        }
        Changed?.Invoke();
    }
    public async Task<DesktopIntent?> PollAsync(DesktopPoll poll, CancellationToken ct = default)
    {
        Validate(poll);
        TaskCompletionSource<DesktopIntent?> waiting;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this); Prune();
            if (!_leases.ContainsKey(poll.BridgeId) && _leases.Count >= 8) throw new InvalidOperationException("desktop_bridge_limit");
            if (_leases.TryGetValue(poll.BridgeId, out var old) && old.Waiting != null)
                throw new InvalidOperationException("desktop_poll_already_pending");
            waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _leases[poll.BridgeId] = new() { Poll = poll, Until = _now().AddSeconds(25), Waiting = waiting };
            Deliver();
        }
        Changed?.Invoke();
        try { return await waiting.Task.WaitAsync(TimeSpan.FromSeconds(20), ct); }
        catch (TimeoutException) { return null; }
        finally
        {
            lock (_gate)
                if (_leases.TryGetValue(poll.BridgeId, out var lease) && ReferenceEquals(lease.Waiting, waiting)) lease.Waiting = null;
        }
    }
    public bool CanCancelUnclaimed(string requestId)
    { lock (_gate) { Prune(); return _pending.TryGetValue(requestId, out var p) && p.Bridge.Length == 0 && !p.Done.Task.IsCompleted; } }
    public bool CancelUnclaimed(string requestId)
    {
        lock (_gate)
        {
            Prune();
            if (!_pending.TryGetValue(requestId, out var p) || p.Bridge.Length != 0 || p.Done.Task.IsCompleted) return false;
            p.Done.TrySetResult(new(requestId, "", "failed", "desktop_intent_cancelled"));
        }
        Changed?.Invoke(); return true;
    }
    public async Task<DesktopReceipt> RequestAsync(DesktopIntent intent, CancellationToken ct = default, bool waitForBridge = false, string bridgeId = "")
    {
        var target = intent.Target;
        if (!Id(intent.RequestId) || !Id(target.InstanceId) || !Id(target.AgentId) || !Id(target.SessionId)
            || target.ContextGeneration < 1 || target.RouteRevision < 0
            || intent.Action is not ("open_workbench" or "start_phone" or "start_call" or "hangup" or "toggle_mute" or "stop_speech" or "toggle_camera")
            || intent.ExpiresAt <= _now() || intent.ExpiresAt > _now().AddSeconds(30)
            || (intent.Action is "hangup" or "toggle_mute" or "stop_speech" or "toggle_camera" && !Id(intent.CallId)))
            throw new ArgumentException("desktop_intent_invalid");
        Pending p;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this); Prune();
            if (_pending.TryGetValue(intent.RequestId, out var old))
            {
                if (old.Intent != intent || old.PreferredBridge != bridgeId) throw new InvalidOperationException("desktop_request_id_reused");
                p = old;
            }
            else
            {
                if (bridgeId.Length > 0)
                {
                    if (intent.Action is not ("hangup" or "toggle_mute" or "stop_speech" or "toggle_camera") || !_leases.TryGetValue(bridgeId, out var owner)
                        || owner.Poll.Media is not { Active: true } media || media.CallId != intent.CallId || !target.Matches(media))
                        throw new InvalidOperationException("desktop_bridge_call_changed");
                }
                else
                {
                    var matches = Routes(target.InstanceId).Length;
                    if (matches > 1 || (matches == 0 && !waitForBridge)) throw new InvalidOperationException("desktop_bridge_unavailable_or_ambiguous");
                }
                if (_pending.Count >= 64) throw new InvalidOperationException("desktop_intent_limit");
                p = new(intent, bridgeId); _pending.Add(intent.RequestId, p); Deliver();
            }
        }
        var remaining = intent.ExpiresAt + ReceiptGrace - _now();
        try { return await p.Done.Task.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, ct); }
        catch (TimeoutException)
        {
            lock (_gate) { Prune(); }
            return p.Done.Task.IsCompletedSuccessfully ? p.Done.Task.Result
                : new(intent.RequestId, p.Bridge, "failed", "desktop_outcome_unknown");
        }
    }
    public void Complete(DesktopReceipt receipt)
    {
        lock (_gate)
        {
            Prune();
            if (!_pending.TryGetValue(receipt.RequestId, out var pending) || pending.Bridge != receipt.BridgeId
                || receipt.BridgeId.Length == 0 || receipt.Result is not ("opened" or "accepted" or "failed"))
                throw new InvalidOperationException("desktop_receipt_stale_or_mismatched");
            if (pending.Done.Task.IsCompletedSuccessfully)
            {
                if (pending.Done.Task.Result != receipt) throw new InvalidOperationException("desktop_receipt_reused");
                return;
            }
            if (receipt.Media != null && _leases.TryGetValue(receipt.BridgeId, out var lease))
            {
                var updated = lease.Poll with { Media = receipt.Media }; Validate(updated);
                lease.Poll = updated;
            }
            pending.Done.TrySetResult(receipt);
        }
        Changed?.Invoke();
    }
    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            foreach (var lease in _leases.Values) lease.Waiting?.TrySetResult(null);
            foreach (var p in _pending.Values) p.Done.TrySetResult(new(p.Intent.RequestId, p.Bridge, "failed", "desktop_bridge_closed"));
            _leases.Clear(); _pending.Clear();
        }
    }
}
