namespace Hashiko.Presence;

public enum DesktopVisualStart { Started, Deferred, Unavailable }

/// <summary>Projects an already-owned desktop call into local visuals; never admits or ends media.</summary>
public sealed class DesktopCallPresentation(
    Func<DesktopMedia, DesktopVisualStart> start, Action<DesktopMedia, bool> stop)
{
    private DesktopMedia? _current;
    private bool _started;

    private static bool Same(DesktopMedia a, DesktopMedia b) =>
        string.Equals(a.InstanceId, b.InstanceId, StringComparison.OrdinalIgnoreCase) &&
        a.AgentId == b.AgentId && a.SessionId == b.SessionId &&
        a.ContextGeneration == b.ContextGeneration && a.CallId == b.CallId && a.Transport == b.Transport;

    private static bool Connected(DesktopMedia media) => media.Transport switch
    {
        "phone" => media.Phase == "active",
        "call" => media.Phase is "active" or "listening" or "speaking" or "paused" or
            "openingMic" or "preparing" or "transcribing" or "thinking",
        _ => false
    };

    public void Update(DesktopMedia? media, bool fresh, bool enabled = true)
    {
        if (_current != null && (media is not { Active: true } || !Same(_current, media)))
            Clear();
        if (!enabled)
        {
            Clear(forced: true);
            return;
        }
        if (_current != null || !fresh || media is not { Active: true } ||
            !Connected(media)) return;
        var result = start(media);
        if (result == DesktopVisualStart.Deferred) return;
        _current = media;
        _started = result == DesktopVisualStart.Started;
    }

    public void Clear(bool forced = false)
    {
        var previous = _current;
        var started = _started;
        _current = null; _started = false;
        if (previous != null && started) stop(previous, forced);
    }
}
