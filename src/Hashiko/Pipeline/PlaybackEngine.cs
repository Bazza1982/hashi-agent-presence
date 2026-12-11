using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Hashiko.Presence;

namespace Hashiko.Pipeline;

/// <summary>
/// Media playback pipeline built on a WebView2 (Chromium) surface.
///
/// Why not WPF MediaElement: on this machine's secondary display a freshly
/// opened MediaElement freezes on its first frame for ~7 s, blanks for ~3 s and
/// only then presents live frames — every new clip, every form, independent of
/// z-order, DPI, opacity or size. The same clips play instantly in a Chromium
/// surface, so the companion renders its video through a tiny HTML player:
///   · base slots   — three stacked &lt;video&gt; layers (day / night / sunset),
///     switched by playback of the phase, preloaded at startup.
///   · event slots  — two stacked &lt;video&gt; layers above the base; a clip is
///     preloaded into the idle slot and swapped in without touching the base.
///   · speak slot   — one dedicated &lt;video&gt; above the events: the
///     voice-reply visual. Its own audio track is muted; the real voice audio
///     (sent by the agentic system) is fetched over the same origin, decoded
///     into an AudioBufferSourceNode and played through the master chain.
///
/// One origin (https://assets.local) serves the player page and every clip of
/// the allowed pack roots through WebResourceRequested. Web Audio refuses
/// cross-origin media, and per-clip gain / ducking depends on Web Audio, so a
/// single origin is mandatory — this is also what makes extension packs (whose
/// clips live in a different directory than the base pack) playable with full
/// audio behaviour.
/// </summary>
public sealed partial class PlaybackEngine : IDisposable
{
    private readonly string _tag;
    private readonly WebView2 _view = new();
    private volatile string[] _roots = Array.Empty<string>();

    private bool _initStarted;
    private bool _ready;
    private bool _disposed;
    private bool _packReloadPending;
    private int _packReloadGeneration;

    private readonly string?[] _scenePath = new string?[4];
    private Packs.ResolvedFrameSequence? _sceneSequence, _speechSequence, _pendingSequence;
    private string? _bootMasterDay, _bootMasterNight, _bootMasterSunset;
    private string _agentDisplayName = "", _agentOnlineText = "", _agentLocation = "PLANET_EARTH";
    private EventClipRef? _bootGreetingDay, _bootGreetingNight;
    public bool BootGreetingActive { get; private set; }
    private int _phaseIndex = 1;
    private bool _phaseLoop = true;
    private string? _phaseToken;
    private Action? _phaseCompleted;

    private bool _eventPlaying;
    private string? _eventToken;
    private Action? _eventCompleted;

    private bool _holding;
    private string? _holdToken;

    private bool _pendingEvent;
    private string _pendingEventPath = "";
    private bool _pendingEventLoop;
    private double _pendingEventGain = 1.0;
    private bool _pendingEventDuck = true;
    private bool _pendingEventHold;
    private double _pendingEventHoldAt;
    private string? _pendingEventHoldLoopPath;
    private string _pendingEventToken = "";
    private Action? _pendingEventCompleted;

    private bool _speakPlaying;
    private string? _speakToken;
    private Action? _speakCompleted;

    /// <summary>Audio file currently reachable under the virtual
    /// https://assets.local/__voice/audio path (one voice at a time).</summary>
    private string? _voiceAudioPath;

    /// <summary>Preloaded speak part paths (voice.json speak section,
    /// split into intro/loop/outro by scripts/prepare_voice_clips.py).</summary>
    private string? _speakDayIntro, _speakDayLoop, _speakDayOutro;
    private string? _speakNightIntro, _speakNightLoop, _speakNightOutro;

    private double _volume = 1.0;
    private string _viewport = "full";
    private string _audioMode = "auto";
    private string _audioEndpointId = "";
    private string _audioEndpointName = "";
    private string _restoreDefaultId = "";
    private bool _systemDefaultSwitched;

    /// <summary>True while this process holds the system default at a monitor endpoint.</summary>
    public bool SystemDefaultSwitched => _systemDefaultSwitched;

    /// <summary>The endpoint this engine last switched the system default to ("" when none).</summary>
    public string AudioEndpointId => _audioEndpointId;

    private CoreWebView2Environment? _env;
    private readonly string _userDataDir =
        Path.Combine(AppSettings.AppDataDir, "webview");

    /// <summary>Host this element inside the DC window.</summary>
    public Grid Host { get; } = new();

    /// <summary>Raised when an event clip finished playing (token = id#seq).</summary>
    public event Action<string>? EventClipEnded;

    /// <summary>Raised when an event clip could not be opened.</summary>
    public event Action<string, string>? EventClipFailed;

    /// <summary>Raised when a playing event clip was displaced by a newer one.</summary>
    public event Action<string>? EventClipDisplaced;

    /// <summary>Raised when an end-hold clip froze its last frame on stage.</summary>
    public event Action<string>? EventHoldStarted;

    /// <summary>Raised when a frozen last-frame hold left the stage.</summary>
    public event Action<string>? EventHoldReleased;

    /// <summary>Actual frame progress of the optional silent end-hold loop.</summary>
    public event Action<string, string>? EventHoldLoopState;

    /// <summary>Raised when a voice reply finished (token, reason:
    /// completed | interrupted | failed).</summary>
    public event Action<string, string>? SpeakEnded;

    /// <summary>Raised when a voice reply could not start or its audio failed.</summary>
    public event Action<string, string>? SpeakFailed;

    /// <summary>True while an event clip is on stage.</summary>
    public bool IsEventPlaying => _eventPlaying;

    /// <summary>True while an end-hold clip's frozen last frame is on stage.</summary>
    public bool IsHolding => _holding;

    /// <summary>True while a voice reply is on stage.</summary>
    public bool SpeakPlaying => _speakPlaying;
    public event Action<bool>? SpeakPlayingChanged;
    public event Action<string, double>? SpeakAudioProgress;
    public string CurrentSpeakId => _speakToken ?? "";

    private void SetSpeakPlaying(bool playing)
    {
        if (_speakPlaying == playing) return;
        _speakPlaying = playing;
        SpeakPlayingChanged?.Invoke(playing);
    }

    /// <summary>Token of the clip whose last frame is frozen (null if none).</summary>
    public string? HoldToken => _holdToken;

    /// <summary>True once the embedded web player signalled ready.</summary>
    public bool Ready => _ready;

    /// <summary>Still-image fallback is a MediaElement concept; kept for API
    /// compatibility and always false with the web renderer.</summary>
    public bool IsStillFallback => false;

    public PlaybackEngine(string tag)
    {
        _tag = tag;
        try { _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x05, 0x08, 0x05); } catch { }
        Host.Children.Add(_view);
        Host.Loaded += (_, _) =>
        {
            if (_initStarted) return;
            _initStarted = true;
            _ = InitAsync();
        };
        _view.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess)
                Logger.Error($"{_tag}: web player init failed: {e.InitializationException?.Message}");
        };
    }

    private async Task InitAsync()
    {
        try
        {
            Directory.CreateDirectory(_userDataDir);

            var options = new CoreWebView2EnvironmentOptions(
                "--autoplay-policy=no-user-gesture-required " +
                "--force-color-profile=srgb " +
                "--disable-features=CalculateNativeWinOcclusion " +
                "--disable-background-timer-throttling " +
                "--disable-renderer-backgrounding");
            var env = await CoreWebView2Environment.CreateAsync(null, _userDataDir, options);
            _env = env;
            await _view.EnsureCoreWebView2Async(env);

            var core = _view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.WebMessageReceived += OnWebMessage;

            // The player page selects its audio sink (AudioContext.setSinkId),
            // which needs the Chromium "speaker-selection" permission. That
            // permission has no dedicated WebView2 enum value yet and arrives
            // as UnknownPermission. Everything served on assets.local is our
            // own embedded player page, so grant unknown requests from that
            // origin; microphone is granted for device-label based matching.
            core.PermissionRequested += (_, pe) =>
            {
                var uri = pe.Uri ?? "";
                var own = uri.StartsWith("https://assets.local", StringComparison.OrdinalIgnoreCase);
                var allow = own && (pe.PermissionKind is CoreWebView2PermissionKind.Microphone
                    or CoreWebView2PermissionKind.UnknownPermission);
                pe.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                Logger.Info($"{_tag}: permission {pe.PermissionKind} from {uri} -> {(allow ? "allow" : "deny")}");
            };

            // One origin serves the player page and every clip of every
            // allowed pack root (see class docs).
            core.AddWebResourceRequestedFilter("https://assets.local/*",
                CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;

            _view.NavigationStarting += (_, _) =>
            {
                _ready = false;
                _liveSurfaceVisible = false;
                _genericStageVisible = false; _genericWatching = false;
                ReconcileResourceMonitor();
            };
            core.Navigate("https://assets.local/player.html");
            _view.NavigationCompleted += (_, _) => MakeSurfaceInputTransparent();
            MakeSurfaceInputTransparent();
            // Chromium may recreate its child window (navigation, GPU reset);
            // keep the DC's own hit-testing in charge.
            var inputTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            inputTimer.Tick += (_, _) => MakeSurfaceInputTransparent();
            inputTimer.Start();
            _inputTimer = inputTimer;
            Logger.Info($"{_tag}: web player initialised");
        }
        catch (Exception ex)
        {
            Logger.Error($"{_tag}: web player init failed: {ex.Message}");
        }
    }

    private System.Windows.Threading.DispatcherTimer? _inputTimer;

    /// <summary>
    /// The WebView2 child HWND would swallow every click. Disable its input so
    /// mouse messages fall through to the DC window, which then applies its own
    /// hit-testing (click-through in Full/Half, drag in Pet).
    /// </summary>
    private void MakeSurfaceInputTransparent()
    {
        try
        {
            var win = Window.GetWindow(_view);
            if (win == null) return;
            var parent = new WindowInteropHelper(win).Handle;
            if (parent == IntPtr.Zero) return;
            DisableChromiumInput(parent, 0);
        }
        catch { }
    }

    /// <summary>Chromium nests its HWNDs under an HwndHost "Static" window.</summary>
    private static void DisableChromiumInput(IntPtr parent, int depth)
    {
        if (depth > 4) return;
        var child = Native.GetFirstChild(parent);
        while (child != IntPtr.Zero)
        {
            var cls = Native.GetWindowClassName(child);
            if (cls.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("Chrome_RenderWidgetHost", StringComparison.OrdinalIgnoreCase))
                Native.DisableChildInput(child);
            DisableChromiumInput(child, depth + 1);
            child = Native.GetNextChild(parent, child);
        }
    }

    private static string LoadPlayerHtml()
    {
        var asm = typeof(PlaybackEngine).Assembly;
        var name = "Hashiko.Pipeline.player.html";
        using var stream = asm.GetManifestResourceStream(name);
        if (stream == null) throw new InvalidOperationException("player.html resource missing");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var html = reader.ReadToEnd();
        using var frames = asm.GetManifestResourceStream("Hashiko.Pipeline.image-sequence.js")
            ?? throw new InvalidOperationException("image-sequence.js resource missing");
        using var frameReader = new StreamReader(frames, Encoding.UTF8);
        using var surface = asm.GetManifestResourceStream("Hashiko.Pipeline.live-surface.js")
            ?? throw new InvalidOperationException("live-surface.js resource missing");
        using var surfaceReader = new StreamReader(surface, Encoding.UTF8);
        using var widget = asm.GetManifestResourceStream("Hashiko.Pipeline.calendar-weather.js")
            ?? throw new InvalidOperationException("calendar-weather.js resource missing");
        using var widgetReader = new StreamReader(widget, Encoding.UTF8);
        using var resources = asm.GetManifestResourceStream("Hashiko.Pipeline.system-resources.js")
            ?? throw new InvalidOperationException("system-resources.js resource missing");
        using var resourceReader = new StreamReader(resources, Encoding.UTF8);
        using var windowStyle = asm.GetManifestResourceStream("Hashiko.Pipeline.window-projection.css")
            ?? throw new InvalidOperationException("window-projection.css resource missing");
        using var styleReader = new StreamReader(windowStyle, Encoding.UTF8);
        return html.Replace("/* IMAGE_SEQUENCE_RUNTIME */", frameReader.ReadToEnd())
            .Replace("/* LIVE_SURFACE_STYLE */", styleReader.ReadToEnd())
            .Replace("/* LIVE_SURFACE_RUNTIME */", surfaceReader.ReadToEnd() + "\n" + widgetReader.ReadToEnd() + "\n" + resourceReader.ReadToEnd());
    }

    /// <summary>
    /// Update the media roots the page may read. Order = lookup priority
    /// (extension pack → base pack → built-in default pack).
    /// </summary>
    public void SetAllowedRoots(IEnumerable<string> roots)
    {
        _roots = roots
            .Where(r => !string.IsNullOrEmpty(r))
            .Select(r => { try { return Path.GetFullPath(r); } catch { return ""; } })
            .Where(r => r.Length > 0 && Directory.Exists(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Logger.Info($"{_tag}: media roots -> [{string.Join("; ", _roots)}]");
    }

    /// <summary>Re-load the player page so it picks up a new pack's roots.</summary>
    public void ReloadForPack()
    {
        if (!_ready || _disposed) return;
        var generation = ++_packReloadGeneration;
        _packReloadPending = true;
        Send($"hashiko.preparePackReload({generation})");
        _ = NavigatePackReloadAfterTimeoutAsync(generation);
    }

    private async Task NavigatePackReloadAfterTimeoutAsync(int generation)
    {
        await Task.Delay(1000).ConfigureAwait(false);
        if (_disposed) return;
        await _view.Dispatcher.InvokeAsync(() => NavigatePackReload(generation, "timeout"));
    }

    private void NavigatePackReload(int generation, string reason)
    {
        if (_disposed || !_packReloadPending || generation != _packReloadGeneration) return;
        _packReloadPending = false;
        try
        {
            var core = _view.CoreWebView2 ?? throw new InvalidOperationException("WebView is not initialised");
            Logger.Info($"{_tag}: pack reload surface {reason}; navigating generation={generation}");
            core.Navigate("https://assets.local/player.html");
        }
        catch (Exception ex)
        {
            _ready = true;
            Send("hashiko.cancelPackReload()");
            Logger.Warn($"{_tag}: pack reload failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Serve every https://assets.local/* request from memory or the allowed
    /// pack roots. Streaming the bytes ourselves keeps every clip on the
    /// player page's origin, which Web Audio requires for per-clip gain and
    /// ducking. The fixed virtual path __voice/audio serves the currently
    /// staged voice audio file, wherever it lives on disk.
    /// </summary>
    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var uri = new Uri(e.Request.Uri);
            var rel = Uri.UnescapeDataString(uri.AbsolutePath)
                .TrimStart('/')
                .Replace('/', Path.DirectorySeparatorChar);

            byte[]? bytes = null;
            var contentType = "application/octet-stream";
            if (string.Equals(rel, "player.html", StringComparison.OrdinalIgnoreCase))
            {
                bytes = Encoding.UTF8.GetBytes(LoadPlayerHtml());
                contentType = "text/html; charset=utf-8";
            }
            else if (rel.Equals("__voice" + Path.DirectorySeparatorChar + "audio",
                         StringComparison.OrdinalIgnoreCase))
            {
                var vp = _voiceAudioPath;
                if (!string.IsNullOrEmpty(vp) && File.Exists(vp))
                {
                    bytes = File.ReadAllBytes(vp);
                    contentType = ContentTypeFor(vp);
                }
            }
            else if (rel.StartsWith("__call" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                var name = rel.Substring(7);
                if (_callVideoMedia.TryGetValue(name, out var media) && File.Exists(media))
                {
                    bytes = File.ReadAllBytes(media);
                    contentType = "video/mp4";
                }
            }
            else
            {
                foreach (var root in _roots)
                {
                    var full = Path.Combine(root, rel);
                    if (!File.Exists(full)) continue;
                    bytes = File.ReadAllBytes(full);
                    contentType = ContentTypeFor(full);
                    break;
                }
            }

            // the EventArgs.Response object is null until assigned in this
            // SDK version: always construct the response explicitly
            if (bytes == null)
            {
                e.Response = _env?.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            // The speaker-selection permissions policy governs whether the page may
            // enumerate and select non-default audio output devices; WebView2 hosts
            // send no policy headers by default, so declare it explicitly.
            var extra = contentType == "text/html; charset=utf-8"
                ? "\nPermissions-Policy: speaker-selection=(self)"
                : "";
            var headers = $"Content-Type: {contentType}\nCache-Control: no-cache\nAccess-Control-Allow-Origin: *" + extra + "";
            e.Response = _env?.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", headers);
        }
        catch (Exception ex)
        {
            Logger.Warn($"{_tag}: web resource serve failed: {ex}");
            try { e.Response = _env?.CreateWebResourceResponse(null, 500, "Error", ""); } catch { }
        }
    }

    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        ".flac" => "audio/flac",
        ".json" => "application/json",
        _ => "application/octet-stream"
    };

    /// <summary>
    /// Append a cache-busting version to a clip URL. Replaced clips could
    /// otherwise be served from a stale (or truncated) HTTP cache entry and
    /// fail with "no supported source". A per-file last-write tick makes every
    /// new file a new URL and never reuses old cached bytes.
    /// </summary>
    private static string CacheBust(string url, string path)
    {
        try { return url + "?v=" + File.GetLastWriteTimeUtc(path).Ticks; }
        catch { return url; }
    }

    private string ToUrl(string path)
    {
        var full = Path.GetFullPath(path);

        // longest matching root wins (a pack may nest inside another tree)
        string? bestRoot = null;
        foreach (var kv in _roots)
        {
            if (full.StartsWith(kv + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                (bestRoot == null || kv.Length > bestRoot.Length))
            {
                bestRoot = kv;
            }
        }
        if (bestRoot == null) return full;
        var rel = full.Substring(bestRoot.Length).TrimStart('\\').Replace('\\', '/');
        return CacheBust(new Uri(new Uri("https://assets.local/"), rel).AbsoluteUri, full);
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? type = null, token = null, detail = null;
        try
        {
            // the page posts a JSON *string*, so WebMessageAsJson is a quoted
            // string rather than an object; read the raw string first
            string? payload = null;
            try { payload = e.TryGetWebMessageAsString(); } catch { }
            if (string.IsNullOrEmpty(payload)) payload = e.WebMessageAsJson;
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.TryGetProperty("type", out var t)) type = t.GetString();
            if (root.TryGetProperty("token", out var k)) token = k.GetString();
            if (root.TryGetProperty("detail", out var d)) detail = d.GetString();
        }
        catch (Exception ex)
        {
            Logger.Warn($"{_tag}: web message parse failed: {ex.Message}");
            return;
        }

        switch (type)
        {
            case "ready":
                _ready = true;
                Logger.Info($"{_tag}: web player ready");
                PushPresentationVisibility();
                PushAgentIdentity();
                PushViewport();
                PushScenes();
                PushLiveSurface();
                PushBootMasters();
                PushBootGreetings();
                PushPhase();
                PushSpeakClip(_phaseIndex == 0 ? Phase.Day : Phase.Night);
                PushPendingEvent();
                PushVolume();
                PushAudioRoute();
                break;

            case "generic-pip-stage":
                try
                {
                    using var stage = JsonDocument.Parse(detail ?? "{}");
                    _genericStageVisible = stage.RootElement.GetProperty("visible").GetBoolean();
                    ReconcileResourceMonitor();
                }
                catch { }
                break;

            case "livesurface":
                try
                {
                    using var state = JsonDocument.Parse(detail ?? "{}");
                    var action = state.RootElement.GetProperty("event").GetString();
                    if (action == "resumed") _liveSurfaceVisible = true;
                    if (action == "suspended") _liveSurfaceVisible = false;
                    ReconcileResourceMonitor();
                }
                catch { }
                break;

            case "ended":
                HandleEventEnded(token ?? "");
                break;

            case "packreloadsurface":
                if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var generation))
                    NavigatePackReload(generation, detail ?? "painted");
                else
                    Logger.Warn($"{_tag}: invalid pack reload surface generation: {token}");
                break;

            case "boot":
                Logger.Info($"{_tag}: boot {detail}");
                break;

            case "bootgreeting":
                BootGreetingActive = detail?.StartsWith("started", StringComparison.Ordinal) == true;
                Logger.Info($"{_tag}: boot greeting {detail}");
                break;

            case "holdstate":
                Logger.Info($"{_tag}: hold frame state {token}: {detail}");
                break;

            case "holdloop":
                if (_holding && token == _holdToken)
                    EventHoldLoopState?.Invoke(token ?? "", detail ?? "{}");
                break;

            case "hold":
                HandleEventHold(token ?? "");
                break;

            case "failed":
                if (!string.IsNullOrEmpty(token) && token == _phaseToken)
                {
                    var completed = _phaseCompleted;
                    _phaseCompleted = null;
                    _phaseToken = null;
                    Logger.Warn($"{_tag}: transition failed; falling back to loop: {detail}");
                    completed?.Invoke();
                    break;
                }
                HandleEventFailed(token ?? "", detail ?? "");
                break;

            case "retry":
                Logger.Info($"{_tag}: event media retry {token}: {detail}");
                break;

            case "http":
                Logger.Info($"{_tag}: event http probe {token}: {detail}");
                break;

            case "phaseEnded":
                if (token != null && token == _phaseToken)
                {
                    var cb = _phaseCompleted;
                    _phaseCompleted = null;
                    _phaseToken = null;
                    cb?.Invoke();
                }
                break;

            case "callvideo":
                CallVideoMessage?.Invoke(token ?? "", detail ?? "{}");
                break;

            case "voiceended":
                HandleSpeakEnded(token ?? "", detail ?? "completed");
                break;

            case "voicefailed":
                HandleSpeakFailed(token ?? "", detail ?? "");
                break;

            case "voiceprogress":
                if (token == _speakToken && double.TryParse(detail, NumberStyles.Float, CultureInfo.InvariantCulture, out var position) && position > 0)
                    SpeakAudioProgress?.Invoke(token ?? "", position);
                break;

            case "voicespeak":
                Logger.Info($"{_tag}: speak {token}: {detail}");
                break;

            case "imageerror":
                Logger.Warn($"{_tag}: image presentation: {detail}");
                break;
            case "imageaudio":
                Logger.Info($"{_tag}: image sound: {detail}");
                break;
            case "audio":
                Logger.Info($"{_tag}: audio {detail}");
                break;
            case "audioroute":
                Logger.Info($"{_tag}: audio route report {detail}");
                break;
        }
    }

    private void HandleEventEnded(string token)
    {
        if (string.IsNullOrEmpty(token)) return;
        if (token == _eventToken)
        {
            _eventPlaying = false;
            _eventToken = null;
            var cb = _eventCompleted;
            _eventCompleted = null;
            Logger.Info($"{_tag}: event clip ended: {token}");
            EventClipEnded?.Invoke(token);
            cb?.Invoke();
        }
        else if (_holding && token == _holdToken)
        {
            // the frozen frame was displaced by a newer clip
            _holding = false;
            _holdToken = null;
            Logger.Info($"{_tag}: hold displaced: {token}");
            EventHoldReleased?.Invoke(token);
        }
        else
        {
            // displaced by a newer clip
            Logger.Info($"{_tag}: event clip displaced: {token}");
            EventClipDisplaced?.Invoke(token);
        }
    }

    private void HandleEventHold(string token)
    {
        if (string.IsNullOrEmpty(token) || token != _eventToken) return;
        _eventPlaying = false;
        _eventToken = null;
        _holding = true;
        _holdToken = token;
        Logger.Info($"{_tag}: event hold (last frame frozen): {token}");
        EventHoldStarted?.Invoke(token);
    }

    private void HandleEventFailed(string token, string detail)
    {
        if (!string.IsNullOrEmpty(token) && token == _eventToken)
        {
            _eventPlaying = false;
            _eventToken = null;
            _eventCompleted = null;
        }
        Logger.Warn($"{_tag}: event clip failed: {token} ({detail})");
        if (!string.IsNullOrEmpty(token)) EventClipFailed?.Invoke(token, detail);
    }

    private void HandleSpeakEnded(string token, string reason)
    {
        if (string.IsNullOrEmpty(token) || token != _speakToken) return;
        SetSpeakPlaying(false);
        _speakToken = null;
        var cb = _speakCompleted;
        _speakCompleted = null;
        Logger.Info($"{_tag}: speak ended: {token} ({reason})");
        SpeakEnded?.Invoke(token, reason);
        cb?.Invoke();
    }

    private void HandleSpeakFailed(string token, string detail)
    {
        if (string.IsNullOrEmpty(token)) return;
        if (token == _speakToken)
        {
            SetSpeakPlaying(false);
            _speakToken = null;
            _speakCompleted = null;
        }
        Logger.Warn($"{_tag}: speak failed: {token} ({detail})");
        SpeakFailed?.Invoke(token, detail);
    }

    // ---------------- base (scene) pipeline ----------------

    private static int IndexFor(Phase p) => p switch { Phase.Day or Phase.Simple => 0, Phase.Sunset => 2, Phase.Sunrise => 3, _ => 1 };

    /// <summary>Preload the three ambient scene clips; the layers stay loaded.</summary>
    public void SetSceneClips(IClipSource source)
    {
        Array.Clear(_scenePath);
        var simple = source.GetScene(Phase.Simple);
        _sceneSequence = simple?.ImageSequence;
        _speechSequence = (source as PackSceneSource)?.SpeechSequence;
        SetLiveSurface((source as PackSceneSource)?.LiveSurface);
        if (simple?.Exists == true)
        {
            _scenePath[0] = simple.Path;
            PushScenes();
            return;
        }
        var phases = new[] { Phase.Day, Phase.Night, Phase.Sunset, Phase.Sunrise };
        for (var i = 0; i < phases.Length; i++)
        {
            var clip = source.GetScene(phases[i]);
            _scenePath[IndexFor(phases[i])] = clip?.Exists == true ? clip.Path : null;
        }
        PushScenes();
    }

    private void PushScenes()
    {
        if (!_ready) return;
        if (_sceneSequence != null)
        {
            Send($"hashiko.setImageScene({JsonSerializer.Serialize(FramePayload(_sceneSequence))}," +
                 $"{JsonSerializer.Serialize(FramePayload(_speechSequence))})");
            return;
        }
        for (var i = 0; i < _scenePath.Length; i++)
        {
            var path = _scenePath[i];
            if (string.IsNullOrEmpty(path)) continue;
            Send($"hashiko.setScene({i},{JsonSerializer.Serialize(ToUrl(path))})");
        }
        Logger.Info($"{_tag}: scene clips registered");
    }

    /// <summary>Keep the current localized identity across player reloads.</summary>
    public void SetAgentIdentity(string name, string onlineText, string? location = null)
    {
        _agentDisplayName = name;
        _agentOnlineText = onlineText;
        _agentLocation = string.IsNullOrWhiteSpace(location) ? "PLANET_EARTH" : location.Trim();
        PushAgentIdentity();
    }

    private void PushAgentIdentity()
    {
        if (!_ready) return;
        PushLiveSurfaceLocale();
        Send($"hashiko.setProductIdentity({JsonSerializer.Serialize(Loc.T("app.title"))})");
        Send($"hashiko.setAgentIdentity({JsonSerializer.Serialize(_agentDisplayName)}," +
             $"{JsonSerializer.Serialize(_agentOnlineText)},{JsonSerializer.Serialize(_agentLocation)})");
    }

    /// <summary>
    /// Register the scene master stills for the boot animation. Each master
    /// equals the first frame of the corresponding loop clip. The renderer
    /// keeps it until the initial greeting (or the loop, for other packs)
    /// actually presents a frame.
    /// </summary>
    public void SetBootMasters(IClipSource source)
    {
        try { _bootMasterDay = source.GetStill(Phase.Simple) ?? source.GetStill(Phase.Day); } catch { _bootMasterDay = null; }
        try { _bootMasterNight = source.GetStill(Phase.Night); } catch { _bootMasterNight = null; }
        try { _bootMasterSunset = source.GetStill(Phase.Sunset); } catch { _bootMasterSunset = null; }
        PushBootMasters();
    }

    private void PushBootMasters()
    {
        if (!_ready) return;
        Send($"hashiko.setMasters({JsonSerializer.Serialize(MasterUrl(_bootMasterDay))}," +
             $"{JsonSerializer.Serialize(MasterUrl(_bootMasterNight))}," +
             $"{JsonSerializer.Serialize(MasterUrl(_bootMasterSunset))})");
    }

    /// <summary>Reuse declared event paths and gains; greeting is a startup-only slot.</summary>
    public void SetBootGreetings(EventClipRef? day, EventClipRef? night)
    {
        _bootGreetingDay = day;
        _bootGreetingNight = night;
        BootGreetingActive = day != null || night != null;
        PushBootGreetings();
    }

    private void PushBootGreetings()
    {
        if (!_ready) return;
        object? Payload(EventClipRef? clip) => clip == null ? null :
            new { url = clip.ImageSequence == null ? MasterUrl(clip.Path) : "", gain = clip.AudioGain,
                sequence = FramePayload(clip.ImageSequence) };
        Send($"hashiko.setBootGreetings({JsonSerializer.Serialize(Payload(_bootGreetingDay))}," +
             $"{JsonSerializer.Serialize(Payload(_bootGreetingNight))})");
    }

    private string MasterUrl(string? path) =>
        string.IsNullOrEmpty(path) || !File.Exists(path) ? "" : ToUrl(path);

    /// <summary>Play a phase loop (day/night) or the play-once sunset transition.</summary>
    public void PlayPhase(Phase phase, Action? onceCompleted = null)
    {
        _phaseIndex = IndexFor(phase);
        _phaseLoop = phase is not (Phase.Sunset or Phase.Sunrise);
        _phaseCompleted = onceCompleted;
        _phaseToken = !_phaseLoop ? $"phase.{phase.ToString().ToLowerInvariant()}.{DateTime.Now.Ticks}" : null;
        if (!_phaseLoop && string.IsNullOrEmpty(_scenePath[_phaseIndex]))
        {
            Logger.Warn($"{_tag}: optional transition {phase} unavailable; completing to its loop");
            _phaseCompleted = null;
            _phaseToken = null;
            onceCompleted?.Invoke();
            return;
        }
        Logger.Info($"{_tag}: PlayPhase {phase} loop={_phaseLoop}");
        PushPhase();
        PushSpeakClip(phase);
    }

    private void PushPhase()
    {
        if (!_ready) return;
        Send($"hashiko.playPhase({_phaseIndex},{(_phaseLoop ? "true" : "false")}," +
             $"{JsonSerializer.Serialize(_phaseToken ?? "")})");
    }

    // ---------------- event pipeline ----------------

    /// <summary>
    /// Queue an event clip for playback above the base loop. Returns false when
    /// the clip file is missing.
    /// </summary>
    public bool PlayEvent(Clip clip, string token, Action? onCompleted = null)
    {
        if (!clip.Exists)
        {
            Logger.Warn($"{_tag}: event clip missing: {clip.Id} {clip.Path}");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(clip.HoldLoopPath) &&
            (!clip.HoldOnEnd || clip.Loop || !File.Exists(clip.HoldLoopPath)))
        {
            Logger.Warn($"{_tag}: invalid event hold loop: {clip.HoldLoopPath}");
            return false;
        }
        _eventPlaying = true;
        _eventToken = token;
        _eventCompleted = onCompleted;

        var gain = Math.Clamp(clip.Volume, 0.0, 4.0);
        var duck = clip.DuckBase;
        var hold = clip.HoldOnEnd;
        var holdAt = clip.HoldAt;

        // a new clip always takes the stage: end a frozen hold first
        if (_holding) ReleaseHold();

        if (_ready)
        {
            if (clip.ImageSequence != null) SendFrameEvent(clip.ImageSequence, token, gain, duck);
            else SendEvent(clip.Path, clip.Loop, token, gain, duck, hold, holdAt, clip.HoldLoopPath);
        }
        else
        {
            _pendingEvent = true;
            _pendingSequence = clip.ImageSequence;
            _pendingEventPath = clip.Path;
            _pendingEventLoop = clip.Loop;
            _pendingEventGain = gain;
            _pendingEventDuck = duck;
            _pendingEventHold = hold;
            _pendingEventHoldAt = holdAt;
            _pendingEventHoldLoopPath = clip.HoldLoopPath;
            _pendingEventToken = token;
            _pendingEventCompleted = onCompleted;
        }
        return true;
    }

    private void SendEvent(string path, bool loop, string token, double gain, bool duck,
        bool hold, double holdAt = 0.0, string? holdLoopPath = null)
    {
        Send($"hashiko.playEvent({JsonSerializer.Serialize(ToUrl(path))}," +
             $"{(loop ? "true" : "false")},{JsonSerializer.Serialize(token)}," +
             $"{gain.ToString(CultureInfo.InvariantCulture)}," +
             $"{(duck ? "true" : "false")},{(hold ? "true" : "false")}," +
             $"{holdAt.ToString(CultureInfo.InvariantCulture)}," +
             $"{JsonSerializer.Serialize(string.IsNullOrWhiteSpace(holdLoopPath) ? null : ToUrl(holdLoopPath))})");
    }

    private void PushPendingEvent()
    {
        if (!_pendingEvent || !_ready) return;
        _pendingEvent = false;
        Logger.Info($"{_tag}: pending event goes on stage: {_pendingEventToken}");
        if (_pendingSequence != null)
            SendFrameEvent(_pendingSequence, _pendingEventToken, _pendingEventGain, _pendingEventDuck);
        else SendEvent(_pendingEventPath, _pendingEventLoop, _pendingEventToken,
            _pendingEventGain, _pendingEventDuck, _pendingEventHold, _pendingEventHoldAt, _pendingEventHoldLoopPath);
        _pendingSequence = null;
    }

    /// <summary>End an end-hold freeze: the frozen frame leaves the stage
    /// and the ambient base loop takes over again.</summary>
    public void ReleaseHold()
    {
        if (!_holding) return;
        _holding = false;
        var token = _holdToken;
        _holdToken = null;
        Send("hashiko.releaseHold()");
        Logger.Info($"{_tag}: hold released: {token}");
        if (!string.IsNullOrEmpty(token)) EventHoldReleased?.Invoke(token);
    }

    /// <summary>Stop the currently playing event clip (e.g. on pause).
    /// A presentation takeover reports interruption instead of completion.</summary>
    public void StopEvent(bool interrupted = false)
    {
        if (_holding)
        {
            _holding = false;
            var htok = _holdToken;
            _holdToken = null;
            Send("hashiko.releaseHold()");
            if (!string.IsNullOrEmpty(htok)) EventHoldReleased?.Invoke(htok);
        }
        if (!_eventPlaying) return;
        var token = _eventToken;
        var cb = _eventCompleted;
        _eventPlaying = false;
        _eventToken = null;
        _eventCompleted = null;
        Send("hashiko.stopEvent()");
        if (!string.IsNullOrEmpty(token))
        {
            if (interrupted) EventClipDisplaced?.Invoke(token);
            else
            {
                EventClipEnded?.Invoke(token);
                cb?.Invoke();
            }
        }
    }

    /// <summary>Pause/resume the ambient base loop while an event clip is on stage.</summary>
    public void PauseBase(bool pause)
    {
        _liveSurfacePaused = pause;
        if (pause) _liveSurfaceVisible = false;
        ReconcileResourceMonitor();
        Send($"hashiko.pauseBase({(pause ? "true" : "false")})");
    }

    // ---------------- speak pipeline ----------------

    /// <summary>Register the pack's speak parts (voice.json speak section,
    /// zero-seek intro/loop/outro) so the player can preload the current
    /// phase's three elements. A reply then never pays the fresh-open stall
    /// this machine shows on new clips.</summary>
    public void SetSpeakClips(string? dayIntro, string? dayLoop, string? dayOutro,
        string? nightIntro, string? nightLoop, string? nightOutro)
    {
        _speakDayIntro = dayIntro;
        _speakDayLoop = dayLoop;
        _speakDayOutro = dayOutro;
        _speakNightIntro = nightIntro;
        _speakNightLoop = nightLoop;
        _speakNightOutro = nightOutro;
    }

    private void PushSpeakClip(Phase phase)
    {
        var (intro, loop, outro) = phase is Phase.Day or Phase.Simple
            ? (_speakDayIntro, _speakDayLoop, _speakDayOutro)
            : (_speakNightIntro, _speakNightLoop, _speakNightOutro);
        if (string.IsNullOrEmpty(intro) || string.IsNullOrEmpty(loop) ||
            string.IsNullOrEmpty(outro))
            return;
        if (!File.Exists(intro) || !File.Exists(loop) || !File.Exists(outro)) return;
        Send($"hashiko.setSpeakClips({JsonSerializer.Serialize(ToUrl(intro))}," +
             $"{JsonSerializer.Serialize(ToUrl(loop))}," +
             $"{JsonSerializer.Serialize(ToUrl(outro))})");
    }

    /// <summary>
    /// Start a voice reply. The pack's speak clip plays its intro, loops its
    /// talking segment for as long as the voice audio lasts, then plays the
    /// closing segment and returns to the base loop. The clip's own audio is
    /// muted; the voice file is decoded up front but stays gated until the
    /// pack-declared pickup cue (or first loop frame), then plays through the master
    /// Web Audio chain so the user's volume setting applies and ambience ducks.
    /// </summary>
    public bool BeginSpeak(string introPath, string loopPath, string outroPath,
        string audioPath, double maxLoopSeconds, string token, Action? onCompleted = null,
        double voiceLeadSeconds = 0)
    {
        if (!File.Exists(introPath) || !File.Exists(loopPath) || !File.Exists(outroPath) ||
            !File.Exists(audioPath))
        {
            Logger.Warn($"{_tag}: speak rejected (missing media)");
            return false;
        }
        if (!_ready)
        {
            Logger.Warn($"{_tag}: speak rejected (web player not ready)");
            return false;
        }

        SetSpeakPlaying(true);
        _speakToken = token;
        _speakCompleted = onCompleted;
        _voiceAudioPath = Path.GetFullPath(audioPath);

        // a new clip always takes the stage: end a frozen hold first
        if (_holding) ReleaseHold();

        var aurl = CacheBust("https://assets.local/__voice/audio", audioPath);
        Send($"hashiko.beginSpeak({JsonSerializer.Serialize(ToUrl(introPath))}," +
             $"{JsonSerializer.Serialize(ToUrl(loopPath))}," +
             $"{JsonSerializer.Serialize(ToUrl(outroPath))}," +
             $"{JsonSerializer.Serialize(aurl)}," +
             $"{maxLoopSeconds.ToString(CultureInfo.InvariantCulture)}," +
             $"{JsonSerializer.Serialize(token)}," +
             $"{voiceLeadSeconds.ToString(CultureInfo.InvariantCulture)})");
        Logger.Info($"{_tag}: speak on stage: {token} parts={Path.GetFileName(introPath)}/" +
                    $"{Path.GetFileName(loopPath)}/{Path.GetFileName(outroPath)} max={maxLoopSeconds:0}s");
        return true;
    }

    /// <summary>
    /// Visual dry-run of the voice-reply chain (tray Preview menu): the
    /// pack's speak parts play pick-up → talking loop (fixed duration) →
    /// put-down with no voice audio. Exercises exactly the mechanism
    /// /v1/voice/speak uses, so a preview that plays cleanly means the real
    /// reply will too.
    /// </summary>
    public bool BeginSpeakPreview(string introPath, string loopPath, string outroPath,
        double loopSeconds, string token, Action? onCompleted = null)
    {
        if (!File.Exists(introPath) || !File.Exists(loopPath) || !File.Exists(outroPath))
        {
            Logger.Warn($"{_tag}: speak preview rejected (missing media)");
            return false;
        }
        if (!_ready)
        {
            Logger.Warn($"{_tag}: speak preview rejected (web player not ready)");
            return false;
        }

        if (_speakPlaying) StopSpeak();
        SetSpeakPlaying(true);
        _speakToken = token;
        _speakCompleted = onCompleted;

        // a new clip always takes the stage: end a frozen hold first
        if (_holding) ReleaseHold();

        Send($"hashiko.previewSpeak({JsonSerializer.Serialize(ToUrl(introPath))}," +
             $"{JsonSerializer.Serialize(ToUrl(loopPath))}," +
             $"{JsonSerializer.Serialize(ToUrl(outroPath))}," +
             $"{loopSeconds.ToString(CultureInfo.InvariantCulture)}," +
             $"{JsonSerializer.Serialize(token)})");
        Logger.Info($"{_tag}: speak preview on stage: {token} parts=" +
                    $"{Path.GetFileName(introPath)}/{Path.GetFileName(loopPath)}/{Path.GetFileName(outroPath)} " +
                    $"loop={loopSeconds:0.##}s (no audio)");
        return true;
    }

    /// <summary>Stop the voice reply (replacement, phone-call takeover,
    /// pause, phase change). Reports the token with reason "interrupted".</summary>
    public void StopSpeak()
    {
        if (!_speakPlaying) return;
        SetSpeakPlaying(false);
        var token = _speakToken;
        _speakToken = null;
        var cb = _speakCompleted;
        _speakCompleted = null;
        Send("hashiko.stopSpeak()");
        Logger.Info($"{_tag}: speak stopped: {token}");
        if (!string.IsNullOrEmpty(token))
        {
            SpeakEnded?.Invoke(token, "interrupted");
            cb?.Invoke();
        }
    }

    /// <summary>Measure an audio file's duration by decoding it inside the
    /// player (fallback when ffprobe is unavailable). Returns -1 on failure.</summary>
    public async Task<double> MeasureAudioAsync(string audioPath)
    {
        if (!_ready || _disposed || !File.Exists(audioPath)) return -1;
        _voiceAudioPath = Path.GetFullPath(audioPath);
        var url = CacheBust("https://assets.local/__voice/audio", audioPath);
        try
        {
            var task = _view.CoreWebView2.ExecuteScriptAsync(
                $"hashiko.measureAudio({JsonSerializer.Serialize(url)})");
            var done = await Task.WhenAny(task, Task.Delay(8000));
            if (done != task) return -1;
            var json = (task.Result ?? "").Trim().Trim('"');
            return double.TryParse(json, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                ? d
                : -1;
        }
        catch (Exception ex)
        {
            Logger.Warn($"{_tag}: audio measure failed: {ex.Message}");
            return -1;
        }
    }

    // ---------------- shared ----------------

    /// <summary>Called by the host window when it becomes loaded/visible.</summary>
    public void OnHostLoaded()
    {
        if (!_initStarted)
        {
            _initStarted = true;
            _ = InitAsync();
        }
    }

    public void StopAll()
    {
        BootGreetingActive = false;
        _eventPlaying = false;
        _eventToken = null;
        _eventCompleted = null;
        _holding = false;
        _holdToken = null;
        _pendingEvent = false;
        _pendingSequence = null;
        _phaseCompleted = null;
        _phaseToken = null;
        SetSpeakPlaying(false);
        _speakToken = null;
        _speakCompleted = null;
        _voiceAudioPath = null;
        Send("hashiko.stopAll()");
    }

    /// <summary>How the video fills the window: full / half / pet.</summary>
    public void SetViewport(string mode)
    {
        _viewport = mode is "half" or "pet" ? mode : "full";
        PushViewport();
    }

    private void PushViewport()
    {
        if (!_ready) return;
        Send($"hashiko.setViewport({JsonSerializer.Serialize(_viewport)})");
    }

    /// <summary>
    /// 0..4 gain (1 = clip level, 4 = +12 dB). The clips are mastered around
    /// -41 dBFS, so the top half of the range is what makes them audible.
    /// </summary>
    public void SetVolume(double v)
    {
        _volume = Math.Clamp(v, 0.0, 4.0);
        PushVolume();
    }

    private void PushVolume()
    {
        Send($"hashiko.setVolume({_volume.ToString(CultureInfo.InvariantCulture)})");
    }

    /// <summary>
    /// Select the player's audio sink. mode "auto" follows the endpoint the
    /// router matched for the DC's display; "" endpointId and mode "default"
    /// both mean the system default device. Two layers work together:
    ///   · AudioPolicy: per-process endpoint selection (the Windows
    ///     per-app output mechanism) applied to this process tree — the
    ///     reliable layer, independent of any web permission gate.
    ///   · hashiko.routeSink: the Web Audio setSinkId attempt, kept for
    ///     platforms/runtimes that do expose sink selection to the page.
    /// The OS default device itself is never changed.
    /// </summary>
    public void RouteAudio(string mode, string endpointId, string endpointName, string restoreDefaultId)
    {
        _audioMode = mode == "default" ? "default" : "auto";
        _audioEndpointId = endpointId ?? "";
        _audioEndpointName = endpointName ?? "";
        _restoreDefaultId = restoreDefaultId ?? "";
        ApplySystemDefault();
        PushAudioRoute();
    }

    /// <summary>Switch the system default to the matched monitor endpoint,
    /// or restore the user's original default when there is nothing to
    /// follow (speaker-less monitor / pause / mode "default"). One-shot
    /// per route change: a manual default change by the user is never
    /// fought on a timer.</summary>
    private void ApplySystemDefault()
    {
        try
        {
            var want = _audioMode == "auto" && _audioEndpointId.Length > 0;
            if (want)
            {
                var hr = AudioPolicy.SetSystemDefault(_audioEndpointId);
                _systemDefaultSwitched = hr == 0;
                if (hr != 0)
                    Logger.Warn($"{_tag}: audio default switch failed hr=0x{hr:X8}");
                else
                    Logger.Info($"{_tag}: system default -> {_audioEndpointName}");
            }
            else if (_systemDefaultSwitched && _restoreDefaultId.Length > 0)
            {
                var hr = AudioPolicy.SetSystemDefault(_restoreDefaultId);
                _systemDefaultSwitched = false;
                if (hr != 0)
                    Logger.Warn($"{_tag}: audio default restore failed hr=0x{hr:X8}");
                else
                    Logger.Info($"{_tag}: system default restored");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"{_tag}: audio default switch failed: {ex.Message}");
        }
    }

    private void PushAudioRoute()
    {
        if (!_ready) return;
        Send($"hashiko.routeSink({JsonSerializer.Serialize(_audioMode)}," +
             $"{JsonSerializer.Serialize(_audioEndpointId)}," +
             $"{JsonSerializer.Serialize(_audioEndpointName)})");
    }

    /// <summary>Ask the page for its live gain / AudioContext / RMS state.</summary>
    public async Task ProbeAudioAsync(string reason)
    {
        if (!_ready || _disposed)
        {
            Logger.Warn($"{_tag}: audio probe skipped ({reason}: player not ready)");
            return;
        }
        try
        {
            var json = await _view.CoreWebView2.ExecuteScriptAsync("hashiko.audioState()");
            Logger.Info($"{_tag}: audio probe ({reason}): {json}");
        }
        catch (Exception ex)
        {
            Logger.Warn($"{_tag}: audio probe failed ({reason}): {ex.Message}");
        }
    }

    /// <summary>One-line diagnostics (used by capture runs).</summary>
    public string Describe()
    {
        try
        {
            return $"renderer=webview2 ready={_ready} viewport={_viewport} phase={_phaseIndex} " +
                   $"eventPlaying={_eventPlaying} holding={_holding} speaking={_speakPlaying} " +
                   $"eventToken={_eventToken ?? "-"} volume={_volume:F2} " +
                   $"audioRoute={_audioMode}/{(_audioEndpointId.Length > 0 ? _audioEndpointName : "default")}";
        }
        catch (Exception ex)
        {
            return $"describe failed: {ex.Message}";
        }
    }

    /// <summary>No surface recreation needed with the web renderer.</summary>
    public void RefreshSurface()
    {
    }

    private void Send(string script)
    {
        if (_disposed || !_ready) return;
        try { _view.CoreWebView2?.ExecuteScriptAsync(script); }
        catch (Exception ex) { Logger.Warn($"{_tag}: web command failed: {ex.Message}"); }
    }

    public void Dispose()
    {
        _disposed = true;
        _resourceSession?.Dispose();
        _genericWindow?.Dispose();
        try
        {
            if (_systemDefaultSwitched && _restoreDefaultId.Length > 0)
                AudioPolicy.SetSystemDefault(_restoreDefaultId);
        }
        catch { }
        try { _inputTimer?.Stop(); } catch { }
        try { _view.Dispose(); } catch { }
        Host.Children.Clear();
    }
}
