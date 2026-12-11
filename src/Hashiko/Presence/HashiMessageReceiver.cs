using Hashiko.Api;

namespace Hashiko.Presence;

public sealed record HashiMessageResult(string Action, string? EventId = null);
public sealed record HashiMessageReceipt(string InstanceId, string RequestId, string Action, string? EventId);

/// <summary>Bounded, instance-scoped receipt window. Called on the UI dispatcher.</summary>
public sealed class HashiMessageReceiver
{
    public const int Capacity = 512;
    private readonly Dictionary<(string, string), HashiMessageReceipt> _receipts = new();
    private readonly Queue<(string, string)> _order = new();

    public HashiMessageReceipt Receive(string boundInstance, string instanceId, string requestId,
        Func<HashiMessageResult> present)
    {
        if (string.IsNullOrWhiteSpace(boundInstance) ||
            !string.Equals(instanceId, boundInstance, StringComparison.OrdinalIgnoreCase))
            throw new ApiException("instance_mismatch", "Use the AP-bound HASHI instance", 409);
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 256 ||
            requestId.Any(char.IsControl))
            throw new ApiException("bad_request", "A bounded request_id is required", 400);
        var key = (boundInstance.ToUpperInvariant(), requestId);
        if (_receipts.TryGetValue(key, out var previous))
            return previous with { Action = "duplicate" };
        var result = present();
        var receipt = new HashiMessageReceipt(key.Item1, requestId, result.Action, result.EventId);
        _receipts.Add(key, receipt);
        _order.Enqueue(key);
        while (_order.Count > Capacity) _receipts.Remove(_order.Dequeue());
        return receipt;
    }
}
