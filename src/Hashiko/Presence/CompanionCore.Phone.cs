using Hashiko.Api;

namespace Hashiko.Presence;

public partial class CompanionCore : IPhoneCallHost
{
    private sealed class PhoneSession
    {
        public string CallId = "", Instance = "", EventId = "";
        public bool Ended;
    }
    private PhoneSession? _phoneSession;

    private void OnEventHoldLoopState(string token, string detail)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(detail);
            var root = doc.RootElement;
            var state = root.GetProperty("state").GetString() ?? "";
            if (state is not ("playing" or "progress" or "failed")) return;
            var position = root.TryGetProperty("current_time", out var p) && p.TryGetDouble(out var time) && double.IsFinite(time) ? time : 0;
            var cycles = root.TryGetProperty("cycles", out var c) && c.TryGetInt32(out var n) ? n : 0;
            PushBus.Push("event.hold_loop", new Dictionary<string, object?>
            {
                ["event_id"] = EventIdFromToken(token), ["state"] = state,
                ["current_time"] = position, ["cycles"] = cycles
            });
            if (state == "failed")
                PushBus.Push("health.degraded", new Dictionary<string, object?> { ["detail"] = "Phone empty-seat loop failed; departure frame remains visible" });
        }
        catch (System.Text.Json.JsonException ex) { Logger.Warn("hold loop report: " + ex.Message); }
        catch (InvalidOperationException ex) { Logger.Warn("hold loop report: " + ex.Message); }
        catch (KeyNotFoundException ex) { Logger.Warn("hold loop report: " + ex.Message); }
    }
    private object PhoneReceipt(PhoneSession s, string action) => new
    {
        call_id = s.CallId, instance_id = s.Instance, mode = "phone",
        event_id = s.EventId, call_active = !s.Ended, action,
        phase = _callAnimation.Phase ?? EventPhase
    };

    public object StartPhoneCall(string callId, string instanceId)
    {
        CheckVideoId(callId);
        if (string.IsNullOrEmpty(_s.HashiInstanceId) || instanceId != _s.HashiInstanceId)
            throw new ApiException("instance_mismatch", "Use the AP-bound HASHI instance", 409);
        if (_phoneSession is { Ended: false } current)
        {
            if (current.CallId == callId && current.Instance == instanceId)
                return PhoneReceipt(current, "unchanged");
            throw new ApiException("call_in_progress", "Another phone call is active", 409);
        }
        if (_phoneSession is { Ended: true } old && old.CallId == callId)
            return PhoneReceipt(old, "ended");
        var eventId = IncomingCall();
        _phoneSession = new PhoneSession { CallId = callId, Instance = instanceId, EventId = eventId };
        return PhoneReceipt(_phoneSession, "started");
    }

    public object EndPhoneCall(string callId, string instanceId)
    {
        CheckVideoId(callId);
        if (_phoneSession is not { } current ||
            current.CallId != callId || current.Instance != instanceId)
            throw new ApiException("stale_call", "The phone context is no longer current", 410);
        if (current.Ended) return PhoneReceipt(current, "none");
        var action = EndCall();
        current.Ended = true;
        return PhoneReceipt(current, action);
    }
}
