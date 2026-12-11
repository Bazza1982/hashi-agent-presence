using System;
using System.Collections.Generic;

namespace Hashiko.Api;

/// <summary>
/// In-process pub/sub for the WebSocket signal plane (SPEC §4.6).
/// The companion core raises typed events; the API server forwards them to
/// connected clients. Payloads are plain dictionaries serialised to JSON.
/// </summary>
public static class PushBus
{
    public delegate void PushHandler(string type, Dictionary<string, object?> payload);

    public static event PushHandler? Pushed;

    public static void Push(string type, Dictionary<string, object?>? payload = null)
    {
        try { Pushed?.Invoke(type, payload ?? new Dictionary<string, object?>()); }
        catch { /* a broken subscriber must never take the core down */ }
    }
}
