using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hashiko.Api;

namespace Hashiko.Presence;

public partial class CompanionCore : ICallVideoHost
{
    private sealed class VideoReply
    {
        public string Id = "", Hash = "", Path = "", State = "accepted";
        public int Generation;
    }
    private sealed class VideoSession
    {
        public string CallId = "", Context = "", Instance = "", Stage = "entering";
        public CallVideoAssets Assets = null!;
        public bool Ended;
        public int Generation;
        public DateTime Touched = DateTime.UtcNow;
        public JsonElement? LastPlayback;
        public Dictionary<string, VideoReply> Replies = new(StringComparer.Ordinal);
        public VideoReply? Pending;
    }
    private VideoSession? _videoSession;
    private bool _videoHooked;
    private bool CallVideoVisualActive => _callPreviewContext != null || _desktopVideoContext != null ||
        _videoSession?.Stage is "entering" or "idle" or "speaking" or "exiting";
    private static void PushVideoEvent(string kind, object payload) =>
        PushBus.Push(kind, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(payload))!);
    private static void CheckVideoId(string id)
    {
        if (!Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}\z"))
            throw new ApiException("invalid_call_id", "Use a bounded ASCII call/utterance identifier", 400);
    }
    private VideoSession RequireVideoSession(string call, string context, bool active = true)
    {
        var s = _videoSession;
        if (s == null || s.CallId != call || s.Context != context)
            throw new ApiException("stale_call", "The video-call context is no longer current", 410);
        if (active && s.Ended) throw new ApiException("call_ended", "The call has ended", 410);
        s.Touched = DateTime.UtcNow;
        return s;
    }
    private static void CheckVideoGeneration(VideoSession s, int generation)
    {
        if (s.Generation != generation) throw new ApiException("stale_generation", "The utterance was cancelled", 409);
    }
    private static object ReplyReceipt(VideoSession s, VideoReply r) => new
    {
        call_id = s.CallId, context_id = s.Context, utterance_id = r.Id,
        generation = r.Generation, state = r.State, sha256 = r.Hash, requires_commit = true
    };
    private object SessionReceipt(VideoSession s) => new
    {
        call_id = s.CallId, context_id = s.Context, instance_id = s.Instance,
        phase = s.Assets.Phase, generation = s.Generation, call_active = !s.Ended,
        stage = s.Stage, audio_owner = "agentpresence", requires_commit = true,
        playback = s.LastPlayback,
        reference = new
        {
            url = "/v1/call/video/reference?call_id=" + Uri.EscapeDataString(s.CallId) + "&context_id=" + s.Context,
            mime = "image/png", sha256 = Convert.ToHexString(SHA256.HashData(s.Assets.Reference)).ToLowerInvariant()
        },
        replies = s.Replies.Values.Select(r => ReplyReceipt(s, r)).ToArray()
    };
    public object StartVideoCall(string callId, string instanceId)
    {
        CheckVideoId(callId);
        if (string.IsNullOrEmpty(_s.HashiInstanceId) || instanceId != _s.HashiInstanceId)
            throw new ApiException("instance_mismatch", "Use the AP-bound HASHI instance", 409);
        if (!VideoTtsSupported)
            throw new ApiException("video_tts_unsupported_for_character",
                "The active character does not provide a human-face VideoTTS reference", 409);
        if (_videoSession is { Ended: false } current)
        {
            if (current.CallId == callId && current.Instance == instanceId) return SessionReceipt(current);
            throw new ApiException("call_in_progress", "Another video call is active", 409);
        }
        if (_videoSession is { Ended: true } ended && ended.CallId == callId) return SessionReceipt(ended);
        if (_paused || !_window.Engine.Ready) throw new ApiException("renderer_unavailable", "AP must be running and unpaused", 409);
        if ((_desktopVideoContext != null && _desktopVideoCallId != callId) ||
            _phoneSession is { Ended: false } || _callAnimation.VisualActive || _window.Engine.IsHolding)
            throw new ApiException("call_in_progress", "A legacy call animation is active", 409);
        var phase = EventPhase ?? throw new ApiException("phase_mismatch", "Wait for the sunset transition to finish", 409);
        CallVideoAssets assets;
        try { assets = CallVideoAssets.Load(_context?.IdentityRoot ?? "", phase); }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new ApiException("call_assets_unavailable", ex.Message, 409); }
        StopCallPreview("real_call", restore: false);
        AbortDesktopVideoVisual(restore: false); // same-call handover to the explicit VideoTTS output owner
        AbortVideoCall("replaced");
        var s = new VideoSession
        {
            CallId = callId, Context = Guid.NewGuid().ToString("N"), Instance = instanceId, Assets = assets
        };
        if (!_videoHooked)
        {
            _window.Engine.CallVideoMessage += OnCallVideoMessage;
            _videoHooked = true;
        }
        _window.Engine.StopSpeak();
        _window.Engine.StopEvent(interrupted: true);
        _scheduler.SetPhase(null);
        _videoSession = s;
        _window.Engine.BeginCallVideo(s.Context, assets.Enter, assets.Idle, assets.Exit);
        _device.SetInCall(true);
        UpdateTray();
        PushVideoEvent("call.video.started", SessionReceipt(s));
        return SessionReceipt(s);
    }
    public object VideoCallStatus(string callId, string contextId) =>
        SessionReceipt(RequireVideoSession(callId, contextId, active: false));
    public byte[] VideoCallReference(string callId, string contextId) =>
        RequireVideoSession(callId, contextId).Assets.Reference;
    public object SubmitVideoCallMedia(string callId, string contextId, string utteranceId, int generation, byte[] data)
    {
        var s = RequireVideoSession(callId, contextId);
        CheckVideoGeneration(s, generation);
        CheckVideoId(utteranceId);
        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (s.Replies.TryGetValue(utteranceId, out var old))
        {
            if (old.Hash != hash || old.Generation != generation) throw new ApiException("idempotency_conflict", "Utterance content changed", 409);
            return ReplyReceipt(s, old);
        }
        if (s.Pending != null) throw new ApiException("playback_busy", "Wait for the current utterance or interrupt it", 409);
        var directory = Path.Combine(AppSettings.AppDataDir, "callmedia", s.Context);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".mp4");
        File.WriteAllBytes(path, data);
        var reply = new VideoReply { Id = utteranceId, Hash = hash, Path = path, Generation = generation };
        s.Replies.Add(utteranceId, reply);
        s.Pending = reply;
        _window.Engine.PrepareCallVideo(s.Context, path, utteranceId, generation);
        return ReplyReceipt(s, reply);
    }
    public object CommitVideoCallMedia(string callId, string contextId, string utteranceId, int generation)
    {
        var s = RequireVideoSession(callId, contextId);
        CheckVideoGeneration(s, generation);
        if (!s.Replies.TryGetValue(utteranceId, out var r) || r.Generation != generation)
            throw new ApiException("unknown_utterance", "Prepare this utterance before committing it", 409);
        if (r.State == "prepared")
        {
            r.State = "committed";
            _window.Engine.CommitCallVideo(s.Context, utteranceId, generation);
        }
        else if (r.State == "accepted") throw new ApiException("media_not_ready", "Wait for media preparation", 409);
        return ReplyReceipt(s, r);
    }
    public object InterruptVideoCall(string callId, string contextId, int generation)
    {
        var s = RequireVideoSession(callId, contextId);
        if (generation == s.Generation - 1) return SessionReceipt(s); // same cancellation retry
        CheckVideoGeneration(s, generation);
        s.Generation++;
        CancelPendingVideo(s, "interrupted");
        _window.Engine.InterruptCallVideo(s.Context, s.Generation);
        return SessionReceipt(s);
    }
    public object EndVideoCall(string callId, string contextId)
    {
        var s = RequireVideoSession(callId, contextId, active: false);
        if (!s.Ended)
        {
            s.Ended = true; s.Generation++;
            CancelPendingVideo(s, "cancelled");
            _window.Engine.EndCallVideo(s.Context);
            _device.SetInCall(false);
            UpdateTray();
            PushVideoEvent("call.video.ended", SessionReceipt(s));
        }
        return SessionReceipt(s);
    }
    private void CancelPendingVideo(VideoSession s, string state)
    {
        if (s.Pending == null) return;
        s.Pending.State = state;
        _window.Engine.ForgetCallVideoMedia(s.Pending.Path);
        try { File.Delete(s.Pending.Path); } catch { }
        s.Pending = null;
    }
    private void AbortVideoCall(string reason)
    {
        if (_videoSession == null) return;
        var s = _videoSession;
        s.Ended = true; s.Generation++; s.Stage = "aborted";
        CancelPendingVideo(s, "cancelled");
        _window.Engine.AbortCallVideo(s.Context);
        _device.SetInCall(false);
        PushVideoEvent("call.video.aborted", new { call_id = s.CallId, context_id = s.Context, reason });
    }
    private void OnCallVideoMessage(string context, string detail)
    {
        if (HandleDesktopCallVideoMessage(context, detail) || HandleCallPreviewMessage(context, detail)) return;
        var s = _videoSession;
        if (s == null || s.Context != context) return;
        try
        {
            using var document = JsonDocument.Parse(detail);
            var e = document.RootElement;
            var kind = e.GetProperty("event").GetString() ?? "";
            var stage = e.GetProperty("stage").GetString() ?? "";
            if (e.TryGetProperty("utterance_id", out var id) && id.GetString() is { Length: > 0 } key)
            {
                if (!s.Replies.TryGetValue(key, out var reply) ||
                    !e.TryGetProperty("generation", out var gen) || gen.GetInt32() != reply.Generation ||
                    reply.Generation != s.Generation || s.Ended) return;
                if (kind == "prepared" && reply.State == "accepted") reply.State = "prepared";
                if (kind == "started" && reply.State == "committed") reply.State = "playing";
                if (kind is "completed" or "failed")
                {
                    reply.State = kind;
                    _window.Engine.ForgetCallVideoMedia(reply.Path);
                    try { File.Delete(reply.Path); } catch { }
                    if (s.Pending == reply) s.Pending = null;
                }
            }
            s.LastPlayback = e.Clone();
            if (stage is "entering" or "idle" or "speaking" or "exiting") s.Stage = stage;
            if (kind is "finished" or "visual_failed" or "aborted")
            {
                s.Ended = true; s.Stage = kind;
                CancelPendingVideo(s, "cancelled");
                _device.SetInCall(false);
                _scheduler.SetPhase(_paused || _phase.IsPreviewing ? null : EventPhase);
                ApplyDeferredPhaseIfIdle();
            }
            PushVideoEvent("call.video.playback", new { call_id = s.CallId, context_id = s.Context, report = e.Clone() });
            UpdateTray();
        }
        catch (Exception ex) { Logger.Warn("call video report: " + ex.Message); }
    }
    private void TickVideoCall()
    {
        SyncDesktopCallPresentation();
        if (_callPreviewContext != null && (DateTime.UtcNow - _callPreviewStarted).TotalSeconds > 90)
            StopCallPreview("timeout");
        if (_videoSession is { Ended: false } s && (DateTime.UtcNow - s.Touched).TotalSeconds > 1800)
            EndVideoCall(s.CallId, s.Context);
    }
}
