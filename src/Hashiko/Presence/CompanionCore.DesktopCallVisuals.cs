using Hashiko.Api;
using System.IO;
using System.Text.Json;

namespace Hashiko.Presence;

public partial class CompanionCore
{
    private DesktopCallPresentation? _desktopPresentation;
    private DesktopMedia? _desktopPhoneVisual;
    private string? _desktopVideoContext, _desktopVideoCallId;
    private bool _desktopVideoEnding;
    private bool _desktopTargetReading;
    private DateTime _desktopTargetReadAfter;
    private string _desktopTargetCallId = "";

    private void SyncDesktopCallPresentation()
    {
        if (_desktopDisposed) return;
        var binding = CurrentHashiBinding();
        var media = _desktopCall;
        if (media != null && !string.Equals(media.InstanceId, binding.InstanceId, StringComparison.OrdinalIgnoreCase))
            media = null;
        _desktopPresentation?.Update(media, media != null && DesktopBridge.Available(media.InstanceId),
            enabled: !_paused);
    }

    // Calls opened directly in Workbench still need the canonical primary target.
    // A media heartbeat alone never grants control over another Agent or Session.
    private async Task ReadDesktopMediaTargetAsync(DesktopMedia media)
    {
        if (_desktopTargetReading || (_desktopTargetCallId == media.CallId && DateTime.UtcNow < _desktopTargetReadAfter))
            return;
        _desktopTargetReading = true;
        _desktopTargetCallId = media.CallId;
        _desktopTargetReadAfter = DateTime.UtcNow.AddSeconds(15);
        var binding = CurrentHashiBinding();
        var generation = _quickGeneration;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var target = await _quickClient.ReadDesktopAsync(binding, timeout.Token);
            if (_desktopDisposed || generation != _quickGeneration || binding != CurrentHashiBinding()) return;
            _desktopView.NavigationTarget = target;
            RefreshDesktopCapabilities();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("desktop visual target: " + ex.GetType().Name);
        }
        finally { _desktopTargetReading = false; }
    }

    private DesktopVisualStart StartDesktopCallVisual(DesktopMedia media)
    {
        if (_context == null) return DesktopVisualStart.Unavailable; // base-only remains usable
        if (_paused || !_window.Engine.Ready || EventPhase == null) return DesktopVisualStart.Deferred;
        if (media.Transport == "phone" && _phoneSession is { Ended: false } phone)
            return phone.CallId == media.CallId ? DesktopVisualStart.Unavailable : DesktopVisualStart.Deferred;
        if (media.Transport == "call" && _videoSession is { Ended: false } video)
            return video.CallId == media.CallId ? DesktopVisualStart.Unavailable : DesktopVisualStart.Deferred;
        if (_desktopVideoContext != null || _phoneSession is { Ended: false } ||
            _videoSession?.Stage is "entering" or "idle" or "speaking" or "exiting" ||
            _callAnimation.VisualActive || _window.Engine.IsHolding)
            return DesktopVisualStart.Deferred;
        try
        {
            if (media.Transport == "phone")
            {
                IncomingCall();
                _desktopPhoneVisual = media;
            }
            else
            {
                var assets = CallVideoAssets.Load(_context.IdentityRoot, EventPhase!);
                StopCallPreview("desktop_call", restore: false);
                if (!_videoHooked)
                {
                    _window.Engine.CallVideoMessage += OnCallVideoMessage;
                    _videoHooked = true;
                }
                _desktopVideoCallId = media.CallId;
                _desktopVideoContext = "desktop-" + Guid.NewGuid().ToString("N");
                _desktopVideoEnding = false;
                _scheduler.SetPhase(null);
                _window.Engine.StopSpeak();
                _window.Engine.StopEvent(interrupted: true);
                // Passive visuals only: Workbench keeps its microphone, audio and Call owner.
                _window.Engine.BeginCallVideo(_desktopVideoContext, assets.Enter, assets.Idle, assets.Exit);
                UpdateTray();
            }
            Logger.Info($"desktop visual started: transport={media.Transport} call={media.CallId} instance={media.InstanceId}");
            return DesktopVisualStart.Started;
        }
        catch (ApiException ex)
        {
            return ex.Code is "paused" or "renderer_unavailable" or "call_in_progress" or "phase_mismatch"
                ? DesktopVisualStart.Deferred : DesktopVisualStart.Unavailable;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn($"desktop visual unavailable: transport={media.Transport} type={ex.GetType().Name}");
            return DesktopVisualStart.Unavailable;
        }
    }

    private void StopDesktopCallVisual(DesktopMedia media, bool forced)
    {
        if (_desktopPhoneVisual?.CallId == media.CallId && media.Transport == "phone")
        {
            _desktopPhoneVisual = null;
            EndCall(); // the existing departure lock and deferred return remain authoritative
        }
        if (_desktopVideoCallId == media.CallId && media.Transport == "call")
        {
            if (forced) AbortDesktopVideoVisual();
            else if (_desktopVideoContext != null && !_desktopVideoEnding)
            {
                _desktopVideoEnding = true;
                _window.Engine.EndCallVideo(_desktopVideoContext);
            }
        }
        Logger.Info($"desktop visual ended: transport={media.Transport} call={media.CallId} forced={forced}");
    }

    private void AbortDesktopVideoVisual(bool restore = true)
    {
        var context = _desktopVideoContext;
        _desktopVideoContext = null; _desktopVideoCallId = null; _desktopVideoEnding = false;
        if (context == null) return;
        _window.Engine.AbortCallVideo(context);
        if (restore) RestoreAfterCallPreview();
    }

    private bool HandleDesktopCallVideoMessage(string context, string detail)
    {
        if (!context.StartsWith("desktop-", StringComparison.Ordinal)) return false;
        if (_desktopVideoContext != context) return true; // stale renderer report
        try
        {
            using var json = JsonDocument.Parse(detail);
            var kind = json.RootElement.GetProperty("event").GetString();
            var stage = json.RootElement.GetProperty("stage").GetString();
            Logger.Info($"desktop visual playback: event={kind} stage={stage} context={context}");
            if (kind is "finished" or "visual_failed" or "aborted")
            {
                _desktopVideoContext = null; _desktopVideoCallId = null; _desktopVideoEnding = false;
                if (kind == "visual_failed") _window.Engine.AbortCallVideo(context);
                RestoreAfterCallPreview();
            }
        }
        catch (JsonException) { AbortDesktopVideoVisual(); }
        catch (InvalidOperationException) { AbortDesktopVideoVisual(); }
        catch (KeyNotFoundException) { AbortDesktopVideoVisual(); }
        return true;
    }
}
