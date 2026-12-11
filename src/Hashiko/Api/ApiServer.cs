using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Hashiko.Api;

/// <summary>Business error mapped to an HTTP status (SPEC §4.2 error model).</summary>
public class ApiException : Exception
{
    public string Code { get; }
    public int Status { get; }

    public ApiException(string code, string message, int status) : base(message)
    {
        Code = code;
        Status = status;
    }
}

/// <summary>One installed pack as reported by the API.</summary>
public class PackSummary
{
    public string Id = "";
    public string Kind = "full";
    public string MediaMode = "video";
    public string Visibility = "public";
    public string Version = "";
    public string? Extends;
    public bool Valid;
    public string? Error;
    public bool Active;
    public string Name = "";
    public Dictionary<string, string> Names = new();
}

/// <summary>One event as reported by the API.</summary>
public class EventSummary
{
    public string Id = "";
    public string Label = "";
    public string Phase = "";
    public string Kind = "periodic";
    public string Condition = "";
    public bool External;
    public double Weight = 1;
    public double CooldownSeconds;
    public bool Ready = true;
    public List<string> Clips = new();
    /// <summary>Resolved clip slots (path + existence), for /v1/clips.</summary>
    public List<ClipSummary> ClipDetails = new();
}

/// <summary>Active voice as reported by the API.</summary>
public class VoiceSummary
{
    public string VoiceId = "";
    public string DefaultVoice = "";
    public string Engine = "reserved";
    public double Pitch = 1.0;
    public double Rate = 1.0;
    public bool Enabled;
}

/// <summary>Receipt for an accepted voice reply (SPEC §6 /v1/voice/speak).</summary>
public class SpeakReceipt
{
    public string SpeakId = "";
    public string Clip = "";
    public double? DurationSeconds;
    public double LoopFrom;
    public double LoopTo;
    public int LoopCount;
    public bool Playing;
}
public class ClipSummary
{
    public string Id = "";
    public string Path = "";
    public bool Exists;
    /// <summary>Clip freezes its last frame on stage after it ends.</summary>
    public bool HoldOnEnd;
    public string MediaMode = "video";
    public string? Sequence;
}

public class SceneSlotSummary
{
    public string Path = "";
    public bool Exists;
    public string MediaMode = "video";
    public string? Sequence;
}

/// <summary>
/// Read/command surface the HTTP server uses to talk to the companion core.
/// Implemented by CompanionCore; every call is marshalled onto the UI thread
/// by the server.
/// </summary>
public interface IApiHost
{
    string ProductVersion { get; }
    string Language { get; }
    string ActivePackId { get; }
    string AgentDisplayName { get; }
    string AgentLocation => "PLANET_EARTH";
    bool VideoTtsSupported => true;
    List<PackSummary> ListPacks();

    string Form { get; }
    string DisplayDevice { get; }
    bool Paused { get; }
    bool CompanionVisible => true;
    void SetCompanionVisible(bool visible) => throw new ApiException("unavailable", "Independent visibility is unavailable", 409);
    int VolumePercent { get; }
    string AudioOutputMode { get; }
    string AudioDeviceId { get; }
    string AudioDeviceName { get; }
    bool AudioFallback { get; }

    string HashiInstanceId { get; }
    string HashiBaseUrl { get; }

    string DayStart { get; }
    string NightStart { get; }
    int SunsetDurationSeconds { get; }

    string? CurrentPhase { get; }
    bool EventPlaying { get; }
    bool HoldActive { get; }
    string? HoldEventId { get; }
    bool RendererReady { get; }
    double UptimeSeconds { get; }

    string FrequencyPreset { get; }
    double FrequencyProbability { get; }
    double FrequencyMeanIntervalMinutes { get; }

    List<EventSummary> ListEvents();
    VoiceSummary ActiveVoice { get; }
    List<SceneSlotSummary> SceneSlots { get; }
    List<EventSummary> EventSlots { get; }

    void ActivatePack(string packId);
    void SetPresence(string? form, string? display, bool? paused, int? volume, string? audioOutputMode = null);
    void SetSchedule(string dayStart, string nightStart, int sunsetDurationSeconds);
    void SetFrequency(string preset, double? probability, double? meanIntervalMinutes);
    void TriggerEvent(string id, string? reason, out bool queued);
    void ReleaseHold();
    void PreviewEvent(string id);
    void SetVoice(string voiceId);
    bool VoiceSpeaking { get; }
    SpeakReceipt Speak(string audioPath);
    void SetVoiceEnabled(bool enabled);
    void SetHashiInstanceBinding(string? instanceId, string? baseUrl);
    /// <summary>Semantic call control: raise the pack's video-call answer
    /// event for the current phase (SPEC §4.6). Returns the event id that
    /// took the stage; throws ApiException on phase/busy/unavailable.</summary>
    string IncomingCall();
    /// <summary>Semantic call control: end the call. Idempotent; returns
    /// the action taken ("released", "deferred" or "none").</summary>
    string EndCall();
}

/// <summary>
/// Local HTTP REST + WebSocket API (SPEC §4): 127.0.0.1 only, token auth,
/// versioned /v1 routes, WS signal plane with glob filtering and keepalive.
/// </summary>
public sealed partial class ApiServer : IDisposable
{
    private readonly IApiHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly HttpListener _listener = new();
    private readonly string _token;
    private readonly ConcurrentDictionary<WebSocket, WsClient> _clients = new();
    private readonly DispatcherTimer _pingTimer;
    private volatile bool _running;

    private static readonly JsonSerializerOptions JsonOut = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        IncludeFields = true
    };

    private sealed class WsClient
    {
        public WebSocket Socket = null!;
        public List<Regex> Filters = new();
        public DateTime LastPong = DateTime.UtcNow;
        private readonly SemaphoreSlim SendLock = new(1, 1);

        /// <summary>WebSocket allows only one in-flight send per socket;
        /// serialize them and observe failures so a bad send can never
        /// silently kill every later broadcast.</summary>
        public async Task SendText(string text)
        {
            if (Socket.State != WebSocketState.Open) return;
            await SendLock.WaitAsync();
            try
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                await Socket.SendAsync(new ArraySegment<byte>(bytes),
                    WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Logger.Warn($"ws send failed: {ex.Message}");
            }
            finally
            {
                SendLock.Release();
            }
        }
    }

    public ApiServer(IApiHost host, Dispatcher dispatcher, int port)
    {
        _host = host;
        _dispatcher = dispatcher;
        _token = LoadOrCreateToken();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try { _listener.Prefixes.Add($"http://localhost:{port}/"); } catch { }

        _pingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _pingTimer.Tick += (_, _) => Keepalive();
        PushBus.Pushed += OnPushed;
    }

    public static string TokenFilePath => Path.Combine(AppSettings.AppDataDir, "ap-token");

    private static string LoadOrCreateToken()
    {
        try
        {
            if (File.Exists(TokenFilePath))
            {
                var existing = File.ReadAllText(TokenFilePath).Trim();
                if (existing.Length >= 16) return existing;
            }
            Directory.CreateDirectory(AppSettings.AppDataDir);
            var bytes = RandomNumberGenerator.GetBytes(32);
            var token = Convert.ToHexString(bytes);
            File.WriteAllText(TokenFilePath, token);
            Logger.Info($"api: token written to {TokenFilePath}");
            return token;
        }
        catch (Exception ex)
        {
            Logger.Error($"api: token init failed: {ex.Message}");
            return Guid.NewGuid().ToString("N");
        }
    }

    public void Start()
    {
        try
        {
            _listener.Start();
            _running = true;
            _pingTimer.Start();
            _ = Task.Run(AcceptLoop);
            Logger.Info("api: listening on http://127.0.0.1:" + Port());
        }
        catch (Exception ex)
        {
            _running = false;
            Logger.Error($"api: failed to listen ({ex.Message}); API disabled for this run");
        }
    }

    private string Port()
    {
        foreach (var p in _listener.Prefixes)
        {
            var u = new Uri(p);
            if (u.Port > 0) return u.Port.ToString();
        }
        return "?";
    }

    private async Task AcceptLoop()
    {
        while (_running)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            if (path == "/v1/ws" && ctx.Request.IsWebSocketRequest)
            {
                await HandleWebSocketAsync(ctx);
                return;
            }
            try
            {
                if (!IsAuthorized(ctx.Request))
                {
                    WriteError(ctx.Response, 401, "unauthorized", "missing or wrong X-AP-Token");
                    return;
                }
                if (await RouteWorkbenchBridgeAsync(ctx)) return;
                if (await RouteCaptionAsync(ctx)) return;
                Route(ctx);
            }
            catch (ApiException aex)
            {
                try { WriteError(ctx.Response, aex.Status, aex.Code, aex.Message); }
                catch { }
            }
            finally
            {
                try { ctx.Response.Close(); } catch { }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"api: unhandled request error: {ex.Message}");
            try { ctx.Response.Abort(); } catch { }
        }
    }

    private static bool IsDirectLoopback(HttpListenerRequest req)
    {
        var remote = req.RemoteEndPoint?.Address;
        if (remote == null || !IPAddress.IsLoopback(remote)) return false;
        return string.IsNullOrEmpty(req.Headers["Forwarded"]) &&
               string.IsNullOrEmpty(req.Headers["X-Forwarded-For"]) &&
               string.IsNullOrEmpty(req.Headers["X-Real-IP"]);
    }

    private bool IsAuthorized(HttpListenerRequest req)
    {
        if (IsDirectLoopback(req)) return true;
        var header = req.Headers["X-AP-Token"];
        return !string.IsNullOrEmpty(header) &&
               string.Equals(header.Trim(), _token, StringComparison.Ordinal);
    }

    private void Route(HttpListenerContext ctx)
    {
        var method = ctx.Request.HttpMethod.ToUpperInvariant();
        var path = ctx.Request.Url?.AbsolutePath ?? "/";

        if (RouteVideoCall(ctx, method, path)) return;
        if (RoutePhoneCall(ctx, method, path)) return;
        if (RouteHashiMessage(ctx, method, path)) return;

        // POST /v1/events/{id}/trigger
        var triggerMatch = Regex.Match(path, "^/v1/events/([a-z0-9_]+)/trigger$",
            RegexOptions.IgnoreCase);
        if (triggerMatch.Success && method == "POST")
        {
            var id = Uri.UnescapeDataString(triggerMatch.Groups[1].Value);
            var body = ReadJson(ctx.Request);
            var reason = GetString(body, "reason");
            var result = Run(() =>
            {
                _host.TriggerEvent(id, reason, out var queued);
                return (object)new Dictionary<string, object?>
                {
                    ["accepted"] = true,
                    ["event_id"] = id,
                    ["starts_in_ms"] = queued ? null : 0,
                    ["queued"] = queued
                };
            });
            WriteJson(ctx, 202, result);
            return;
        }

        switch (method + " " + path)
        {
            case "GET /v1/capabilities":
                WriteJson(ctx, 200, new Dictionary<string, object?>
                {
                    ["product"] = "AgentPresence",
                    ["version"] = _host.ProductVersion,
                    ["api_version"] = "v1",
                    ["platform"] = "windows",
                    ["pack_schema"] = "ap-pack/1",
                    ["pack_schemas"] = new[] { "ap-pack/1", "ap-pack/2" },
                    ["media_modes"] = new[] { "video", "image_sequence" },
                    ["image_sequence_contract"] = new
                    {
                        version = "ap-frames/1", capability = "image_sequences.v1", kind = "simple",
                        frame_mime = "image/png", timing = "hold_ms", max_decoded_bytes = Packs.FramePresentation.MaxDecodedBytes,
                        audio_independent = true, call_video_images = false
                    },
                    ["events_schema"] = "ap-events/1.0",
                    ["voice_schema"] = "ap-voice/1",
                    ["features"] = new Dictionary<string, bool>
                    {
                        ["packs"] = true,
                        ["image_sequences.v1"] = true,
                        ["api"] = true,
                        ["websocket"] = true,
                        ["tts"] = false,
                        ["voice_speak"] = true,
                        ["call_control"] = true,
                        ["captions.v1"] = _host is ICaptionHost,
                        ["phone_scoped"] = _host is IPhoneCallHost,
                        ["call_video"] = _host is ICallVideoHost,
                        ["asr"] = false,
                        ["audio_capture"] = true,
                        ["ptt_ingress"] = true,
                        ["hashi_outbound"] = true,
                        ["hashi_message_received"] = _host is IHashiMessageHost
                    },
                    ["phone_contract"] = new
                    {
                        version = "ap-phone/1", mode = "phone", audio_owner = "call_client",
                        instance_bound = true, call_id_fence = true
                    },
                    ["call_video_contract"] = new
                    {
                        version = "ap-call-video/1", reference_mime = "image/png", media_mime = "video/mp4",
                        video_codec = "h264", audio_codec = "aac", max_media_bytes = Hashiko.Presence.CallVideoMp4.MaxBytes,
                        max_duration_seconds = 90, delivery = "complete_file", requires_commit = true,
                        generation_fence = true, phase_frozen = true,
                        video_tts_supported = _host.VideoTtsSupported,
                        video_tts_unavailable_reason = _host.VideoTtsSupported ? null : "character_has_no_human_face"
                    },
                    ["endpoints"] = EndpointList()
                });
                return;

            case "GET /v1/agent":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["pack_id"] = _host.ActivePackId,
                    ["name"] = _host.AgentDisplayName,
                    ["names"] = PackNames(_host.ActivePackId),
                    ["location"] = _host.AgentLocation,
                    ["media_mode"] = _host.ListPacks().Find(p => p.Id == _host.ActivePackId)?.MediaMode ?? "video",
                    ["visibility"] = _host.ListPacks().Find(p => p.Id == _host.ActivePackId)?.Visibility ?? "public",
                    ["video_tts_supported"] = _host.VideoTtsSupported,
                    ["video_tts_unavailable_reason"] = _host.VideoTtsSupported ? null : "character_has_no_human_face",
                    ["language"] = _host.Language
                }));
                return;

            case "GET /v1/hashi":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["configured"] = _host.HashiInstanceId.Length > 0,
                    ["instance_id"] = _host.HashiInstanceId,
                    ["base_url"] = _host.HashiBaseUrl,
                    ["agent_routing_owner"] = "hashi"
                }));
                return;

            case "PUT /v1/hashi":
            {
                var body = ReadJson(ctx.Request);
                if (body == null || body.RootElement.ValueKind != JsonValueKind.Object ||
                    !body.RootElement.TryGetProperty("instance_id", out _) ||
                    !body.RootElement.TryGetProperty("base_url", out _))
                    throw new ApiException("bad_request",
                        "instance_id and base_url are required", 400);
                var instanceId = GetString(body, "instance_id");
                var baseUrl = GetString(body, "base_url");
                if (instanceId == null || baseUrl == null)
                    throw new ApiException("bad_request",
                        "HASHI binding fields must be strings", 400);
                WriteJson(ctx, 200, Run(() =>
                {
                    _host.SetHashiInstanceBinding(instanceId, baseUrl);
                    return (object)new Dictionary<string, object?>
                    {
                        ["configured"] = _host.HashiInstanceId.Length > 0,
                        ["instance_id"] = _host.HashiInstanceId,
                        ["base_url"] = _host.HashiBaseUrl,
                        ["agent_routing_owner"] = "hashi"
                    };
                }));
                return;
            }

            case "GET /v1/agent/packs":
                WriteJson(ctx, 200, new Dictionary<string, object?>
                {
                    ["packs"] = Run(() => _host.ListPacks())
                });
                return;

            case "POST /v1/agent/activate":
            {
                var body = ReadJson(ctx.Request);
                var packId = GetString(body, "pack_id");
                if (string.IsNullOrWhiteSpace(packId))
                    throw new ApiException("bad_request", "pack_id is required", 400);
                WriteJson(ctx, 200, Run(() =>
                {
                    _host.ActivatePack(packId);
                    return (object)new Dictionary<string, object?>
                    {
                        ["pack_id"] = packId,
                        ["name"] = _host.AgentDisplayName
                    };
                }));
                return;
            }

            case "GET /v1/presence":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["form"] = _host.Form,
                    ["display"] = _host.DisplayDevice,
                    ["paused"] = _host.Paused,
                    ["companion_visible"] = _host.CompanionVisible,
                    ["volume"] = _host.VolumePercent,
                    ["audio_output"] = new Dictionary<string, object?>
                    {
                        ["mode"] = _host.AudioOutputMode,
                        ["device_id"] = _host.AudioDeviceId,
                        ["device_name"] = _host.AudioDeviceName,
                        ["fallback"] = _host.AudioFallback
                    }
                }));
                return;

            case "PUT /v1/presence":
            {
                var body = ReadJson(ctx.Request);
                var form = GetString(body, "form");
                var display = GetString(body, "display");
                bool? paused = GetBool(body, "paused");
                bool? companionVisible = GetBool(body, "companion_visible");
                int? volume = GetInt(body, "volume");
                var audioOutputMode = GetString(body, "audio_output_mode");
                if (form != null && form is not ("full" or "half" or "pet"))
                    throw new ApiException("bad_request", $"unknown form '{form}'", 400);
                if (volume != null && (volume < 0 || volume > AppSettings.MaxVolumePercent))
                    throw new ApiException("bad_request", "volume out of range 0..400", 400);
                if (audioOutputMode != null && audioOutputMode is not ("auto" or "default"))
                    throw new ApiException("bad_request", "audio_output_mode must be auto | default", 400);
                WriteJson(ctx, 200, Run(() =>
                {
                    _host.SetPresence(form, display, paused, volume, audioOutputMode);
                    if (companionVisible != null) _host.SetCompanionVisible(companionVisible.Value);
                    return (object)new Dictionary<string, object?>
                    {
                        ["form"] = _host.Form,
                        ["display"] = _host.DisplayDevice,
                        ["paused"] = _host.Paused,
                        ["companion_visible"] = _host.CompanionVisible,
                        ["volume"] = _host.VolumePercent,
                        ["audio_output"] = new Dictionary<string, object?>
                        {
                            ["mode"] = _host.AudioOutputMode,
                            ["device_id"] = _host.AudioDeviceId,
                            ["device_name"] = _host.AudioDeviceName,
                            ["fallback"] = _host.AudioFallback
                        }
                    };
                }));
                return;
            }

            case "GET /v1/presence/schedule":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["day_start"] = _host.DayStart,
                    ["night_start"] = _host.NightStart,
                    ["sunset_duration_seconds"] = _host.SunsetDurationSeconds
                }));
                return;

            case "PUT /v1/presence/schedule":
            {
                var body = ReadJson(ctx.Request);
                var dayStart = GetString(body, "day_start");
                var nightStart = GetString(body, "night_start");
                var sunset = GetInt(body, "sunset_duration_seconds");
                if (dayStart == null || nightStart == null || sunset == null)
                    throw new ApiException("bad_request",
                        "day_start, night_start and sunset_duration_seconds are required", 400);
                WriteJson(ctx, 200, Run(() =>
                {
                    _host.SetSchedule(dayStart, nightStart, sunset.Value);
                    return (object)new Dictionary<string, object?>
                    {
                        ["day_start"] = _host.DayStart,
                        ["night_start"] = _host.NightStart,
                        ["sunset_duration_seconds"] = _host.SunsetDurationSeconds
                    };
                }));
                return;
            }

            case "GET /v1/events":
                WriteJson(ctx, 200, new Dictionary<string, object?>
                {
                    ["events"] = Run(() => _host.ListEvents())
                });
                return;

            case "GET /v1/events/frequency":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["preset"] = _host.FrequencyPreset,
                    ["probability"] = _host.FrequencyProbability,
                    ["mean_interval_minutes"] = _host.FrequencyMeanIntervalMinutes
                }));
                return;

            case "PUT /v1/events/frequency":
            {
                var body = ReadJson(ctx.Request);
                var preset = GetString(body, "preset");
                var probability = GetDouble(body, "probability");
                var meanMinutes = GetDouble(body, "mean_interval_minutes");
                WriteJson(ctx, 200, Run(() =>
                {
                    _host.SetFrequency(preset ?? "medium", probability, meanMinutes);
                    return (object)new Dictionary<string, object?>
                    {
                        ["preset"] = _host.FrequencyPreset,
                        ["probability"] = _host.FrequencyProbability,
                        ["mean_interval_minutes"] = _host.FrequencyMeanIntervalMinutes
                    };
                }));
                return;
            }

            case "POST /v1/events/hold/release":
                WriteJson(ctx, 200, Run(() =>
                {
                    _host.ReleaseHold();
                    return (object)new Dictionary<string, object?>
                    {
                        ["released"] = true
                    };
                }));
                return;

            case "POST /v1/call/incoming":
                WriteJson(ctx, 202, Run(() => (object)new Dictionary<string, object?>
                {
                    ["accepted"] = true,
                    ["event_id"] = _host.IncomingCall(),
                    ["phase"] = _host.CurrentPhase ?? "sunset"
                }));
                return;

            case "POST /v1/call/ended":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["call_ended"] = true,
                    ["action"] = _host.EndCall()
                }));
                return;

            case "GET /v1/ready":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["ready"] = _host.RendererReady,
                    ["product"] = "AgentPresence",
                    ["version"] = _host.ProductVersion,
                    ["phase"] = _host.CurrentPhase ?? "sunset"
                }));
                return;

            case "POST /v1/events/preview":
            {
                var body = ReadJson(ctx.Request);
                var eventId = GetString(body, "event_id");
                if (string.IsNullOrWhiteSpace(eventId))
                    throw new ApiException("bad_request", "event_id is required", 400);
                WriteJson(ctx, 200, Run(() =>
                {
                    _host.PreviewEvent(eventId);
                    return (object)new Dictionary<string, object?>
                    {
                        ["accepted"] = true,
                        ["event_id"] = eventId
                    };
                }));
                return;
            }

            case "GET /v1/voice":
                WriteJson(ctx, 200, Run(() => (object)VoicePayload(_host.ActiveVoice)));
                return;

            case "PUT /v1/voice":
            {
                var body = ReadJson(ctx.Request);
                var voiceId = GetString(body, "voice_id");
                var enabled = GetBool(body, "enabled");
                if (string.IsNullOrWhiteSpace(voiceId) && enabled == null)
                    throw new ApiException("bad_request", "voice_id or enabled is required", 400);
                WriteJson(ctx, 200, Run(() =>
                {
                    if (enabled != null) _host.SetVoiceEnabled(enabled.Value);
                    if (!string.IsNullOrWhiteSpace(voiceId)) _host.SetVoice(voiceId);
                    return (object)VoicePayload(_host.ActiveVoice);
                }));
                return;
            }

            case "POST /v1/voice/speak":
            {
                // voice replies from the agentic system: either a JSON body
                // pointing at a local audio file, or raw audio bytes with an
                // audio/* content type (staged into the local inbox first)
                var ctype = ctx.Request.ContentType ?? "";
                var isRaw = ctype.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
                var audioPath = isRaw
                    ? StageRawAudio(ctx.Request, ctype)
                    : GetString(ReadJson(ctx.Request), "audio_path");
                if (string.IsNullOrWhiteSpace(audioPath))
                    throw new ApiException("bad_request",
                        "audio_path is required, or send raw audio bytes with an audio/* content type", 400);
                var ext = Path.GetExtension(audioPath).ToLowerInvariant();
                if (ext is not (".mp3" or ".wav" or ".m4a" or ".ogg" or ".webm" or ".flac"))
                    throw new ApiException("unsupported_audio",
                        $"audio format '{ext}' is not supported (mp3, wav, m4a, ogg, webm, flac)", 400);
                WriteJson(ctx, 202, Run(() =>
                {
                    var producer = ctx.Request.Headers["X-AP-Caption-Producer"] ?? "";
                    var captionId = ctx.Request.Headers["X-AP-Caption-Id"] ?? "";
                    if ((producer.Length > 0 || captionId.Length > 0) && _host is ICaptionHost guard &&
                        !guard.CanStartCaptionSpeech(producer, captionId))
                        throw new ApiException("caption_speech_stale", "This caption no longer owns speech output", 409);
                    var receipt = _host.Speak(audioPath);
                    if (_host is ICaptionHost captions)
                        captions.BindCaptionSpeech(ctx.Request.Headers["X-AP-Caption-Producer"] ?? "",
                            ctx.Request.Headers["X-AP-Caption-Id"] ?? "", receipt.SpeakId);
                    return receipt;
                }));
                return;
            }

            case "GET /v1/status":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["product"] = "AgentPresence",
                    ["version"] = _host.ProductVersion,
                    ["api_version"] = "v1",
                    ["uptime_seconds"] = Math.Round(_host.UptimeSeconds, 1),
                    ["pack_id"] = _host.ActivePackId,
                    ["phase"] = _host.CurrentPhase ?? "sunset",
                    ["form"] = _host.Form,
                    ["display"] = _host.DisplayDevice,
                    ["paused"] = _host.Paused,
                    ["volume"] = _host.VolumePercent,
                    ["audio_output"] = new Dictionary<string, object?>
                    {
                        ["mode"] = _host.AudioOutputMode,
                        ["device_id"] = _host.AudioDeviceId,
                        ["device_name"] = _host.AudioDeviceName,
                        ["fallback"] = _host.AudioFallback
                    },
                    ["event_playing"] = _host.EventPlaying,
                    ["hold"] = new Dictionary<string, object?>
                    {
                        ["active"] = _host.HoldActive,
                        ["event_id"] = _host.HoldEventId
                    },
                    ["renderer_ready"] = _host.RendererReady,
                    ["hashi"] = new Dictionary<string, object?>
                    {
                        ["configured"] = _host.HashiInstanceId.Length > 0,
                        ["instance_id"] = _host.HashiInstanceId,
                        ["agent_routing_owner"] = "hashi"
                    },
                    ["health"] = _host.RendererReady ? "ok" : "degraded"
                    ,
                    ["voice"] = new Dictionary<string, object?>
                    {
                        ["speaking"] = _host.VoiceSpeaking,
                        ["enabled"] = _host.ActiveVoice.Enabled
                    }
                }));
                return;

            case "GET /v1/clips":
                WriteJson(ctx, 200, Run(() => (object)new Dictionary<string, object?>
                {
                    ["scenes"] = _host.CurrentPhase == "simple"
                        ? new Dictionary<string, SceneSlotSummary> { ["simple"] = _host.SceneSlots[0] }
                        : new Dictionary<string, SceneSlotSummary>
                    {
                        ["day"] = _host.SceneSlots[0],
                        ["night"] = _host.SceneSlots[1],
                        ["sunset"] = _host.SceneSlots[2],
                        ["sunrise"] = _host.SceneSlots.ElementAtOrDefault(3) ?? new SceneSlotSummary()
                    },
                    ["events"] = _host.EventSlots,
                    ["voice"] = VoicePayload(_host.ActiveVoice)
                }));
                return;

            default:
                WriteError(ctx.Response, 404, "not_found", "no such endpoint");
                return;
        }
    }

    private Dictionary<string, object?> VoicePayload(VoiceSummary v) => new()
    {
        ["voice_id"] = v.VoiceId,
        ["default_voice"] = v.DefaultVoice,
        ["engine"] = v.Engine,
        ["enabled"] = v.Enabled,
        ["params"] = new Dictionary<string, double> { ["pitch"] = v.Pitch, ["rate"] = v.Rate },
        ["speaking"] = _host.VoiceSpeaking
    };

    private Dictionary<string, object?> PackNames(string packId) =>
        Run(() => _host.ListPacks())
            .Where(p => string.Equals(p.Id, packId, StringComparison.OrdinalIgnoreCase))
            .Select(p => (Dictionary<string, object?>)new Dictionary<string, object?>(p.Names
                .ToDictionary(kv => kv.Key, kv => (object?)kv.Value)))
            .FirstOrDefault() ?? new Dictionary<string, object?>();

    private static List<Dictionary<string, string>> EndpointList() => new()
    {
        new() { ["method"] = "GET", ["path"] = "/v1/capabilities" },
        new() { ["method"] = "GET", ["path"] = "/v1/agent" },
        new() { ["method"] = "GET", ["path"] = "/v1/agent/packs" },
        new() { ["method"] = "POST", ["path"] = "/v1/agent/activate" },
        new() { ["method"] = "GET", ["path"] = "/v1/hashi" },
        new() { ["method"] = "PUT", ["path"] = "/v1/hashi" },
        new() { ["method"] = "POST", ["path"] = "/v1/hashi/message-received" },
        new() { ["method"] = "GET", ["path"] = "/v1/presence" },
        new() { ["method"] = "PUT", ["path"] = "/v1/presence" },
        new() { ["method"] = "GET", ["path"] = "/v1/presence/schedule" },
        new() { ["method"] = "PUT", ["path"] = "/v1/presence/schedule" },
        new() { ["method"] = "GET", ["path"] = "/v1/events" },
        new() { ["method"] = "GET", ["path"] = "/v1/events/frequency" },
        new() { ["method"] = "PUT", ["path"] = "/v1/events/frequency" },
        new() { ["method"] = "POST", ["path"] = "/v1/events/{id}/trigger" },
        new() { ["method"] = "POST", ["path"] = "/v1/events/hold/release" },
        new() { ["method"] = "POST", ["path"] = "/v1/events/preview" },
        new() { ["method"] = "POST", ["path"] = "/v1/phone/start" },
        new() { ["method"] = "POST", ["path"] = "/v1/phone/end" },
        new() { ["method"] = "POST", ["path"] = "/v1/call/incoming" },
        new() { ["method"] = "POST", ["path"] = "/v1/call/ended" },
        new() { ["method"] = "POST", ["path"] = "/v1/call/video/start" },
        new() { ["method"] = "GET", ["path"] = "/v1/call/video/reference" },
        new() { ["method"] = "GET", ["path"] = "/v1/call/video/status" },
        new() { ["method"] = "POST", ["path"] = "/v1/call/video/media" },
        new() { ["method"] = "POST", ["path"] = "/v1/call/video/commit" },
        new() { ["method"] = "POST", ["path"] = "/v1/call/video/interrupt" },
        new() { ["method"] = "POST", ["path"] = "/v1/call/video/end" },
        new() { ["method"] = "GET", ["path"] = "/v1/ready" },
        new() { ["method"] = "GET", ["path"] = "/v1/voice" },
        new() { ["method"] = "PUT", ["path"] = "/v1/voice" },
        new() { ["method"] = "POST", ["path"] = "/v1/voice/speak" },
        new() { ["method"] = "GET", ["path"] = "/v1/status" },
        new() { ["method"] = "GET", ["path"] = "/v1/clips" },
        new() { ["method"] = "WS", ["path"] = "/v1/ws" }
    };

    /// <summary>Stage a raw audio upload (audio/* content type) into the
    /// local inbox so the playback engine can serve it to the player.</summary>
    private string StageRawAudio(HttpListenerRequest req, string contentType)
    {
        var ext = contentType.ToLowerInvariant() switch
        {
            "audio/mpeg" => ".mp3",
            "audio/mp4" => ".m4a",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/ogg" => ".ogg",
            "audio/webm" => ".webm",
            "audio/flac" => ".flac",
            _ => ""
        };
        if (ext.Length == 0)
            throw new ApiException("unsupported_audio", $"content type '{contentType}' is not supported", 400);
        var dir = Path.Combine(AppSettings.AppDataDir, "voice-inbox");
        Directory.CreateDirectory(dir);
        // housekeeping: drop staged files older than a day
        try
        {
            foreach (var f in Directory.GetFiles(dir, "voice_*"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1))
                    File.Delete(f);
        }
        catch { }
        var path = Path.Combine(dir, $"voice_{DateTime.Now:yyyyMMdd_HHmmss_fff}{ext}");
        using (var fs = File.Create(path))
            req.InputStream.CopyTo(fs);
        if (new FileInfo(path).Length == 0)
        {
            try { File.Delete(path); } catch { }
            throw new ApiException("audio_empty", "uploaded audio is empty", 400);
        }
        Logger.Info($"api: raw voice upload staged to {path}");
        return path;
    }

    // ---------------- helpers ----------------

    /// <summary>Run a host call on the UI thread (all WPF state lives there).</summary>
    private T Run<T>(Func<T> action)
    {
        if (_dispatcher.CheckAccess()) return action();
        return _dispatcher.Invoke(action);
    }

    private void Run(Action action) => Run<bool>(() => { action(); return true; });

    private static JsonDocument? ReadJson(HttpListenerRequest req)
    {
        if (!req.HasEntityBody) return null;
        try
        {
            using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
            return JsonDocument.Parse(reader.ReadToEnd());
        }
        catch
        {
            throw new ApiException("bad_request", "invalid JSON body", 400);
        }
    }

    private static string? GetString(JsonDocument? doc, string key) =>
        doc?.RootElement.TryGetProperty(key, out var v) == true && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static bool? GetBool(JsonDocument? doc, string key) =>
        doc?.RootElement.TryGetProperty(key, out var v) == true &&
        (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean()
            : null;

    private static int? GetInt(JsonDocument? doc, string key) =>
        doc?.RootElement.TryGetProperty(key, out var v) == true &&
        v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)
            ? i
            : null;

    private static double? GetDouble(JsonDocument? doc, string key) =>
        doc?.RootElement.TryGetProperty(key, out var v) == true &&
        v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? d
            : null;

    private static void WriteJson(HttpListenerContext ctx, int status, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOut));
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
    }

    private static void WriteError(HttpListenerResponse resp, int status, string code, string message)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { error = new { code, message } }));
        resp.StatusCode = status;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        resp.OutputStream.Write(bytes, 0, bytes.Length);
    }

    // ---------------- WebSocket signal plane ----------------

    private async Task HandleWebSocketAsync(HttpListenerContext ctx)
    {
        // token via ?token=... (clients cannot always set WS handshake headers)
        var token = ctx.Request.QueryString["token"] ?? ctx.Request.Headers["X-AP-Token"];
        if (!IsDirectLoopback(ctx.Request) &&
            (string.IsNullOrEmpty(token) ||
             !string.Equals(token, _token, StringComparison.Ordinal)))
        {
            ctx.Response.StatusCode = 401;
            try { ctx.Response.Close(); } catch { }
            return;
        }

        var filter = ctx.Request.QueryString["events"] ?? "";
        HttpListenerWebSocketContext wsCtx;
        try { wsCtx = await ctx.AcceptWebSocketAsync(null); }
        catch { return; }

        var client = new WsClient
        {
            Socket = wsCtx.WebSocket,
            Filters = ParseFilters(filter)
        };
        _clients[wsCtx.WebSocket] = client;

        try
        {
            await client.SendText(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = "hello",
                ["payload"] = new Dictionary<string, object?>
                {
                    ["product"] = "AgentPresence",
                    ["api_version"] = "v1",
                    ["pack_id"] = Run(() => _host.ActivePackId)
                }
            }));

            var buffer = new byte[4096];
            while (client.Socket.State == WebSocketState.Open)
            {
                var result = await client.Socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer), CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close) break;
                if (result.MessageType == WebSocketMessageType.Text)
                {
                    var text = Encoding.UTF8.GetString(buffer, 0, result.Count).Trim();
                    if (string.Equals(text, "pong", StringComparison.OrdinalIgnoreCase))
                        client.LastPong = DateTime.UtcNow;
                }
            }
        }
        catch { }
        finally
        {
            _clients.TryRemove(wsCtx.WebSocket, out _);
            try { client.Socket.Dispose(); } catch { }
        }
    }

    private static List<Regex> ParseFilters(string filter)
    {
        var list = new List<Regex>();
        foreach (var raw in filter.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = raw.Trim();
            if (f.Length == 0) continue;
            var pattern = "^" + Regex.Escape(f).Replace("\\*", ".*") + "$";
            try { list.Add(new Regex(pattern, RegexOptions.IgnoreCase)); } catch { }
        }
        return list;
    }

    private void OnPushed(string type, Dictionary<string, object?> payload)
    {
        foreach (var (socket, client) in _clients)
        {
            if (client.Filters.Count > 0 && !client.Filters.Any(f => f.IsMatch(type))) continue;
            if (socket.State != WebSocketState.Open) continue;
            var msg = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = type,
                ["ts"] = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
                ["payload"] = payload
            });
            _ = client.SendText(msg);
        }
    }

    private void Keepalive()
    {
        var now = DateTime.UtcNow;
        foreach (var (socket, client) in _clients.ToArray())
        {
            if ((now - client.LastPong).TotalSeconds > 60)
            {
                try { socket.Abort(); } catch { }
                _clients.TryRemove(socket, out _);
                continue;
            }
            if (socket.State != WebSocketState.Open) continue;
            _ = client.SendText("{\"type\":\"ping\"}");
        }
    }

    public void Dispose()
    {
        _running = false;
        PushBus.Pushed -= OnPushed;
        try { _pingTimer.Stop(); } catch { }
        try { _listener.Stop(); _listener.Close(); } catch { }
        foreach (var (socket, _) in _clients)
        {
            try { socket.Dispose(); } catch { }
        }
        _clients.Clear();
    }
}
