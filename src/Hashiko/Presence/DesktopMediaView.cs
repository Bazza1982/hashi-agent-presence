namespace Hashiko.Presence;

public sealed record DesktopMediaSnapshot(string BridgeId, DesktopMedia Media);

/// <summary>Read-only client presentation. Missing telemetry never proves device release.</summary>
public sealed class DesktopMediaView
{
    private readonly Dictionary<string, DesktopMedia> _capture = new();
    public DesktopTarget? NavigationTarget { get; set; }
    public DesktopTarget? DialTarget { get; set; }
    public DesktopTarget? CallTarget { get; private set; }
    public DesktopMedia? Call { get; private set; }
    public string ControlBridgeId { get; private set; } = "";
    public bool CaptureBusy => _capture.Count > 0;
    public void Update(IEnumerable<DesktopMediaSnapshot> snapshots, Func<string, string> uniqueBridge)
    {
        foreach (var snapshot in snapshots)
        {
            var media = snapshot.Media;
            if (media.Active) _capture[snapshot.BridgeId] = media;
            else
            {
                _capture.Remove(snapshot.BridgeId);
                foreach (var key in _capture.Where(x => x.Value.CallId == media.CallId
                    && string.Equals(x.Value.InstanceId, media.InstanceId, StringComparison.OrdinalIgnoreCase)).Select(x => x.Key).ToArray())
                    _capture.Remove(key);
            }
            var target = new[] { CallTarget, DialTarget, NavigationTarget }.FirstOrDefault(t => t?.Matches(media) == true);
            if (target == null) continue;
            var owned = snapshot.BridgeId == ControlBridgeId;
            var unique = snapshot.BridgeId == uniqueBridge(media.InstanceId);
            if (!owned && (!unique || (Call != null && Call.CallId != media.CallId))) continue;
            if (media.Active)
            { Call = media; CallTarget = target; ControlBridgeId = snapshot.BridgeId; DialTarget = null; }
            else if (Call?.CallId == media.CallId)
            { Call = null; CallTarget = null; ControlBridgeId = ""; DialTarget = null; }
        }
    }
}
