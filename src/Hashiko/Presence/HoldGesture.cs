namespace Hashiko.Presence;

/// <summary>One intentional hold; capture loss and stale/promoted events cannot commit it.</summary>
public sealed class HoldGesture
{
    private (string Kind, int Id)? _active;
    public bool Active => _active != null;
    public bool Owns(string kind, int id) => _active == (kind, id);
    public bool Begin(string kind, int id, Func<bool> acquire)
    {
        if (Active) return false;
        try { if (!acquire()) return false; }
        catch (InvalidOperationException) { return false; }
        _active = (kind, id);
        return true;
    }
    public bool Commit(string kind, int id)
    {
        if (!Owns(kind, id)) return false;
        _active = null; // Fence lost-capture callbacks before releasing the actual pointer.
        return true;
    }
    public bool Cancel()
    {
        if (!Active) return false;
        _active = null;
        return true;
    }
}
