using Hashiko.Api;
using System.Text.Json;

namespace Hashiko.Presence;

public partial class CompanionCore
{
    private string? _callPreviewContext;
    private DateTime _callPreviewStarted;
    private readonly Dictionary<string, bool> _callPreviewAvailability = new(StringComparer.Ordinal);

    private bool CallPreviewAvailable(string phase, bool away = false)
    {
        var root = _context?.IdentityRoot;
        if (string.IsNullOrEmpty(root)) return false;
        var key = root + "|" + phase + "|" + away;
        if (_callPreviewAvailability.TryGetValue(key, out var available)) return available;
        try { CallVideoAssets.Load(root, phase, away); available = true; }
        catch (Exception ex) { Logger.Info($"call preview unavailable ({phase}): {ex.Message}"); available = false; }
        return _callPreviewAvailability[key] = available;
    }

    // Local visual inspection only. No /call session, microphone, service request,
    // generated reply or device-in-call flag is created by this path.
    public void PreviewCall(string phase, string part = "full", bool away = false)
    {
        if (phase is not ("day" or "night" or "simple") || part is not ("full" or "enter" or "idle" or "exit"))
            throw new ApiException("invalid_preview", "Choose a day/night call preview", 400);
        if (_paused || !_window.Engine.Ready)
            throw new ApiException("renderer_unavailable", "AP must be running and unpaused", 409);
        if (CallVideoVisualActive || _callAnimation.VisualActive || _window.Engine.IsHolding)
            throw new ApiException("call_in_progress", "Presentation is busy", 409);
        var assets = CallVideoAssets.Load(_context?.IdentityRoot ?? "", phase, away);
        if (!_videoHooked)
        {
            _window.Engine.CallVideoMessage += OnCallVideoMessage;
            _videoHooked = true;
        }
        _callPreviewContext = "preview-" + Guid.NewGuid().ToString("N");
        _callPreviewStarted = DateTime.UtcNow;
        _scheduler.SetPhase(null);
        // A local preview may interrupt sunrise/sunset. Reapply the unfinished
        // transition afterwards so its completion callback cannot be lost.
        if (EventPhase == null) _phaseApplyPending = true;
        _window.Engine.StopSpeak();
        _window.Engine.StopEvent(interrupted: true);
        Logger.Info($"call preview started: phase={phase} part={part} away={away} context={_callPreviewContext}");
        _window.Engine.BeginCallPreview(_callPreviewContext, assets.Enter, assets.Idle, assets.Exit, part);
        UpdateTray();
    }

    private void RestoreAfterCallPreview()
    {
        _scheduler.SetPhase(_paused || _phase.IsPreviewing ? null : EventPhase);
        ApplyDeferredPhaseIfIdle();
        UpdateTray();
    }

    public void StopCallPreview(string reason = "user", bool restore = true)
    {
        var context = _callPreviewContext;
        if (context == null) return;
        _callPreviewContext = null; // fence late renderer callbacks before dispatching abort
        _window.Engine.AbortCallVideo(context);
        Logger.Info($"call preview stopped: reason={reason} context={context}");
        if (restore) RestoreAfterCallPreview();
    }

    private bool HandleCallPreviewMessage(string context, string detail)
    {
        if (!context.StartsWith("preview-", StringComparison.Ordinal)) return false;
        if (_callPreviewContext != context) return true;
        try
        {
            using var json = JsonDocument.Parse(detail);
            var kind = json.RootElement.GetProperty("event").GetString();
            var stage = json.RootElement.GetProperty("stage").GetString();
            Logger.Info($"call preview playback: event={kind} stage={stage} context={context}");
            if (kind is "finished" or "visual_failed" or "aborted")
            {
                _callPreviewContext = null;
                // A native dispatch failure may leave the previous visual on stage.
                if (kind == "visual_failed") _window.Engine.AbortCallVideo(context);
                RestoreAfterCallPreview();
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("call preview report: " + ex.Message);
            StopCallPreview("invalid_report");
        }
        return true;
    }
}
