using Hashiko.Api;

namespace Hashiko.Presence;

public partial class CompanionCore : IHashiMessageHost
{
    private readonly HashiMessageReceiver _messageReceiver = new();

    public HashiMessageReceipt ReceiveHashiMessage(string instanceId, string requestId)
    {
        var receipt = _messageReceiver.Receive(_s.HashiInstanceId, instanceId, requestId, () =>
        {
            if (_paused) return new("paused");
            if (!CompanionVisible || !_window.Engine.Ready) return new("unavailable");
            // Never displace a call or voice reply, nor queue stale input feedback.
            if (CallVideoVisualActive || _callAnimation.VisualActive ||
                _window.Engine.IsHolding || _window.Engine.SpeakPlaying)
                return new("busy");
            var phase = EventPhase;
            if (phase == null) return new("phase_mismatch");
            // Explicit semantic condition wins. Existing input-feedback packs
            // retain their media and manifests through the local-input fallback.
            var definition = FindCallEvent("hashi.message_received", phase)
                ?? FindCallEvent("device.text_submitted", phase);
            if (definition == null) return new("unavailable");
            if (_window.Engine.IsEventPlaying && _currentEventId == definition.Id)
                return new("coalesced", definition.Id);
            // A new accepted message has immediate priority over ambient events.
            // Time-based random/input cooldowns do not hide a fresh message.
            return FireEvent(definition, definition.Clips[0], "hashi-input")
                ? new("started", definition.Id) : new("unavailable", definition.Id);
        });
        PushBus.Push("hashi.message_received", new Dictionary<string, object?>
        {
            ["instance_id"] = receipt.InstanceId, ["request_id"] = receipt.RequestId,
            ["action"] = receipt.Action, ["event_id"] = receipt.EventId
        });
        Logger.Info($"HASHI message feedback: {receipt.RequestId} action={receipt.Action} event={receipt.EventId}");
        return receipt;
    }
}
