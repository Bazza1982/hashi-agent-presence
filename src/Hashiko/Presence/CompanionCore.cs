using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using System.IO;
using Hashiko.Api;
using Hashiko.Packs;
using Hashiko.Pipeline;

namespace Hashiko.Presence;

/// <summary>One display in physical pixels, independent of the thread DPI.</summary>
internal sealed class MonitorRef
{
    public string DeviceName = "";
    public System.Drawing.Rectangle Bounds;
    public System.Drawing.Rectangle WorkArea;
    public bool Primary;
}

/// <summary>
/// Desktop Companion (DC) core. Owns one CompanionWindow in one of three forms
/// (full / half / pet), the floating walkie-talkie device, the event scheduler,
/// the tray, the active Agent Pack context and the local API server.
/// This replaced the old wall/overlay/pet PresenceCore model.
/// </summary>
public partial class CompanionCore : IDisposable, IApiHost
{
    private readonly AppSettings _s;
    private readonly PhaseEngine _phase = new();
    private readonly CompanionWindow _window;
    private readonly PictureInPictureController _pictureInPicture;
    private readonly WeatherLocationController _weatherLocation;
    private readonly InteractionDevice _device = new();
    private readonly EventScheduler _scheduler = new();
    private readonly TrayIcon _tray = new();
    private readonly PackLoader _packs = new();
    private readonly HashiIngressClient _hashiIngress = new();
    private readonly PttRecorder _pttRecorder = new();
    private readonly DateTime _startedAt = DateTime.Now;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _layoutSettleTimer;
    private readonly DispatcherTimer _volumeSaveTimer;
    private readonly DispatcherTimer _frequencySaveTimer;
    private readonly Dispatcher _dispatcher;
    private AgentContext? _context;
    private ApiServer? _api;
    private MonitorRef _targetScreen = new();
    private List<MonitorRef> _monitors = new();
    private CompanionForm _form;
    private bool _paused;
    private bool _transitionHandled;
    private bool _layoutRefreshLock;
    private int _healthTick;

    /// <summary>Default end-hold safety net (30 min) when a clip does not
    /// declare hold_max_seconds.</summary>
    private const int DefaultHoldMaxSeconds = 1800;
    private DateTime _holdSince = DateTime.MinValue;
    private int _holdMaxSeconds = DefaultHoldMaxSeconds;
    private int _eventSeq;
    private int _speakSeq;
    private int _volumeOverridePercent = -1;
    private int _apiPortOverride = -1;
    private readonly AudioRouter _audioRouter = new();
    private AudioRouter.AudioRoute _audioRoute = new();
    private string _savedDefaultId = "";
    private string _savedDefaultName = "";
    private EventDefinition? _pendingExternal;
    private System.Drawing.Rectangle _lastWorkArea = System.Drawing.Rectangle.Empty;
    private DateTime _layoutGuardUntil = DateTime.MinValue;
    private MonitorRef? _layoutCandidate;
    private DateTime _layoutCandidateSeen = DateTime.MinValue;
    private bool _layoutRecheckPending;
    private HashiInstanceBindingSnapshot _activePttBinding = HashiInstanceBindingSnapshot.Empty;

    /// <summary>Physical bounds of the screen currently occupied by the DC.</summary>
    public System.Drawing.Rectangle TargetBounds => _targetScreen.Bounds;
    public IntPtr CompanionHwnd => _window.WindowHwnd;
    public IntPtr DeviceHwnd => _device.WindowHwnd;
    public CompanionForm CurrentForm => _form;
    public int ScreenCount => _monitors.Count;

    /// <summary>One-line engine diagnostics for capture runs.</summary>
    public string EngineState => _window.Engine.Describe();

    private EventClipRef? ResolveBootGreeting(string? id, string phase)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var definition = _scheduler.Find(id);
        var clip = definition?.Clips.Count == 1 ? definition.Clips[0] : null;
        if (definition?.Phase != phase || definition.Kind != "periodic" ||
            clip == null || clip.Loop || clip.EndHold || !clip.Exists)
        {
            Logger.Warn($"boot greeting {id}: expected one existing, phase-matched periodic clip; skipped");
            return null;
        }
        Logger.Info($"boot greeting resolved: phase={phase} event={id} path={clip.Path}");
        return clip;
    }

    /// <summary>Current event phase, or null during a scene transition.</summary>
    private string? EventPhase => _phase.Effective switch
    {
        Phase.Day => "day",
        Phase.Night => "night",
        Phase.Simple => "simple",
        _ => null
    };

    /// <summary>Identity of the event clip currently on stage; cleared when
    /// it ends, fails, is displaced by a newer clip or is stopped.</summary>
    private string? _currentEventToken;
    private string? _currentEventId;
    private string? _currentEventCondition;
    private readonly CallAnimationLifecycle _callAnimation = new();
    private bool _phaseApplyPending;

    private static string PhaseName(Phase p) => p switch
    {
        Phase.Day => "day",
        Phase.Night => "night",
        Phase.Sunrise => "sunrise",
        Phase.Simple => "simple",
        _ => "sunset"
    };

    public CompanionCore()
    {
        _s = AppSettings.Load();
        // Field initializers already built the window/device with the OS
        // language; apply the user's explicit choice now.
        Loc.Initialize(_s.Language);
        _device.ApplyLanguage();
        _form = CompanionFormInfo.Parse(_s.Form);
        _window = new CompanionWindow(_s);
        _pictureInPicture = new PictureInPictureController(_s, _window.Engine, SaveSettings);
        _tray.Command += OnTrayCommand;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _weatherLocation = new WeatherLocationController(_s, new WindowsWeatherLocation(), new IpWeatherLocation(),
            _window.Engine.SetWeatherLocation, SaveSettings, action => _dispatcher.BeginInvoke(action));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _layoutSettleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _layoutSettleTimer.Tick += (_, _) => { _layoutSettleTimer.Stop(); RefreshLayout(); };
        _volumeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _volumeSaveTimer.Tick += (_, _) => { _volumeSaveTimer.Stop(); _s.Save(); };
        _frequencySaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _frequencySaveTimer.Tick += (_, _) => { _frequencySaveTimer.Stop(); _s.Save(); };
        _targetScreen = PickMonitor();
    }

    private static TimeSpan Parse(string t) =>
        TimeSpan.TryParse(t, out var v) ? v : TimeSpan.FromHours(12);

    /// <summary>Effective per-window probability from the stored frequency settings.</summary>
    private double EffectiveProbability => _s.FrequencyPreset switch
    {
        "low" => 0.05,
        "high" => 0.30,
        "custom" => _s.FrequencyMeanIntervalMinutes > 0
            ? Math.Clamp(1.0 / _s.FrequencyMeanIntervalMinutes, 0.005, 1.0)
            : Math.Clamp(_s.FrequencyProbability, 0.005, 1.0),
        _ => 0.15
    };

    public void Start()
    {
        Logger.Info("==== Agent Presence starting ====");

        // ---- active Agent Pack (SPEC §3): identity, scenes, events, voice ----
        try
        {
            _context = AgentContext.Resolve(_packs, _s.ActivePack);
        }
        catch (Exception ex)
        {
            Logger.Error($"active pack '{_s.ActivePack}' unavailable: {ex.Message}; falling back to built-in");
            try
            {
                _context = AgentContext.Resolve(_packs, PackLoader.BuiltinPackId);
                _s.ActivePack = PackLoader.BuiltinPackId;
                _s.Save();
            }
            catch (Exception ex2)
            {
                Logger.Error($"built-in pack unavailable: {ex2.Message}");
                _context = null;
            }
        }

        if (_context != null)
        {
            PackLoader.ActivePackRoot = _context.IdentityRoot;
            _window.Engine.SetAllowedRoots(_context.AllowedRoots);
            Loc.MergePackStrings(_context.I18n);
            Logger.Info($"active pack: {_s.ActivePack} name={_context.DisplayName} root={_context.IdentityRoot}");
        }
        else
        {
            Logger.Info("base runtime: no scene pack loaded; communicator, captions and voice remain available");
            _companionVisible = false;
        }
        RefreshDeviceRoute();
        Logger.Info($"form={_form} screenIdx={_s.ScreenIndex} screenDev={_s.ScreenDevice} audio={_s.AudioEnabled} vol={_s.MasterVolume} device={_s.DeviceVisible} paused={_s.Paused}");
        Logger.Info($"frequency preset={_s.FrequencyPreset} p={EffectiveProbability:F3} schedule day={_s.DayStart} night={_s.NightStart}");

        _monitors = EnumerateMonitors();
        Logger.Info($"monitors detected: {_monitors.Count}");
        for (var i = 0; i < _monitors.Count; i++)
            Logger.Info($"  [{i}] {_monitors[i].Bounds} work={_monitors[i].WorkArea} primary={_monitors[i].Primary} dev={_monitors[i].DeviceName}");

        _targetScreen = PickMonitor();
        if (_s.ScreenIndex < 0 && _s.ScreenDevice != _targetScreen.DeviceName)
        {
            _s.ScreenDevice = _targetScreen.DeviceName;
            _s.Save();
        }
        Logger.Info($"target monitor: [{MonitorIndexOf(_targetScreen)}] {_targetScreen.Bounds} work={_targetScreen.WorkArea} dev={_targetScreen.DeviceName}");
        var liveDefault = _audioRouter.Resolve("default", _targetScreen.DeviceName);
        var persistedDefaultId = _s.AudioOriginalDefaultId ?? "";
        if (persistedDefaultId.Length > 0 && _audioRouter.IsActiveEndpoint(persistedDefaultId))
        {
            _savedDefaultId = persistedDefaultId;
            _savedDefaultName = string.IsNullOrEmpty(_s.AudioOriginalDefaultName)
                ? liveDefault.DefaultDeviceName
                : _s.AudioOriginalDefaultName;
            Logger.Info($"audio: original default from settings = {_savedDefaultName}");
        }
        else
        {
            _savedDefaultId = liveDefault.DefaultDeviceId;
            _savedDefaultName = liveDefault.DefaultDeviceName;
            _s.AudioOriginalDefaultId = _savedDefaultId;
            _s.AudioOriginalDefaultName = _savedDefaultName;
            _s.Save();
            Logger.Info($"audio: original default captured = {_savedDefaultName}");
        }

        _phase.SimpleMode = _context?.IsSimple == true;
        _phase.Current = _phase.InitialFor(DateTime.Now, Parse(_s.DayStart), Parse(_s.NightStart));
        Logger.Info($"initial phase: {_phase.Current} (local {DateTime.Now:HH:mm})");

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _window.DisplayPowerStateChanged += OnDisplayPowerStateChanged;
        _window.LayoutChanged += OnWindowLayoutChanged;
        _window.PetMoved += OnPetMoved;
        _device.PositionChanged += OnDeviceMoved;
        _device.PttStarted += OnPttStarted;
        _device.PttStopped += OnPttStopped;
        _device.HangupRequested += OnHangupRequested;
        _device.TextSender = OnTextSubmitted;
        _device.ConfigureVoiceDraftStore(_voiceDraftStore);
        _device.TextPanelOpened += () => _ = RestoreVoiceDraftAsync();
        _device.SavedDraftSelected += () => _voiceDraftRestoreVersion++;
        _device.UseCurrentSessionRequested += () => _ = UseCurrentSessionForDraftAsync();
        _ = RestoreVoiceDraftAsync();
        _device.PttCancelled += OnPttCancelled;
        _device.MenuRequested += OnDeviceMenuRequested;
        _window.MenuRequested += OnWindowMenuRequested;
        _window.Engine.PictureInPictureMenuRequested += OnWindowMenuRequested;
        StartQuickControls();
        StartDesktopBridge();
        StartCaptions();

        var sceneSource = _context != null
            ? (IClipSource)new PackSceneSource(_context)
            : new SceneClipSource(_s);
        var engine = _window.Engine;
        engine.SetAgentIdentity(AgentDisplayName, Loc.T("boot.agent_online", AgentDisplayName), AgentLocation);
        engine.SetSceneClips(sceneSource);
        _pictureInPicture.Apply();
        engine.SetBootMasters(sceneSource);
        engine.SetSpeakClips(_context?.SpeakForPhase(_context.IsSimple ? "simple" : "day").GetValueOrDefault().Intro,
            _context?.SpeakForPhase(_context.IsSimple ? "simple" : "day").GetValueOrDefault().Loop,
            _context?.SpeakForPhase(_context.IsSimple ? "simple" : "day").GetValueOrDefault().Outro,
            _context?.SpeakForPhase("night").GetValueOrDefault().Intro,
            _context?.SpeakForPhase("night").GetValueOrDefault().Loop,
            _context?.SpeakForPhase("night").GetValueOrDefault().Outro);
        engine.EventClipEnded += OnEventClipEnded;
        engine.EventClipDisplaced += OnEventClipDisplaced;
        engine.EventClipFailed += OnEventClipFailed;
        engine.EventHoldStarted += OnEventHoldStarted;
        engine.EventHoldReleased += OnEventHoldReleased;
        engine.EventHoldLoopState += OnEventHoldLoopState;
        engine.SpeakEnded += OnSpeakEnded;
        engine.SpeakFailed += OnSpeakFailed;
        engine.SpeakPlayingChanged += _device.SetVoicePlayback;
        _device.VoiceStopRequested += engine.StopSpeak;

        _scheduler.IsBusy = () => _window.Engine.BootGreetingActive || _window.Engine.IsEventPlaying ||
            _window.Engine.IsHolding || _window.Engine.SpeakPlaying;
        _scheduler.EventDue += OnEventDue;
        _scheduler.LoadManifests(_context?.EventManifestPaths ?? new List<string>(), _context?.Frames);

        engine.SetBootGreetings(ResolveBootGreeting(_context?.IsSimple == true ? _context.BootGreetingSimple : _context?.BootGreetingDay,
            _context?.IsSimple == true ? "simple" : "day"), ResolveBootGreeting(_context?.BootGreetingNight, "night"));
        _scheduler.SetPhase(EventPhase);
        _scheduler.SetFrequency(EffectiveProbability);

        if (_context == null)
        {
            _window.PrepareHiddenRenderer();
            engine.SetPresentationVisible(false);
        }

        // ---- local API (HTTP + WebSocket signal plane, SPEC §4) ----
        _api = new ApiServer(this, _dispatcher, EffectiveApiPort);
        _api.Start();

        if (_s.Paused) SetPaused(true);
        else
        {
            ApplyPhase();
            Reconcile();
        }

        _timer.Start();
        ApplyAudioRoute();
        UpdateTray();
        _tray.ShowBalloon(Loc.T("balloon.ready", _form.Label(), MonitorIndexOf(_targetScreen) + 1));
    }

    private static List<MonitorRef> EnumerateMonitors()
    {
        var list = new List<MonitorRef>();
        foreach (var mi in Native.EnumerateMonitors())
        {
            list.Add(new MonitorRef
            {
                DeviceName = mi.szDevice ?? "",
                Bounds = new System.Drawing.Rectangle(mi.rcMonitor.Left, mi.rcMonitor.Top,
                    mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top),
                WorkArea = new System.Drawing.Rectangle(mi.rcWork.Left, mi.rcWork.Top,
                    mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top),
                Primary = (mi.dwFlags & Native.MONITORINFOF_PRIMARY) != 0
            });
        }
        return list;
    }

    private int MonitorIndexOf(MonitorRef m)
    {
        for (var i = 0; i < _monitors.Count; i++)
            if (_monitors[i].DeviceName == m.DeviceName) return i;
        return 0;
    }

    private MonitorRef PickMonitor()
    {
        var fresh = EnumerateMonitors();
        var usable = new List<MonitorRef>(fresh.Count);
        foreach (var m in fresh)
        {
            if (!string.IsNullOrEmpty(m.DeviceName) && m.Bounds.Width > 0 && m.Bounds.Height > 0)
                usable.Add(m);
        }

        // Windows briefly enumerates ZERO monitors while the display
        // topology is rebuilt. The old fallback turned that into a
        // virtual-screen pseudo monitor (0,0 3840x2160), which stretched the
        // DC across every screen and snapped back -- the "screen shake".
        if (usable.Count > 0) _monitors = usable;
        else if (_monitors.Count > 0) return _targetScreen;

        if (_monitors.Count == 0)
        {
            var v = Native.GetVirtualScreen();
            return new MonitorRef
            {
                DeviceName = "",
                Bounds = new System.Drawing.Rectangle(v.Left, v.Top, v.Right - v.Left, v.Bottom - v.Top),
                WorkArea = new System.Drawing.Rectangle(v.Left, v.Top, v.Right - v.Left, v.Bottom - v.Top),
                Primary = true
            };
        }

        if (_s.ScreenIndex >= 0 && _s.ScreenIndex < _monitors.Count)
            return _monitors[_s.ScreenIndex];

        // auto mode: keep following the same physical display when possible,
        // otherwise fall back to the largest non-primary monitor
        var want = _s.ScreenDevice;
        if (!string.IsNullOrEmpty(want))
        {
            foreach (var m in _monitors)
                if (string.Equals(m.DeviceName, want, StringComparison.OrdinalIgnoreCase))
                    return m;
        }

        var best = _monitors[0];
        long bestArea = -1;
        foreach (var m in _monitors)
        {
            if (m.Primary) continue;
            var area = (long)m.Bounds.Width * m.Bounds.Height;
            if (area > bestArea)
            {
                bestArea = area;
                best = m;
            }
        }
        return best;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Display changes arrive in bursts and Windows reports intermediate
        // topologies (including "no monitors") while it rebuilds them.
        // Settle first, then require a stable second look before applying.
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                _layoutRecheckPending = true;
                _layoutSettleTimer.Stop();
                _layoutSettleTimer.Start();
            }));
        }
        catch { }
    }

    private void OnWindowLayoutChanged() => RefreshLayout();

    private void RefreshLayout()
    {
        if (_layoutRefreshLock) return;
        _layoutRefreshLock = true;
        try
        {
            var now = DateTime.UtcNow;
            if (now < _layoutGuardUntil)
            {
                // an explicit screen choice is still settling; check again
                // after the guard instead of fighting it
                _layoutRecheckPending = true;
                return;
            }

            var t = PickMonitor();
            if (string.IsNullOrEmpty(t.DeviceName)) return;

            _window.Engine.RefreshGenericPictureInPicturePlacement();
            if (SameMonitor(t, _targetScreen))
            {
                _layoutCandidate = null;
                return;
            }

            // Require the same new topology on two samples ~400 ms apart.
            // A single sample is often an intermediate state of a display
            // reconfiguration (partial list / temporary DPI), not a move.
            if (_layoutCandidate == null || !SameMonitor(t, _layoutCandidate))
            {
                _layoutCandidate = t;
                _layoutCandidateSeen = now;
                _layoutSettleTimer.Stop();
                _layoutSettleTimer.Start();
                return;
            }
            if ((now - _layoutCandidateSeen).TotalMilliseconds < 300)
            {
                _layoutSettleTimer.Stop();
                _layoutSettleTimer.Start();
                return;
            }

            Logger.Info($"layout changed: {_targetScreen.DeviceName} {_targetScreen.Bounds} work={_targetScreen.WorkArea} -> {t.DeviceName} {t.Bounds} work={t.WorkArea}");
            _layoutCandidate = null;
            _targetScreen = t;
            if (_s.ScreenIndex < 0 && _s.ScreenDevice != t.DeviceName)
            {
                _s.ScreenDevice = t.DeviceName;
                _s.Save();
            }
            Reconcile();
            UpdateTray();
            PushBus.Push("presence.changed", PresencePayload());
        }
        catch (Exception ex)
        {
            Logger.Error($"layout refresh: {ex.Message}");
        }
        finally
        {
            _layoutRefreshLock = false;
        }
    }

    private static bool SameMonitor(MonitorRef a, MonitorRef b) =>
        a != null && b != null &&
        string.Equals(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase) &&
        a.Bounds == b.Bounds && a.WorkArea == b.WorkArea;

    /// <summary>
    /// Mute the topology watcher while an explicit screen choice is being
    /// applied: moving a window across monitors raises DPI/display events
    /// that used to bounce it back to the previous layout.
    /// </summary>
    private void BeginExplicitScreenSwitch()
    {
        _layoutGuardUntil = DateTime.UtcNow.AddSeconds(3);
        _layoutCandidate = null;
        _layoutRecheckPending = true;
        _layoutSettleTimer.Stop();
        _layoutSettleTimer.Start();
    }

    private Dictionary<string, object?> PresencePayload() => new()
    {
        ["form"] = _form.ToString().ToLowerInvariant(),
        ["display"] = _targetScreen.DeviceName,
        ["paused"] = _paused,
        ["companion_visible"] = _companionVisible,
        ["hold"] = _window.Engine.IsHolding
    };

    private void Tick()
    {
        try
        {
            RefreshCaptionProducer();
            _weatherLocation.Tick(_pictureInPicture.Enabled && _pictureInPicture.SelectedStream == PictureInPictureController.CalendarWeatherStream &&
                _window.Engine.LiveSurfaceWidgetVisible);
            var previous = _phase.Effective;
            _phase.Tick(DateTime.Now, Parse(_s.DayStart), Parse(_s.NightStart), out var changed);
            if (changed)
            {
                Logger.Info($"schedule phase -> {_phase.Current}");
                ApplyPhase();
                UpdateTray();
                PushBus.Push("phase.changed", new Dictionary<string, object?>
                {
                    ["from"] = PhaseName(previous),
                    ["to"] = PhaseName(_phase.Effective)
                });
            }

            // events are strictly day/night; the sunset transition is a
            // play-once scene, so it must not be interrupted by an event.
            if (!_paused && EffectivePresentationVisible && !CallVideoVisualActive && !_phase.IsPreviewing && EventPhase != null) _scheduler.Tick(DateTime.Now);
            TickVideoCall();

            _healthTick++;
            TickQuickControls();
            // An end-hold belongs to the client that owns the call. If that
            // client goes away, never leave the desktop frozen forever.
            if (_window.Engine.IsHolding && _holdMaxSeconds > 0 &&
                _holdSince != DateTime.MinValue &&
                (DateTime.UtcNow - _holdSince).TotalSeconds >= _holdMaxSeconds)
            {
                Logger.Warn($"hold watchdog: releasing after {_holdMaxSeconds}s " +
                            "without a call-end signal");
                ReleaseHoldWithReturn();
            }
            // Taskbar moves never raise DisplaySettingsChanged; keep the
            // Full form following the live work area (wallpaper behaviour).
            if (_layoutRecheckPending && DateTime.UtcNow >= _layoutGuardUntil)
            {
                _layoutRecheckPending = false;
                RefreshLayout();
            }
            if (!_paused && (_form == CompanionForm.Full || _form == CompanionForm.Half))
            {
                var wa = FreshWorkArea(_targetScreen.Bounds);
                // MonitorFromPoint returns an empty rect while the display
                // topology is in flux; never collapse the window onto it.
                if (wa.Width > 0 && wa.Height > 0 && wa != _lastWorkArea)
                {
                    Logger.Info($"work area changed {_lastWorkArea} -> {wa}; re-anchoring DC");
                    Reconcile();
                }
            }
            if (_healthTick % 10 == 0) ApplyAudioRoute();
            if (_healthTick > 0 && _healthTick % 60 == 0)
                Logger.Info($"dc heartbeat: tick={_healthTick} phase={_phase.Effective} preview={_phase.IsPreviewing} eventPlaying={_window.Engine.IsEventPlaying}");
            // the 26H2 raised-desktop band can slip above the DC window right
            // after startup; check aggressively for the first minute, then
            // relax to a slow heartbeat
            var healthEvery = _healthTick < 60 ? 2 : 20;
            if (!_paused && EffectivePresentationVisible && _healthTick % healthEvery == 0)
            {
                _window.HealthCheck();
                _window.Engine.RefreshGenericPictureInPicturePlacement();
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"tick error: {ex.Message}");
        }
    }

    /// <summary>
    /// Placement rectangle for the DC window. Every form uses the monitor
    /// work area: Full yields the taskbar exactly like a wallpaper, and Half
    /// is the right half of the usable desktop.
    /// </summary>
    private System.Drawing.Rectangle PlacementRect(CompanionForm form)
    {
        // Every form lives inside the monitor work area: the taskbar stays
        // clear, and Half is a true right-half of the usable desktop.
        var wa = FreshWorkArea(_targetScreen.Bounds);
        return wa.Width > 0 && wa.Height > 0 ? wa : _targetScreen.Bounds;
    }

    /// <summary>
    /// Live work area of the target monitor via MonitorFromPoint +
    /// GetMonitorInfo (physical pixels, DPI-context independent). Re-queried
    /// every tick so taskbar moves/resizes get noticed.
    /// </summary>
    private static System.Drawing.Rectangle FreshWorkArea(System.Drawing.Rectangle bounds)
    {
        try
        {
            var wa = Native.GetWorkAreaAt(
                bounds.X + Math.Max(1, bounds.Width / 2),
                bounds.Y + Math.Max(1, bounds.Height / 2));
            if (wa.Right - wa.Left > 0 && wa.Bottom - wa.Top > 0)
                return new System.Drawing.Rectangle(wa.Left, wa.Top, wa.Right - wa.Left, wa.Bottom - wa.Top);
        }
        catch { }
        return bounds;
    }

    private void Reconcile()
    {
        var prevFg = Native.GetForegroundWindow();
        if (_paused || !_companionVisible)
        {
            _window.Hide();
            if (!_device.IsVisible) _device.Show();
            var (hiddenX, hiddenY, hiddenScale) = DevicePosition();
            _device.Place(hiddenX, hiddenY, hiddenScale);
            _device.ReassertTopmost();
            return;
        }

        var placement = PlacementRect(_form);
        _lastWorkArea = placement;
        _window.ApplyForm(_form, placement);
        _window.Engine.SetViewport(_form switch
        {
            CompanionForm.Half => "half",
            CompanionForm.Pet => "pet",
            _ => "full"
        });

        if (!_device.IsVisible) _device.Show();
        var (dx, dy, dscale) = DevicePosition();
        _device.Place(dx, dy, dscale);
        _device.ReassertTopmost();

        var vol = _s.AudioEnabled ? EffectiveVolume : 0.0;
        _window.Engine.SetVolume(vol);

        // never keep foreground: hand it back to whoever had it before we
        // showed our windows (ShowActivated=false alone is not enough when
        // Windows re-picks a foreground window after a process restart)
        if (prevFg != IntPtr.Zero && Native.IsWindow(prevFg) &&
            prevFg != _window.WindowHwnd && prevFg != _device.WindowHwnd)
        {
            try { Native.SetForegroundWindow(prevFg); } catch { }
        }
        ApplyAudioRoute();
    }

    private (int x, int y, double scale) DevicePosition()
    {
        var work = FreshWorkArea(_targetScreen.Bounds);
        if (work.Width <= 0 || work.Height <= 0) work = _targetScreen.Bounds;

        int dx = _s.DeviceX, dy = _s.DeviceY;
        if (dx < 0 || dy < 0)
        {
            var defaultScale = Native.GetMonitorScaleAt(
                work.X + Math.Max(1, work.Width / 2),
                work.Y + Math.Max(1, work.Height / 2));
            var defaultW = Math.Max(1, (int)Math.Round(InteractionDevice.DesignWidth * defaultScale));
            var defaultH = Math.Max(1, (int)Math.Round(InteractionDevice.DesignHeight * defaultScale));
            dx = work.Right - defaultW - 24;
            dy = work.Bottom - defaultH - 24;
        }

        // The device is an independent top-level window, not a child of the
        // DC: it may live on any monitor. Clamp only to the virtual desktop.
        var vs = Native.GetVirtualScreen();
        var virtualRect = new System.Drawing.Rectangle(
            vs.Left, vs.Top, Math.Max(1, vs.Right - vs.Left), Math.Max(1, vs.Bottom - vs.Top));

        var probeX = Math.Clamp(dx + (int)(InteractionDevice.DesignWidth / 2),
            virtualRect.Left, virtualRect.Right - 1);
        var probeY = Math.Clamp(dy + (int)(InteractionDevice.DesignHeight / 2),
            virtualRect.Top, virtualRect.Bottom - 1);
        var scale = Native.GetMonitorScaleAt(probeX, probeY);

        var w = Math.Max(1, (int)Math.Round(InteractionDevice.DesignWidth * scale));
        var h = Math.Max(1, (int)Math.Round(InteractionDevice.DesignHeight * scale));
        dx = Math.Clamp(dx, virtualRect.Left, Math.Max(virtualRect.Left, virtualRect.Right - w));
        dy = Math.Clamp(dy, virtualRect.Top, Math.Max(virtualRect.Top, virtualRect.Bottom - h));

        Logger.Info($"device position: ({dx},{dy}) size={w}x{h} scale={scale} virtual={virtualRect}");
        return (dx, dy, scale);
    }

    private void ApplyPhase()
    {
        if (_context == null) { _scheduler.SetPhase(null); return; }
        // A scheduled phase change must not tear down any part of the Call
        // departure/away/return story.  Apply the new base phase after that
        // visual lifecycle has naturally completed (or an allowed takeover
        // has ended the interruptible return).
        if (_callAnimation.VisualActive || CallVideoVisualActive)
        {
            _phaseApplyPending = true;
            _scheduler.SetPhase(null);
            Logger.Info($"phase change deferred while Call animation is {_callAnimation.Stage}");
            return;
        }
        _phaseApplyPending = false;
        var ph = _phase.Effective;
        _transitionHandled = false;
        // A preview is an inspection mode: no spontaneous events may fire
        // while the user is looking at a day/night/sunset scene preview.
        _scheduler.SetPhase(_phase.IsPreviewing ? null : EventPhase);

        // never let a day/night event clip bleed across a phase change
        if (_window.Engine.IsEventPlaying)
        {
            _window.Engine.StopEvent();
            ClearCurrentEvent(null);
            Logger.Info("phase change: stopped the playing event clip");
        }
        if (_window.Engine.IsHolding)
        {
            _window.Engine.ReleaseHold();
            Logger.Info("phase change: released the frozen hold frame");
        }
        if (_window.Engine.SpeakPlaying)
        {
            _window.Engine.StopSpeak();
            Logger.Info("phase change: stopped the voice reply");
        }

        if (ph is Phase.Sunset or Phase.Sunrise)
        {
            Logger.Info($"phase clip: {ph} (play-once)");
            _window.Engine.PlayPhase(ph, () => OnTransitionDone(ph));
        }
        else
        {
            Logger.Info($"phase clip: {ph} (loop)");
            _window.Engine.PlayPhase(ph);
        }
    }

    private void ApplyDeferredPhaseIfIdle()
    {
        if (!_phaseApplyPending || _callAnimation.VisualActive || CallVideoVisualActive || _paused) return;
        Logger.Info("applying phase change deferred by Call animation");
        ApplyPhase();
    }

    private void OnTransitionDone(Phase transition)
    {
        if (_transitionHandled || _phase.Effective != transition) return;
        _transitionHandled = true;
        var target = transition == Phase.Sunrise ? Phase.Day : Phase.Night;
        if (_phase.IsPreviewing)
            _phase.BeginPreview(target);
        else if (transition == Phase.Sunrise)
            _phase.SunriseCompleted();
        else
            _phase.SunsetCompleted();
        Logger.Info($"{PhaseName(transition)} done -> {PhaseName(target)}");
        ApplyPhase();
        UpdateTray();
        PushBus.Push("phase.changed", new Dictionary<string, object?>
        {
            ["from"] = PhaseName(transition),
            ["to"] = PhaseName(target)
        });
    }

    /// <summary>Stops the 1s scheduling timer. Used by --capture runs so a
    /// forced preview phase cannot be cancelled by the schedule tick.</summary>
    public void SuspendSchedule() => _timer.Stop();

    /// <summary>Force a preview phase (Day/Night/Sunset) or clear the override.</summary>
    public void SetPhaseOverride(Phase? phase)
    {
        if (phase.HasValue) _phase.SetOverride(phase);
        else _phase.EndPreview();
        if (!_paused)
        {
            ApplyPhase();
            UpdateTray();
        }
    }

    /// <summary>
    /// Start (or move) a sticky preview: the scene stays on the chosen phase
    /// until the user chooses "back to auto", regardless of the schedule.
    /// </summary>
    private void BeginPhasePreview(Phase phase)
    {
        _phase.BeginPreview(phase);
        Logger.Info($"preview: {PhaseName(phase)} (sticky until back-to-auto)");
        // while paused the engine is stopped and the window hidden; the
        // preview is applied by SetPaused(false) instead of playing invisibly
        if (!_paused) ApplyPhase();
        UpdateTray();
    }

    /// <summary>
    /// Scene preview used by the tray menu and by --preview diagnostics:
    /// day / night / sunset start a sticky preview, auto returns to the
    /// day-night schedule. One code path, so diagnostics exercise exactly
    /// what the user clicks.
    /// </summary>
    public void PreviewPhase(string phase)
    {
        phase = (phase ?? "").Trim().ToLowerInvariant();
        if (phase != "auto" && ((_context?.IsSimple == true) != (phase == "simple")))
            throw new ApiException("phase_mismatch", "Choose a scene supported by the active pack", 409);
        if (CallVideoVisualActive) throw new ApiException("call_in_progress", "The call owns presentation", 409);
        switch ((phase ?? "").Trim().ToLowerInvariant())
        {
            case "simple":
                BeginPhasePreview(Phase.Simple);
                break;
            case "day":
                BeginPhasePreview(Phase.Day);
                break;
            case "night":
                BeginPhasePreview(Phase.Night);
                break;
            case "sunrise":
                BeginPhasePreview(Phase.Sunrise);
                break;
            case "sunset":
                BeginPhasePreview(Phase.Sunset);
                break;
            case "auto":
                _phase.EndPreview();
                _phase.Current = _phase.InitialFor(DateTime.Now, Parse(_s.DayStart), Parse(_s.NightStart));
                Logger.Info($"preview ended -> auto phase {_phase.Current}");
                if (!_paused) ApplyPhase();
                UpdateTray();
                break;
            default:
                Logger.Warn($"preview: unknown phase '{phase}'");
                break;
        }
    }

    /// <summary>Switch the DC form and persist the choice.</summary>
    public void SetForm(CompanionForm f, bool save = true)
    {
        if (_form == f && _window.IsVisible)
        {
            Reconcile();
            return;
        }
        _form = f;
        if (save)
        {
            _s.Form = f.ToString().ToLowerInvariant();
            SaveSettings();
        }
        Reconcile();
        UpdateTray();
        PushBus.Push("presence.changed", PresencePayload());
    }

    private void SetPaused(bool p)
    {
        if (p)
        {
            _desktopPresentation?.Clear(forced: true);
            AbortDesktopVideoVisual();
            StopCallPreview("paused", restore: false); AbortVideoCall("paused");
        }
        _paused = p;
        ReconcilePresentationVisibility();
        if (p)
        {
            _window.Engine.StopAll();
            _callAnimation.Reset();
            _phaseApplyPending = false;
            ClearCurrentEvent(null);
            _holdSince = DateTime.MinValue;
            _device.SetInCall(false);
            _window.Hide();
            Reconcile();
        }
        else
        {
            ApplyPhase();
            Reconcile();
        }
        ApplyAudioRoute();
        PushBus.Push("presence.changed", PresencePayload());
    }

    /// <summary>Shared event staging: periodic, conditional, preview and
    /// external API triggers all take this one path.</summary>
    private bool FireEvent(EventDefinition def, EventClipRef clipRef, string tag)
    {
        if (CallVideoVisualActive) return false;
        if (_paused) return false;
        if (_callAnimation.DepartureLocked &&
            !string.Equals(def.Condition, "call.video_incoming", StringComparison.OrdinalIgnoreCase))
        {
            Logger.Info($"event blocked until Call departure completes: {def.Id}");
            return false;
        }
        // any clip takes the stage: end a voice reply first (a call wins over speech)
        if (_window.Engine.SpeakPlaying) _window.Engine.StopSpeak();
        // any new clip takes the stage: a frozen hold ends first
        if (_window.Engine.IsHolding) _window.Engine.ReleaseHold();
        // how long this clip may stay frozen before the watchdog steps in
        _holdMaxSeconds = clipRef.HoldMaxSeconds > 0
            ? clipRef.HoldMaxSeconds
            : DefaultHoldMaxSeconds;
        var clip = new Clip($"{def.Id}.{clipRef.Id}", ClipKind.Event, clipRef.Path,
            clipRef.Loop, clipRef.AudioGain, clipRef.DuckBase, clipRef.EndHold,
            clipRef.HoldAt, clipRef.HoldMaxSeconds, clipRef.HoldLoop)
            { ImageSequence = clipRef.ImageSequence };
        _eventSeq++;
        var token = $"{tag}.{def.Id}#{_eventSeq}";
        if (!_window.Engine.PlayEvent(clip, token))
        {
            Logger.Warn($"event clip rejected: {def.Id}");
            return false;
        }
        _currentEventToken = token;
        _currentEventId = def.Id;
        _currentEventCondition = def.Condition;
        if (def.PausesBase) _window.Engine.PauseBase(true);
        PushBus.Push("event.started", new Dictionary<string, object?>
        {
            ["event_id"] = def.Id,
            ["kind"] = def.Kind,
            ["phase"] = def.Phase
        });
        Logger.Info($"event on stage: {def.Id} clip={clipRef.Id} token={token} " +
                    $"gain={clipRef.AudioGain:F2} duck={clipRef.DuckBase}");
        return true;
    }

    private static string? EventIdFromToken(string token)
    {
        var hash = token.LastIndexOf('#');
        var dot = token.IndexOf('.');
        if (dot < 0) return null;
        var end = hash > dot ? hash : token.Length;
        return token.Substring(dot + 1, end - dot - 1);
    }

    private EventDefinition? FindCallEvent(string condition, string phase)
    {
        foreach (var definition in _scheduler.Definitions)
        {
            if (definition.Kind == "conditional" &&
                string.Equals(definition.Condition, condition, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(definition.Phase, phase, StringComparison.OrdinalIgnoreCase) &&
                definition.Clips.Count > 0)
                return definition;
        }
        return null;
    }

    private string? EventConditionFromToken(string token)
    {
        var id = EventIdFromToken(token);
        return string.IsNullOrEmpty(id) ? null : _scheduler.Find(id)?.Condition;
    }

    private void FinishCallReturn(string reason)
    {
        if (!_callAnimation.FinishReturn()) return;
        Logger.Info($"Call return animation ended: {reason}");
        _device.SetInCall(false);
        ApplyDeferredPhaseIfIdle();
        UpdateTray();
    }

    private bool StartCallReturn(string reason)
    {
        var phase = _callAnimation.Phase ?? EventPhase;
        var definition = phase == null ? null : FindCallEvent("call.hold_released", phase);
        if (definition == null)
        {
            if (_window.Engine.IsHolding) _window.Engine.ReleaseHold();
            FinishCallReturn("return event unavailable");
            Logger.Warn($"Call return unavailable for phase {phase ?? "sunset"} ({reason})");
            return false;
        }

        if (FireEvent(definition, definition.Clips[0], "call-return"))
        {
            Logger.Info($"Call return started: {definition.Id} ({reason})");
            return true;
        }

        if (_window.Engine.IsHolding) _window.Engine.ReleaseHold();
        FinishCallReturn("return event rejected");
        Logger.Warn($"Call return rejected: {definition.Id} ({reason})");
        return false;
    }

    /// <summary>Clear the current-clip identity when it matches the given
    /// token (or unconditionally when token is null).</summary>
    private void ClearCurrentEvent(string? token)
    {
        if (token != null && token != _currentEventToken) return;
        _currentEventToken = null;
        _currentEventId = null;
        _currentEventCondition = null;
    }

    private void OnEventDue(EventDefinition def, EventClipRef clipRef)
    {
        if (_paused) return;
        if (!string.Equals(def.Phase, EventPhase, StringComparison.OrdinalIgnoreCase))
        {
            var currentPhase = EventPhase ?? "sunset";
            Logger.Warn($"event skipped: {def.Id} phase={def.Phase} current={currentPhase}");
            return;
        }
        FireEvent(def, clipRef, "sched");
    }

    private void OnEventClipEnded(string token)
    {
        var condition = EventConditionFromToken(token);
        _window.Engine.PauseBase(false);
        ClearCurrentEvent(token);
        var id = EventIdFromToken(token);
        if (!string.IsNullOrEmpty(id))
            PushBus.Push("event.ended", new Dictionary<string, object?>
            {
                ["event_id"] = id,
                ["reason"] = "completed"
            });
        Logger.Info($"event off stage: {token}");

        if (string.Equals(condition, "call.hold_released", StringComparison.OrdinalIgnoreCase))
            FinishCallReturn("completed");

        // a non-interrupting external trigger queued behind the playing event
        if (_pendingExternal != null && !_window.Engine.IsEventPlaying && !_paused)
        {
            var pending = _pendingExternal;
            _pendingExternal = null;
            Logger.Info($"queued external event goes on stage: {pending.Id}");
            FireEvent(pending, pending.Clips[0], "ext");
        }
    }

    private void OnEventClipDisplaced(string token)
    {
        var condition = EventConditionFromToken(token);
        ClearCurrentEvent(token);
        var id = EventIdFromToken(token);
        if (!string.IsNullOrEmpty(id))
            PushBus.Push("event.ended", new Dictionary<string, object?>
            {
                ["event_id"] = id,
                ["reason"] = "interrupted"
            });
        if (string.Equals(condition, "call.hold_released", StringComparison.OrdinalIgnoreCase))
            FinishCallReturn("interrupted");
        else if (string.Equals(condition, "call.video_incoming", StringComparison.OrdinalIgnoreCase) &&
                 _callAnimation.DepartureLocked)
        {
            _callAnimation.Reset();
            _device.SetInCall(false);
            ApplyDeferredPhaseIfIdle();
            UpdateTray();
            PushBus.Push("health.degraded", new Dictionary<string, object?>
            {
                ["detail"] = "Call departure was unexpectedly displaced"
            });
            Logger.Warn($"Call departure unexpectedly displaced: {token}");
        }
    }

    private void OnEventClipFailed(string token, string reason)
    {
        var condition = EventConditionFromToken(token);
        _window.Engine.PauseBase(false);
        ClearCurrentEvent(token);
        var id = EventIdFromToken(token);
        if (!string.IsNullOrEmpty(id))
            PushBus.Push("event.ended", new Dictionary<string, object?>
            {
                ["event_id"] = id,
                ["reason"] = "failed"
            });
        PushBus.Push("health.degraded", new Dictionary<string, object?> { ["detail"] = reason });
        Logger.Warn($"event clip failed: {token} ({reason})");
        if (string.Equals(condition, "call.hold_released", StringComparison.OrdinalIgnoreCase))
            FinishCallReturn("failed");
        else if (string.Equals(condition, "call.video_incoming", StringComparison.OrdinalIgnoreCase) &&
                 _callAnimation.DepartureLocked)
        {
            _callAnimation.Reset();
            _device.SetInCall(false);
            ApplyDeferredPhaseIfIdle();
            UpdateTray();
            Logger.Warn("Call departure failed; lifecycle state cleared");
        }
    }

    private void OnEventHoldStarted(string token)
    {
        var condition = EventConditionFromToken(token);
        _window.Engine.PauseBase(false);
        _holdSince = DateTime.UtcNow;
        _device.SetInCall(true);
        var id = EventIdFromToken(token);
        if (!string.IsNullOrEmpty(id))
        {
            PushBus.Push("event.ended", new Dictionary<string, object?>
            {
                ["event_id"] = id,
                ["reason"] = "hold"
            });
            PushBus.Push("event.hold_started", new Dictionary<string, object?>
            {
                ["event_id"] = id
            });
        }
        UpdateTray();
        Logger.Info($"event hold on stage: {token}");
        if (string.Equals(condition, "call.video_incoming", StringComparison.OrdinalIgnoreCase))
        {
            var returnNow = _callAnimation.DepartureCompleted();
            Logger.Info($"Call departure completed; active={_callAnimation.CallActive} return_now={returnNow}");
            if (returnNow) StartCallReturn("hang-up arrived during departure");
        }
    }

    private void OnEventHoldReleased(string token)
    {
        _holdSince = DateTime.MinValue;
        _device.SetInCall(false);
        var id = EventIdFromToken(token);
        if (!string.IsNullOrEmpty(id))
            PushBus.Push("event.hold_released", new Dictionary<string, object?>
            {
                ["event_id"] = id
            });
        UpdateTray();
        Logger.Info($"event hold released: {token}");
    }

    // ---------------- voice replies (SPEC §6 speak pipeline) ----------------

    private void OnSpeakEnded(string token, string reason)
    {
        _captions.SpeechState(token, false); RenderCaptions();
        PushBus.Push("voice.ended", new Dictionary<string, object?>
        {
            ["speak_id"] = token,
            ["reason"] = reason
        });
        Logger.Info($"voice reply ended: {token} ({reason})");
    }

    private void OnSpeakFailed(string token, string detail)
    {
        _captions.SpeechState(token, false); RenderCaptions();
        PushBus.Push("voice.ended", new Dictionary<string, object?>
        {
            ["speak_id"] = token,
            ["reason"] = "failed",
            ["detail"] = detail
        });
        PushBus.Push("health.degraded", new Dictionary<string, object?> { ["detail"] = "voice: " + detail });
        Logger.Warn($"voice reply failed: {token} ({detail})");
    }

    /// <summary>
    /// Play a voice reply from the agentic system (SPEC §6): the pack's
    /// speak clip for the current phase picks up the phone, loops its
    /// talking segment for exactly as long as the voice audio lasts, then
    /// puts the phone down and returns to the base loop. The reply length
    /// is measured on arrival (ffprobe, in-player decode fallback).
    /// </summary>
    public SpeakReceipt Speak(string audioPath)
    {
        if (CallVideoVisualActive) throw new ApiException("call_in_progress", "The call owns audio playback", 409);
        if (_paused) throw new ApiException("paused", "companion is paused; cannot speak", 409);
        if (!_s.VoiceEnabled)
            throw new ApiException("voice_disabled",
                "voice playback is disabled (PUT /v1/voice {\"enabled\": true})", 409);
        if (_callAnimation.Stage is CallAnimationStage.Leaving or CallAnimationStage.Away ||
            _window.Engine.IsHolding)
            throw new ApiException("hold_active", "she is away on a call", 409);
        if (string.IsNullOrEmpty(audioPath) || !File.Exists(audioPath))
            throw new ApiException("audio_not_found", $"audio file not found: {audioPath}", 404);
        if (new FileInfo(audioPath).Length == 0)
            throw new ApiException("audio_empty", "audio file is empty", 400);

        var phase = EventPhase;
        if (phase == null)
            throw new ApiException("phase_mismatch", "no voice reply during a scene transition", 409);
        if (!_companionVisible || _context == null || _context.IsImageSequence)
        {
            if (_context?.IsImageSequence == true)
            {
                _window.Engine.StopEvent(interrupted: true);
                if (_callAnimation.ReturnPlaying) FinishCallReturn("image voice takeover");
            }
            var visual = _companionVisible ? "image_sequence" : "audio-only";
            var audioToken = $"speak#{++_speakSeq}";
            if (!_window.Engine.BeginAudioOnly(audioPath, audioToken))
                throw new ApiException("renderer_unavailable", "Audio player is not ready", 503);
            var seconds = AudioProbe.DurationSeconds(audioPath);
            PushBus.Push("voice.started", new Dictionary<string, object?>
            {
                ["speak_id"] = audioToken, ["clip"] = visual,
                ["duration_seconds"] = seconds > 0 ? Math.Round(seconds, 3) : null
            });
            return new SpeakReceipt { SpeakId = audioToken, Clip = visual, Playing = true,
                DurationSeconds = seconds > 0 ? Math.Round(seconds, 3) : null };
        }
        var decl = _context?.SpeakForPhase(phase);
        if (decl == null)
            throw new ApiException("unavailable",
                $"active pack declares no prepared speak clips for phase '{phase}' " +
                "(voice.json speak section + scripts/prepare_voice_clips.py)", 409);
        var (introPath, loopPath, outroPath, loopFrom, loopTo, maxLoop) = decl.Value;

        // measure the reply length NOW, on arrival (SPEC §6)
        var duration = AudioProbe.DurationSeconds(audioPath);
        if (duration <= 0)
            duration = _window.Engine.MeasureAudioAsync(audioPath).GetAwaiter().GetResult();

        var voiceLead = _context!.SpeakAudioLeadForPhase(phase);
        var loopLen = Math.Max(0.05, loopTo - loopFrom);
        // Voice starts during pickup; only its remaining duration needs the
        // talking loop. This receipt counts additional passes after the first.
        var remaining = Math.Max(0, duration - voiceLead);
        var loopCount = duration <= 0 ? 0
            : Math.Max(0, (int)Math.Ceiling(remaining / loopLen) - 1);

        // Returning is only presentation.  Interrupt it only after the voice
        // request has passed file, phase, declaration and duration checks, so
        // a rejected request can never make Hashiko disappear prematurely.
        if (_callAnimation.ReturnPlaying)
        {
            _window.Engine.StopEvent(interrupted: true);
            FinishCallReturn("voice-message reply takeover");
        }

        if (_window.Engine.SpeakPlaying) _window.Engine.StopSpeak();
        var token = $"speak#{++_speakSeq}";
        if (!_window.Engine.BeginSpeak(introPath, loopPath, outroPath, audioPath, maxLoop, token, voiceLeadSeconds: voiceLead))
            throw new ApiException("renderer_unavailable", "web player is not ready", 503);

        PushBus.Push("voice.started", new Dictionary<string, object?>
        {
            ["speak_id"] = token,
            ["clip"] = phase,
            ["duration_seconds"] = duration > 0 ? Math.Round(duration, 3) : null,
            ["loop_from"] = loopFrom,
            ["loop_to"] = loopTo,
            ["loop_count"] = loopCount
        });
        Logger.Info($"voice reply on stage: {token} phase={phase} audio={Path.GetFileName(audioPath)} " +
                    $"duration={(duration > 0 ? duration.ToString("F2") : "?")}s loops={loopCount} " +
                    $"clip={Path.GetFileName(introPath)} loop={loopFrom:0.##}..{loopTo:0.##}");
        return new SpeakReceipt
        {
            SpeakId = token,
            Clip = phase,
            DurationSeconds = duration > 0 ? Math.Round(duration, 3) : null,
            LoopFrom = loopFrom,
            LoopTo = loopTo,
            LoopCount = loopCount,
            Playing = true
        };
    }

    /// <summary>
    /// Visual dry-run of the voice-reply visual (tray Preview → voice
    /// reply, day/night): the pack's speak parts play pick-up → talking
    /// loop (one loop pass) → put-down, with no voice audio. Exercises
    /// exactly the mechanism /v1/voice/speak uses.
    /// </summary>
    public void SpeakPreview(string phase)
    {
        if (CallVideoVisualActive) throw new ApiException("call_in_progress", "The call owns presentation", 409);
        if (_paused)
        {
            Logger.Info("speak preview skipped (paused)");
            return;
        }
        if (_window.Engine.IsHolding)
        {
            Logger.Info("speak preview skipped (hold active)");
            return;
        }
        var decl = _context?.SpeakForPhase(phase);
        if (decl == null)
        {
            Logger.Warn($"speak preview unavailable: pack declares no prepared speak clips " +
                        $"for phase '{phase}' (voice.json speak section + prepare_voice_clips.py)");
            return;
        }
        var (introPath, loopPath, outroPath, loopFrom, loopTo, _) = decl.Value;
        // one full pass through the talking segment: the loop seam is
        // frame-matched, so the outro always follows a clean visual join
        var loopSeconds = Math.Max(0.5, loopTo - loopFrom);
        var token = $"speak-preview#{++_speakSeq}";
        if (!_window.Engine.BeginSpeakPreview(introPath, loopPath, outroPath,
                loopSeconds, token))
        {
            Logger.Warn("speak preview failed (renderer not ready)");
            return;
        }
        Logger.Info($"speak preview on stage: {token} phase={phase} loop={loopSeconds:0.##}s (no audio)");
    }

    /// <summary>Diagnostics: open the device context menu at a screen point.</summary>
    public void ShowDeviceMenuAt(System.Drawing.Point p, bool openVolume = false, bool openPreview = false, string[]? previewPath = null) =>
        _tray.ShowMenuAt(p, openVolume, openPreview, previewPath);

    /// <summary>Inspect one base cycle without changing the persistent scene or random scheduling.</summary>
    public void PreviewBaseLoop()
    {
        if (_paused || !_window.Engine.Ready || CallVideoVisualActive || _callAnimation.VisualActive || _window.Engine.IsHolding)
            throw new ApiException("presentation_busy", "The base-loop preview requires an idle presentation", 409);
        if (_context?.IsSimple != true || !System.IO.File.Exists(_context.SceneSimple))
            throw new ApiException("unavailable", "The active pack has no fixed base loop", 409);
        var definition = new EventDefinition { Id = "base_loop_preview", Phase = "simple", Kind = "preview", PausesBase = true };
        var clip = new EventClipRef { Id = "main", Path = _context.SceneSimple, Loop = false, AudioGain = 1, DuckBase = true,
            ImageSequence = _context.Frames?.Scene is { } images ? images with { Playback = "once" } : null };
        if (!FireEvent(definition, clip, "preview"))
            throw new ApiException("presentation_busy", "The base-loop preview could not start", 409);
    }

    public void PreviewEvent(string id)
    {
        // Reserved local preview command; never registered in the random event pool.
        if (id == "base_loop_preview") { PreviewBaseLoop(); return; }
        if (_callAnimation.DepartureLocked)
            throw new ApiException("busy", "the Call departure animation must finish first", 409);
        var def = _scheduler.Find(id);
        if (def == null)
            throw new ApiException("not_found", $"event '{id}' not found", 404);
        if (def.Clips.Count == 0)
            throw new ApiException("unavailable", $"event '{id}' has no clips", 409);
        var clipRef = def.Clips[0];
        if (!string.Equals(def.Phase, EventPhase, StringComparison.OrdinalIgnoreCase))
        {
            var currentPhase = EventPhase ?? "sunset";
            Logger.Info($"preview event {def.Id} is {def.Phase}; " +
                        $"current phase is {currentPhase} (manual preview)");
        }
        FireEvent(def, clipRef, "preview");
    }

    private List<TrayEventItem> BuildEventMenuItems()
    {
        var items = new List<TrayEventItem>();
        foreach (var d in _scheduler.Definitions)
        {
            if (d.Clips.Count == 0) continue;
            items.Add(new TrayEventItem
            {
                Id = d.Id,
                Label = d.DisplayLabel(),
                Phase = d.Phase,
                Kind = d.Kind,
                Condition = d.Condition
            });
        }
        return items;
    }

    private void OnPttStarted()
    {
        StopCallPreview("recording");
        if (_pttRecorder.IsRecording)
        {
            Logger.Info("device: duplicate PTT press ignored");
            return;
        }
        var binding = CurrentHashiBinding();
        if (!binding.IsConfigured)
        {
            _device.CancelPttGesture();
            Logger.Info("device: PTT rejected (no HASHI instance binding)");
            _device.ShowStatus(Loc.T("device.unbound"), autoRestore: false);
            PushBus.Push("device.message_failed", new Dictionary<string, object?>
            {
                ["kind"] = "voice",
                ["error_code"] = "hashi_binding_required"
            });
            return;
        }

        try
        {
            var interactionId = _pttRecorder.Start();
            _activePttBinding = binding; // route is frozen for this entire gesture
            RenderQuickControls();
            Logger.Info($"device: PTT recording started ({interactionId}, instance={binding.InstanceId})");
            _device.ShowStatus(Loc.T("device.recording"), autoRestore: false);
            PushBus.Push("device.ptt_started", new Dictionary<string, object?>
            {
                ["interaction_id"] = interactionId,
                ["instance_id"] = binding.InstanceId
            });
            // A voice reply may interrupt a return animation, but never an
            // outbound call departure (the scheduler enforces that boundary).
            if (!_window.Engine.IsHolding)
                _scheduler.Trigger("device.ptt_started");
        }
        catch (Exception ex)
        {
            _activePttBinding = HashiInstanceBindingSnapshot.Empty;
            _device.CancelPttGesture();
            Logger.Warn($"device: PTT capture failed: {ex.Message}");
            _device.ShowStatus(Loc.T("device.send_failed"), autoRestore: false);
            PushBus.Push("device.message_failed", new Dictionary<string, object?>
            {
                ["kind"] = "voice",
                ["error_code"] = "audio_capture_failed"
            });
        }
    }

    private void OnPttCancelled()
    {
        _activePttBinding = HashiInstanceBindingSnapshot.Empty;
        _pttRecorder.Cancel();
        RenderQuickControls();
        _device.ShowStatus(Loc.T("device.discarded"));
        PushBus.Push("device.ptt_cancelled", new Dictionary<string, object?> { ["submitted"] = false });
    }

    private async void OnPttStopped()
    {
        _quickIngressPending++; RenderQuickControls();
        try { await OnPttStoppedCoreAsync(); }
        finally { _quickIngressPending--; RenderQuickControls(); }
    }

    private async Task OnPttStoppedCoreAsync()
    {
        if (!_pttRecorder.IsRecording) return;
        var binding = _activePttBinding;
        _activePttBinding = HashiInstanceBindingSnapshot.Empty;
        var capture = await _pttRecorder.StopAsync();
        if (capture == null || capture.WavBytes.Length <= 44)
        {
            Logger.Warn("device: PTT capture ended without audio");
            _device.ShowStatus(Loc.T("device.send_failed"), autoRestore: false);
            PushBus.Push("device.message_failed", new Dictionary<string, object?>
            {
                ["kind"] = "voice",
                ["error_code"] = "recording_empty"
            });
            return;
        }

        Logger.Info($"device: PTT released ({capture.DurationMs} ms, {capture.WavBytes.Length} bytes)");
        PushBus.Push("device.ptt_stopped", new Dictionary<string, object?>
        {
            ["interaction_id"] = capture.InteractionId,
            ["duration_ms"] = capture.DurationMs
        });
        PushBus.Push("device.recording_ready", new Dictionary<string, object?>
        {
            ["interaction_id"] = capture.InteractionId,
            ["content_type"] = "audio/wav",
            ["duration_ms"] = capture.DurationMs,
            ["instance_id"] = binding.InstanceId
        });
        _device.ShowStatus(Loc.T("device.sending"), autoRestore: false);
        try
        {
            var receipt = await _hashiIngress.SendVoiceAsync(
                binding, capture.WavBytes, capture.InteractionId);
            if (receipt.VoiceConfirmation != null)
            {
                await ResolveVoiceConfirmationAsync(
                    binding, capture.InteractionId, receipt.VoiceConfirmation);
            }
            else
            {
                ReportHashiDelivery("voice", binding, receipt);
            }
        }
        catch (HashiIngressException ex)
        {
            ReportHashiFailure("voice", binding, capture.InteractionId, ex);
        }
        catch (Exception ex)
        {
            ReportHashiFailure("voice", binding, capture.InteractionId,
                new HashiIngressException("send_failed", ex.Message, false, ex));
        }
    }

    /// <summary>
    /// End an end-hold freeze. When the active pack declares a
    /// "call.hold_released" conditional event for the current phase, that
    /// return clip takes the stage seamlessly: FireEvent releases the
    /// frozen frame the moment the new clip enters, so the empty-chair
    /// freeze never flashes back to the base loop in between. Without a
    /// matching return event the base loop simply resumes.
    /// Used by the hang-up button, the tray menu, the API and the watchdog.
    /// </summary>
    private void ReleaseHoldWithReturn()
    {
        if (!_window.Engine.IsHolding) return;
        var startReturn = _callAnimation.RequestReturn();
        if (!startReturn && _callAnimation.Stage == CallAnimationStage.Idle)
            startReturn = _callAnimation.BeginReturn(EventPhase ?? "");
        if (!_paused && startReturn && StartCallReturn("hold released")) return;
        _window.Engine.ReleaseHold();
        FinishCallReturn("hold released without return event");
    }

    private void OnHangupRequested()
    {
        if (_desktopCall?.Active == true) { _ = RequestDesktopAsync("hangup"); return; }
        Logger.Info("device: hang-up pressed");
        if (_videoSession is { Ended: false } s) { EndVideoCall(s.CallId, s.Context); return; }
        EndCall();
    }

    private readonly SafeVoiceDraftStore _voiceDraftStore = new();
    private int _voiceDraftRestoreVersion;
    private string _deviceTextInteraction = "";
    private bool _deviceTextUncertain;
    private HashiInstanceBindingSnapshot _deviceTextBinding = HashiInstanceBindingSnapshot.Empty;
    private async Task<bool> OnTextSubmitted(string text, string interactionId)
    {
        _quickIngressPending++; RenderQuickControls();
        try { return await OnTextSubmittedCoreAsync(text, interactionId); }
        finally { _quickIngressPending--; RenderQuickControls(); }
    }

    private async Task<bool> OnTextSubmittedCoreAsync(string text, string interactionId)
    {
        StopCallPreview("text_input");
        var binding = CurrentHashiBinding();
        if (_deviceTextInteraction != interactionId || !_deviceTextUncertain)
        { _deviceTextInteraction = interactionId; _deviceTextBinding = binding; }
        else if (binding != _deviceTextBinding)
        { _device.ShowStatus(Loc.T("device.destination_changed"), autoRestore: false); return false; }
        binding = _deviceTextBinding;
        var draftScope = _device.ActiveVoiceDraftScope;
        if (draftScope != null && draftScope.Binding != binding)
        {
            _device.ShowStatus(Loc.T("device.voice_confirmation.scope_changed"), autoRestore: false);
            return false;
        }
        if (!binding.IsConfigured)
        {
            Logger.Info("device: text rejected (no HASHI instance binding)");
            _device.ShowStatus(Loc.T("device.unbound"), autoRestore: false);
            PushBus.Push("device.message_failed", new Dictionary<string, object?>
            {
                ["kind"] = "text",
                ["interaction_id"] = interactionId,
                ["error_code"] = "hashi_binding_required"
            });
            return false;
        }

        Logger.Info($"device: text submitted ({text.Length} chars, instance={binding.InstanceId})");
        PushBus.Push("device.text_submitted", new Dictionary<string, object?>
        {
            ["interaction_id"] = interactionId,
            ["text"] = text,
            ["character_count"] = text.Length,
            ["instance_id"] = binding.InstanceId
        });
        if (!_window.Engine.IsHolding)
            _scheduler.Trigger("device.text_submitted");
        _device.ShowStatus(Loc.T("device.sending"), autoRestore: false);
        try
        {
            var receipt = await _hashiIngress.SendTextAsync(binding, text, interactionId, draftScope: draftScope);
            _deviceTextUncertain = false;
            ReportHashiDelivery("text", binding, receipt);
            _ = CaptionAcceptedInputAsync(binding, receipt, text);
            return true;
        }
        catch (HashiIngressException ex)
        {
            _deviceTextUncertain = ex.OutcomeUnknown;
            ReportHashiFailure("text", binding, interactionId, ex);
            if (ex.Code == "agentpresence_draft_session_changed")
                _device.ShowStatus(Loc.T("device.voice_confirmation.scope_changed"), autoRestore: false);
            else if (ex.Code == "agentpresence_draft_not_supported")
                _device.ShowStatus(Loc.T("device.voice_confirmation.update_required"), autoRestore: false);
        }
        catch (Exception ex)
        {
            _deviceTextUncertain = true;
            ReportHashiFailure("text", binding, interactionId,
                new HashiIngressException("send_failed", ex.Message, true, ex));
        }
        return false;
    }

    private async Task RestoreVoiceDraftAsync()
    {
        var version = ++_voiceDraftRestoreVersion;
        var binding = CurrentHashiBinding();
        if (!binding.IsConfigured) return;
        try
        {
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(4));
            var target = await _quickClient.ReadDesktopAsync(binding, timeout.Token);
            if (version != _voiceDraftRestoreVersion || binding != CurrentHashiBinding() ||
                string.IsNullOrWhiteSpace(target.SessionId) ||
                target.ContextGeneration < 1) return;
            _device.RestoreVoiceDraft(new SafeVoiceDraftScope(binding, target.SessionId, target.ContextGeneration));
        }
        catch (Exception ex)
        {
            // Restoration is optional when HASHI is offline. No stored draft is changed.
            Logger.Info($"device: voice draft context unavailable ({ex.GetType().Name})");
        }
    }

    private async Task UseCurrentSessionForDraftAsync()
    {
        var source = _device.ActiveVoiceDraftScope;
        var binding = CurrentHashiBinding();
        if (source == null) return;
        if (!binding.IsConfigured)
        {
            _device.ShowStatus(Loc.T("device.voice_confirmation.current_unavailable"), autoRestore: false);
            return;
        }
        var version = ++_voiceDraftRestoreVersion;
        try
        {
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(4));
            var target = await _quickClient.ReadDesktopAsync(binding, timeout.Token);
            if (version != _voiceDraftRestoreVersion || binding != CurrentHashiBinding() ||
                _device.ActiveVoiceDraftScope != source) return;
            if (string.IsNullOrWhiteSpace(target.SessionId) || target.ContextGeneration < 1)
            {
                _device.ShowStatus(Loc.T("device.voice_confirmation.current_unavailable"), autoRestore: false);
                return;
            }
            var destination = new SafeVoiceDraftScope(binding, target.SessionId, target.ContextGeneration);
            if (destination == source)
            {
                _device.ShowStatus(Loc.T("device.voice_confirmation.already_current"));
                return;
            }
            var choice = MessageBox.Show(_device,
                Loc.T("device.voice_confirmation.use_current_prompt", binding.InstanceId, target.SessionId),
                Loc.T("device.voice_confirmation.use_current"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (choice == MessageBoxResult.Yes && version == _voiceDraftRestoreVersion &&
                binding == CurrentHashiBinding() && _device.ActiveVoiceDraftScope == source)
                _device.CopyVoiceDraftTo(destination);
        }
        catch (Exception ex)
        {
            Logger.Info($"device: current draft destination unavailable ({ex.GetType().Name})");
            _device.ShowStatus(Loc.T("device.voice_confirmation.current_unavailable"), autoRestore: false);
        }
    }

    private HashiInstanceBindingSnapshot CurrentHashiBinding() =>
        HashiInstanceBindingSnapshot.FromSettings(_s);

    private void RefreshDeviceRoute()
    {
        var binding = CurrentHashiBinding();
        _device.SetRouteLabel(binding.IsConfigured ? binding.InstanceId : "");
    }

    private void ReportHashiDelivery(string kind, HashiInstanceBindingSnapshot binding,
        HashiIngressReceipt receipt)
    {
        Logger.Info($"device: {kind} delivered (interaction={receipt.InteractionId}, instance={binding.InstanceId})");
        _device.ShowStatus(Loc.T("device.sent"));
        PushBus.Push("device.message_sent", new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["interaction_id"] = receipt.InteractionId,
            ["request_id"] = receipt.RequestId,
            ["session_id"] = receipt.SessionId,
            ["run_id"] = receipt.RunId,
            ["instance_id"] = binding.InstanceId
        });
    }

    private async Task ResolveVoiceConfirmationAsync(
        HashiInstanceBindingSnapshot binding,
        string interactionId,
        HashiVoiceConfirmation confirmation)
    {
        Logger.Info($"device: voice awaits Safe Voice confirmation " +
                    $"(interaction={interactionId}, instance={binding.InstanceId})");
        _device.ShowStatus(Loc.T("device.confirmation_required"), autoRestore: false);
        PushBus.Push("device.message_confirmation_required", new Dictionary<string, object?>
        {
            ["kind"] = "voice",
            ["interaction_id"] = interactionId,
            ["instance_id"] = binding.InstanceId,
            ["pending_id"] = confirmation.PendingId
        });
        ++_voiceDraftRestoreVersion;
        var draftScope = new SafeVoiceDraftScope(binding, confirmation.SessionId, confirmation.ContextGeneration);
        var choice = _device.ConfirmVoiceTranscript(confirmation.Transcript,
            () => _device.KeepVoiceDraft(draftScope, confirmation.Transcript, confirmation.PendingId));
        var decision = choice switch
        {
            SafeVoiceChoice.Confirm => "confirm",
            SafeVoiceChoice.Keep => "keep",
            _ => "discard"
        };
        _device.ShowStatus(Loc.T("device.sending"), autoRestore: false);
        try
        {
            var receipt = await _hashiIngress.DecideVoiceAsync(
                binding, confirmation, decision, interactionId);
            if (decision == "keep" && receipt.Kept)
            {
                _device.ShowStatus(Loc.T(_device.LastKeptDraftSeparate
                    ? "device.voice_confirmation.kept_separately"
                    : "device.voice_confirmation.kept"),
                    autoRestore: !_device.LastKeptDraftSeparate);
                PushBus.Push("device.message_draft_kept", new Dictionary<string, object?>
                {
                    ["kind"] = "voice",
                    ["interaction_id"] = interactionId,
                    ["instance_id"] = binding.InstanceId,
                    ["session_id"] = confirmation.SessionId
                });
                return;
            }
            if (decision == "discard" || receipt.Discarded)
            {
                Logger.Info($"device: voice discarded after Safe Voice review " +
                            $"(interaction={interactionId}, instance={binding.InstanceId})");
                _device.ShowStatus(Loc.T("device.discarded"));
                PushBus.Push("device.message_discarded", new Dictionary<string, object?>
                {
                    ["kind"] = "voice",
                    ["interaction_id"] = interactionId,
                    ["instance_id"] = binding.InstanceId,
                    ["pending_id"] = confirmation.PendingId
                });
                return;
            }
            ReportHashiDelivery("voice", binding, receipt);
            _ = CaptionAcceptedInputAsync(binding, receipt, confirmation.Transcript);
        }
        catch (HashiIngressException ex)
        {
            ReportHashiFailure("voice", binding, interactionId, ex);
            if (decision == "keep")
                _device.ShowStatus(Loc.T("device.voice_confirmation.keep_unconfirmed"), autoRestore: false);
        }
        catch (Exception ex)
        {
            ReportHashiFailure("voice", binding, interactionId,
                new HashiIngressException("send_failed", ex.Message, false, ex));
            if (decision == "keep")
                _device.ShowStatus(Loc.T("device.voice_confirmation.keep_unconfirmed"), autoRestore: false);
        }
    }

    private void ReportHashiFailure(string kind, HashiInstanceBindingSnapshot binding,
        string interactionId, HashiIngressException ex)
    {
        Logger.Warn($"device: {kind} delivery failed (interaction={interactionId}, instance={binding.InstanceId}, code={ex.Code}, outcome_unknown={ex.OutcomeUnknown})");
        _device.ShowStatus(Loc.T("device.send_failed_code", ex.Code), autoRestore: false);
        PushBus.Push("device.message_failed", new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["interaction_id"] = interactionId,
            ["error_code"] = ex.Code,
            ["outcome_unknown"] = ex.OutcomeUnknown,
            ["instance_id"] = binding.InstanceId
        });
    }

    private void OnDeviceMenuRequested(System.Drawing.Point p)
    {
        Logger.Info($"device: menu requested at {p.X},{p.Y}");
        _tray.ShowMenuAt(p);
    }

    private void OnWindowMenuRequested(System.Drawing.Point p)
    {
        Logger.Info($"window: menu requested at {p.X},{p.Y}");
        _tray.ShowMenuAt(p);
    }

    private void OnPetMoved(System.Drawing.Point p)
    {
        _s.PetX = p.X;
        _s.PetY = p.Y;
        SaveSettings();
        Logger.Info($"pet moved: {p}");
        ApplyAudioRoute();
    }

    private void OnDeviceMoved(System.Drawing.Point p)
    {
        _s.DeviceX = p.X;
        _s.DeviceY = p.Y;
        SaveSettings();
        Logger.Info($"device moved: {p}");
    }

    /// <summary>
    /// Explicit monitor selection (-1 = auto). One code path for the tray and
    /// for diagnostics, with the topology watcher muted while it settles.
    /// </summary>
    public void SetScreen(int idx)
    {
        BeginExplicitScreenSwitch();
        if (idx < 0)
        {
            _s.ScreenIndex = -1;
            _s.ScreenDevice = null;
            _targetScreen = PickMonitor();
            _s.ScreenDevice = _targetScreen.DeviceName;
        }
        else
        {
            var fresh = EnumerateMonitors();
            var usable = new List<MonitorRef>();
            foreach (var m in fresh)
                if (!string.IsNullOrEmpty(m.DeviceName) && m.Bounds.Width > 0 && m.Bounds.Height > 0)
                    usable.Add(m);
            if (usable.Count > 0) _monitors = usable;
            if (idx >= _monitors.Count) return;
            _s.ScreenIndex = idx;
            _targetScreen = _monitors[idx];
            _s.ScreenDevice = _targetScreen.DeviceName;
        }
        SaveSettings();
        Reconcile();
        UpdateTray();
        PushBus.Push("presence.changed", PresencePayload());
    }

    /// <summary>Select the target screen by API display value: "auto", an
    /// index string, or a monitor device name like \\.\DISPLAY1.</summary>
    private void SetScreenByDisplay(string? display)
    {
        if (string.IsNullOrEmpty(display) || string.Equals(display, "auto", StringComparison.OrdinalIgnoreCase))
        {
            SetScreen(-1);
            return;
        }
        if (int.TryParse(display, out var idx))
        {
            if (idx < 0 || idx >= _monitors.Count)
                throw new ApiException("bad_request", $"display index {idx} out of range", 400);
            SetScreen(idx);
            return;
        }
        for (var i = 0; i < _monitors.Count; i++)
        {
            if (string.Equals(_monitors[i].DeviceName, display, StringComparison.OrdinalIgnoreCase))
            {
                SetScreen(i);
                return;
            }
        }
        throw new ApiException("bad_request", $"unknown display '{display}'", 400);
    }

    /// <summary>Activate another installed Agent Pack without restarting the
    /// playback engine (SPEC §2.3 hot replacement).</summary>
    public void ActivatePack(string packId)
    {
        if (CallVideoVisualActive || _callAnimation.VisualActive || _window.Engine.IsHolding)
            throw new ApiException("call_in_progress", "End the call before changing packs", 409);
        AgentContext ctx;
        try
        {
            ctx = AgentContext.Resolve(_packs, packId);
        }
        catch (Exception ex)
        {
            var info = _packs.Find(packId);
            if (info == null)
                throw new ApiException("pack_not_found", $"pack '{packId}' is not installed", 404);
            throw new ApiException("pack_invalid", ex.Message, 409);
        }

        _desktopPresentation?.Clear(forced: true);
        AbortDesktopVideoVisual();
        _window.Engine.StopAll();
        AbortVideoCall("pack_changed");
        _videoSession = null;
        _callAnimation.Reset();
        ClearCurrentEvent(null);
        _pendingExternal = null;
        _phaseApplyPending = false;
        _phase.EndPreview();
        _phase.SimpleMode = ctx.IsSimple;
        _phase.Current = _phase.InitialFor(DateTime.Now, Parse(_s.DayStart), Parse(_s.NightStart));
        _context = ctx;
        _s.ActivePack = ctx.Pack.Id;
        SaveSettings();
        PackLoader.ActivePackRoot = ctx.IdentityRoot;

        var engine = _window.Engine;
        engine.SetAllowedRoots(ctx.AllowedRoots);
        var scenes = new PackSceneSource(ctx);
        engine.SetSceneClips(scenes);
        _pictureInPicture.Apply();
        engine.SetBootMasters(scenes);
        engine.SetSpeakClips(ctx.SpeakForPhase(ctx.IsSimple ? "simple" : "day").GetValueOrDefault().Intro,
            ctx.SpeakForPhase(ctx.IsSimple ? "simple" : "day").GetValueOrDefault().Loop,
            ctx.SpeakForPhase(ctx.IsSimple ? "simple" : "day").GetValueOrDefault().Outro,
            ctx.SpeakForPhase("night").GetValueOrDefault().Intro,
            ctx.SpeakForPhase("night").GetValueOrDefault().Loop,
            ctx.SpeakForPhase("night").GetValueOrDefault().Outro);
        _scheduler.LoadManifests(ctx.EventManifestPaths, ctx.Frames);
        engine.SetBootGreetings(ResolveBootGreeting(ctx.IsSimple ? ctx.BootGreetingSimple : ctx.BootGreetingDay,
            ctx.IsSimple ? "simple" : "day"), ResolveBootGreeting(ctx.BootGreetingNight, "night"));
        _scheduler.SetPhase(EventPhase);
        _scheduler.SetFrequency(EffectiveProbability);
        Loc.MergePackStrings(ctx.I18n);
        _device.ApplyLanguage();
        RefreshDeviceRoute();
        engine.ReloadForPack();
        engine.SetAgentIdentity(AgentDisplayName, Loc.T("boot.agent_online", AgentDisplayName), AgentLocation);
        ApplyPhase();
        UpdateTray();
        Logger.Info($"pack activated: {packId} (name={ctx.DisplayName})");
        PushBus.Push("agent.changed", new Dictionary<string, object?> { ["pack_id"] = packId });
    }

    private void OnTrayCommand(string cmd)
    {
        if (cmd == "workbench-choose") { ChooseWorkbenchLauncher(); return; }
        if (cmd == "workbench-open") { _ = RequestDesktopAsync("open_workbench"); return; }
        if (cmd == "workbench-mute") { _ = RequestDesktopAsync("toggle_mute"); return; }
        if (cmd == "hold-release" && _desktopCall?.Active == true) { _ = RequestDesktopAsync("hangup"); return; }
        try
        {
            Logger.Info($"tray: {cmd}");
            if (cmd.StartsWith("device-size:", StringComparison.Ordinal) &&
                int.TryParse(cmd["device-size:".Length..], out var deviceSize))
            {
                _s.DeviceSizePercent = deviceSize;
                ApplyDeviceLayout();
                SaveSettings(); _quickWindow?.PlaceBeside(); return;
            }
            if (_pictureInPicture.TryHandleCommand(cmd))
            {
                if (!_pictureInPicture.Enabled || _pictureInPicture.SelectedStream != PictureInPictureController.CalendarWeatherStream)
                    _weatherLocation.Tick(false);
                UpdateTray();
                return;
            }
            switch (cmd)
            {
                case "pip-location":
                    WeatherLocationDialog.ShowFor(_weatherLocation, _device.WindowHwnd != IntPtr.Zero ? _device.WindowHwnd : _window.WindowHwnd, !_window.Engine.UsesGenericPictureInPicture);
                    break;
                case "pause":
                    SetPaused(!_paused);
                    SaveSettings();
                    UpdateTray();
                    break;
                case "form-full":
                    SetForm(CompanionForm.Full);
                    break;
                case "form-half":
                    SetForm(CompanionForm.Half);
                    break;
                case "form-pet":
                    SetForm(CompanionForm.Pet);
                    break;
                case "companion-toggle":
                    SetCompanionVisible(!_companionVisible);
                    break;
                case "device-toggle":
                    _s.DeviceVisible = true;
                    SaveSettings();
                    Reconcile();
                    UpdateTray();
                    break;
                case "hashi-scan":
                    _ = ScanHashiInstancesAsync(autoConnectIfUnreachable: true, explicitScan: true);
                    break;
                case "hashi-configure":
                    if (HashiInstanceDialog.TryShow(
                            _s.HashiInstanceId,
                            _s.HashiBaseUrl,
                            out var instanceId,
                            out var baseUrl,
                            _discoveredInstances))
                    {
                        SetHashiInstanceBinding(instanceId, baseUrl);
                    }
                    break;
                case "hashi-clear":
                    SetHashiInstanceBinding("", "");
                    break;
                case "screen-auto":
                    SetScreen(-1);
                    break;
                case "lang-auto":
                    SetLanguage("auto");
                    break;
                case "lang-zh":
                    SetLanguage("zh");
                    break;
                case "lang-en":
                    SetLanguage("en");
                    break;
                case "lang-ja":
                    SetLanguage("ja");
                    break;
                case "preview-base-loop":
                    PreviewBaseLoop();
                    break;
                case "preview-simple":
                    PreviewPhase("simple");
                    break;
                case "preview-day":
                    PreviewPhase("day");
                    break;
                case "preview-night":
                    PreviewPhase("night");
                    break;
                case "preview-sunrise":
                    PreviewPhase("sunrise");
                    break;
                case "preview-sunset":
                    PreviewPhase("sunset");
                    break;
                case "preview-auto":
                    PreviewPhase("auto");
                    break;
                case "preview-speak":
                    if (EventPhase is "day" or "night" or "simple") SpeakPreview(EventPhase);
                    break;
                case "freq-low":
                    SetFrequency("low", null, null);
                    UpdateTray();
                    break;
                case "freq-medium":
                    SetFrequency("medium", null, null);
                    UpdateTray();
                    break;
                case "freq-high":
                    SetFrequency("high", null, null);
                    UpdateTray();
                    break;
                case "preview-stop":
                    StopCallPreview("user");
                    break;
                case "debug-call":
                    try { Logger.Info($"debug call incoming -> {IncomingCall()}"); }
                    catch (ApiException ex) { Logger.Warn($"debug call failed: {ex.Message}"); }
                    break;
                case "hold-release":
                    EndCall();
                    break;
                case "audio-toggle":
                    _s.AudioEnabled = !_s.AudioEnabled;
                    SaveSettings();
                    Reconcile();
                    UpdateTray();
                    break;
                case "audio-output-auto":
                    SetAudioOutputMode("auto");
                    break;
                case "audio-output-default":
                    SetAudioOutputMode("default");
                    break;
                case "exit":
                    Logger.Info("exit requested");
                    System.Windows.Application.Current.Shutdown();
                    break;
                default:
                    if (cmd.StartsWith("volume:", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(cmd.Substring("volume:".Length), out var volPct))
                    {
                        SetVolumePercent(volPct, save: true);
                        break;
                    }
                    if (cmd.StartsWith("freq-custom:", StringComparison.OrdinalIgnoreCase) &&
                        double.TryParse(cmd.Substring("freq-custom:".Length), out var freqPct))
                    {
                        SetFrequencyFromSlider(freqPct);
                        break;
                    }
                    if (cmd.StartsWith("pack:", StringComparison.OrdinalIgnoreCase))
                    {
                        var packId = cmd.Substring("pack:".Length);
                        try { ActivatePack(packId); }
                        catch (ApiException ex) { Logger.Warn($"pack switch failed: {ex.Message}"); }
                        catch (Exception ex) { Logger.Error($"pack switch failed: {ex.Message}"); }
                        break;
                    }
                    if (cmd.StartsWith("preview-away:", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(':');
                        if (parts.Length == 3) PreviewCall(parts[1], parts[2], away: true);
                        break;
                    }
                    if (cmd.StartsWith("preview-call:", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(':');
                        if (parts.Length == 3) PreviewCall(parts[1], parts[2]);
                        break;
                    }
                    if (cmd.StartsWith("preview-speak:", StringComparison.OrdinalIgnoreCase))
                    {
                        var phase = cmd.Substring("preview-speak:".Length);
                        if (phase is "day" or "night" or "simple") SpeakPreview(phase);
                        break;
                    }
                    if (cmd.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
                    {
                        try { PreviewEvent(cmd.Substring("event:".Length)); }
                        catch (Exception ex) { Logger.Warn($"preview failed: {ex.Message}"); }
                        break;
                    }
                    if (cmd.StartsWith("screen-") &&
                        int.TryParse(cmd.Substring(7), out var idx))
                    {
                        SetScreen(idx);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"tray command {cmd}: {ex.Message}");
        }
    }

    /// <summary>Effective gain, including a non-persistent CLI override.</summary>
    private double EffectiveVolume =>
        _volumeOverridePercent >= 0 ? _volumeOverridePercent / 100.0 : _s.MasterVolume;

    /// <summary>
    /// Set the master gain as a percentage of the clip level. 300% is the
    /// normal background level for these quietly mastered clips; 400% is the
    /// maximum boost (+12 dB) and is protected by a limiter in the player.
    /// </summary>
    public void SetVolumePercent(int percent, bool save)
    {
        percent = Math.Clamp(percent, 0, AppSettings.MaxVolumePercent);
        if (save)
        {
            _s.MasterVolume = percent / 100.0;
            _volumeOverridePercent = -1;
            if (!_s.AudioEnabled && percent > 0) _s.AudioEnabled = true;
        }
        else
        {
            // diagnostics: never persist an override into the user's settings
            _volumeOverridePercent = percent;
        }
        var effective = EffectiveVolume;
        _window.Engine.SetVolume(_s.AudioEnabled ? effective : 0.0);
        _tray.SetVolumeDisplay(percent, _s.AudioEnabled);
        if (save)
        {
            _volumeSaveTimer.Stop();
            _volumeSaveTimer.Start();
            PushBus.Push("volume.changed", new Dictionary<string, object?> { ["volume"] = percent });
        }
    }

    /// <summary>Diagnostics: dump every tray menu text in the active language.</summary>
    public List<string> DumpMenuTexts() => _tray.DumpMenuTexts();

    public void ProbeAudio(string reason) => _ = _window.Engine.ProbeAudioAsync(reason);

    /// <summary>Diagnostics: run-only API port override (never persisted).</summary>
    public void SetApiPortOverride(int port) => _apiPortOverride = port;

    private void UpdateTray()
    {
        var phaseText = _phase.Effective switch
        {
            Phase.Day => Loc.T("phase.day"),
            Phase.Night => Loc.T("phase.night"),
            Phase.Sunrise => Loc.T("phase.sunrise"),
            Phase.Simple => Loc.T("phase.simple"),
            _ => Loc.T("phase.sunset")
        };
        if (_phase.HasOverride) phaseText += Loc.T("phase.preview_suffix");

        var packs = new List<PackMenuItem>();
        foreach (var p in _packs.Packs)
            packs.Add(new PackMenuItem
            {
                Id = p.Id,
                Name = p.DisplayName(),
                Active = string.Equals(p.Id, _s.ActivePack, StringComparison.OrdinalIgnoreCase)
            });

        _tray.Build(new TrayState
        {
            Form = _form.ToString().ToLowerInvariant(),
            PhaseText = phaseText,
            Paused = _paused,
            DeviceVisible = true,
            DeviceSizePercent = _s.DeviceSizePercent,
            CompanionVisible = _companionVisible,
            AudioEnabled = _s.AudioEnabled,
            VolumePercent = (int)Math.Round(EffectiveVolume * 100),
            VolumeMaxPercent = AppSettings.MaxVolumePercent,
            PreviewPhase = _phase.IsPreviewing ? PhaseName(_phase.OverridePhase) : "",
            HoldActive = _window.Engine.IsHolding,
            CallActive = _desktopCall?.Active == true || (_videoSession is { Ended: false }) || _callAnimation.CallActive || _window.Engine.IsHolding,
            CallVisualActive = CallVideoVisualActive || _callAnimation.VisualActive || _window.Engine.IsHolding,
            SpeakDayAvailable = _context?.SpeakForPhase("day") != null,
            SpeakNightAvailable = _context?.SpeakForPhase("night") != null,
            SimpleMode = _context?.IsSimple == true,
            SpeakSimpleAvailable = _context?.SpeakForPhase("simple") != null,
            CallSimpleAvailable = CallPreviewAvailable("simple"),
            AwaySimpleAvailable = CallPreviewAvailable("simple", away: true),
            AwayDayAvailable = CallPreviewAvailable("day", away: true),
            AwayNightAvailable = CallPreviewAvailable("night", away: true),
            CallDayAvailable = CallPreviewAvailable("day"),
            CallNightAvailable = CallPreviewAvailable("night"),
            CallPreviewActive = _callPreviewContext != null,
            CurrentPhase = PhaseName(_phase.Effective),
            FrequencyPreset = _s.FrequencyPreset,
            FrequencyProbability = EffectiveProbability,
            ScreenCount = _monitors.Count,
            ScreenIndex = _s.ScreenIndex,
            Events = BuildEventMenuItems(),
            PictureInPictureEnabled = _pictureInPicture.Enabled,
            PictureInPictureStream = _pictureInPicture.SelectedStream,
            PictureInPictureStreams = _pictureInPicture.AvailableStreams,
            PictureInPictureGeneric = _window.Engine.UsesGenericPictureInPicture,
            PictureInPictureStyle = _s.PictureInPictureStyle,
            Language = _s.Language,
            HashiInstanceId = _s.HashiInstanceId,
            HashiBaseUrl = _s.HashiBaseUrl,
            AudioOutputMode = _s.AudioOutputMode,
            AudioDeviceName = _audioRoute.DeviceName,
            AudioDeviceId = _audioRoute.DeviceId,
            AudioFallback = _audioRoute.FallbackToDefault,
            Packs = packs
        });
        _tray.SetStatus($"{phaseText} · {Loc.T("status.form", _form.Label())}" +
                        (_paused ? Loc.T("status.paused") : ""));
    }

    /// <summary>
    /// Switch the UI language and re-render every language-aware surface
    /// (tray menu, device labels, tray status).
    /// </summary>
    public void SetLanguage(string code, bool save = true)
    {
        // save=false is a run-only override (--lang diagnostics): never touch
        // the user's persisted choice.
        if (save) _s.Language = code;
        Loc.Initialize(code);
        if (save) SaveSettings();
        _window.Engine.SetAgentIdentity(AgentDisplayName, Loc.T("boot.agent_online", AgentDisplayName), AgentLocation);
        _window.ApplyLanguage();
        _captionWindow?.ApplyLanguage();
        _device.ApplyLanguage();
        RefreshDeviceRoute();
        UpdateTray();
        Logger.Info($"language: {code} (effective {Loc.Code(Loc.Effective)})");
    }

    private void SaveSettings() => _s.Save();

    // ================= API backend (IApiHost, SPEC §4) =================

    public string ProductVersion =>
        typeof(CompanionCore).Assembly.GetName().Version?.ToString(3) ?? "unknown";
    public string Language => _s.Language;
    public string ActivePackId => _s.ActivePack;
    public string AgentDisplayName => _context?.DisplayName ?? _s.ActivePack;
    public string AgentLocation => _context?.Location ?? "PLANET_EARTH";
    public bool VideoTtsSupported => _context?.VideoTtsSupported ?? true;
    public string Form => _form.ToString().ToLowerInvariant();
    public string DisplayDevice => _targetScreen.DeviceName;
    public bool Paused => _paused;
    public int VolumePercent => (int)Math.Round(EffectiveVolume * 100);
    public string AudioOutputMode => _s.AudioOutputMode;
    public string AudioDeviceId => _audioRoute.DeviceId;
    // Fallback: DeviceName is already the original default (set in
    // ApplyAudioRoute); DefaultDeviceName would show the pre-restore live value.
    public string AudioDeviceName => _audioRoute.DeviceName;
    public bool AudioFallback => _audioRoute.FallbackToDefault;
    public string HashiInstanceId => _s.HashiInstanceId;
    public string HashiBaseUrl => _s.HashiBaseUrl;
    public string DayStart => _s.DayStart;
    public string NightStart => _s.NightStart;
    public int SunsetDurationSeconds => _s.SunsetDurationSeconds;
    public string? CurrentPhase => PhaseName(_phase.Effective);
    public bool EventPlaying => _window.Engine.IsEventPlaying;
    public bool HoldActive => _window.Engine.IsHolding;
    public string? HoldEventId =>
        _window.Engine.IsHolding ? EventIdFromToken(_window.Engine.HoldToken ?? "") : null;
    public bool RendererReady => _window.Engine.Ready;
    public double UptimeSeconds => (DateTime.Now - _startedAt).TotalSeconds;
    public string FrequencyPreset => _s.FrequencyPreset;
    public double FrequencyProbability => EffectiveProbability;
    public double FrequencyMeanIntervalMinutes => Math.Round(1.0 / EffectiveProbability, 2);

    public List<PackSummary> ListPacks()
    {
        var list = new List<PackSummary>();
        foreach (var p in _packs.Packs)
        {
            var names = new Dictionary<string, string>();
            if (p.Manifest?.Name != null)
                foreach (var kv in p.Manifest.Name)
                    names[kv.Key] = kv.Value;
            list.Add(new PackSummary
            {
                Id = p.Id,
                Kind = p.Manifest?.Kind ?? "full",
                MediaMode = p.Manifest?.MediaMode ?? "video",
                Visibility = p.Visibility,
                Version = p.Manifest?.Version ?? "",
                Extends = p.Manifest?.Extends,
                Valid = p.Valid,
                Error = p.Error,
                Active = string.Equals(p.Id, _s.ActivePack, StringComparison.OrdinalIgnoreCase),
                Name = p.DisplayName(),
                Names = names
            });
        }
        return list;
    }

    private EventSummary Summarize(EventDefinition d, bool withCooldown)
    {
        var ready = true;
        if (withCooldown)
        {
            var last = _scheduler.LastFired(d.Id);
            var gap = Math.Max(0, Math.Max(d.CooldownSeconds, d.MinIntervalSeconds));
            ready = last == null || (DateTime.Now - last.Value).TotalSeconds >= gap;
        }
        return new EventSummary
        {
            Id = d.Id,
            Label = d.DisplayLabel(),
            Phase = d.Phase,
            Kind = d.Kind,
            Condition = d.Condition,
            External = d.ExternalAllowed,
            Weight = d.Weight,
            CooldownSeconds = d.CooldownSeconds,
            Ready = ready,
            Clips = d.Clips.Select(c => c.Id).ToList(),
            ClipDetails = d.Clips.Select(c => new ClipSummary
            {
                Id = c.Id,
                Path = c.Path,
                Exists = c.Exists,
                HoldOnEnd = c.EndHold,
                MediaMode = c.ImageSequence == null ? "video" : "image_sequence",
                Sequence = c.ImageSequence?.Id
            }).ToList()
        };
    }

    public List<EventSummary> ListEvents() =>
        _scheduler.Definitions.Select(d => Summarize(d, withCooldown: true)).ToList();

    public List<EventSummary> EventSlots =>
        _scheduler.Definitions.Select(d => Summarize(d, withCooldown: false)).ToList();

    public VoiceSummary ActiveVoice
    {
        get
        {
            var voice = _context?.Voice;
            var voiceId = !string.IsNullOrEmpty(_s.ActiveVoiceId) ? _s.ActiveVoiceId
                : voice?.DefaultVoice ?? "";
            var def = voice?.Voices.Find(v => string.Equals(v.Id, voiceId, StringComparison.OrdinalIgnoreCase));
            return new VoiceSummary
            {
                VoiceId = voiceId,
                DefaultVoice = voice?.DefaultVoice ?? "",
                Engine = def?.Engine ?? "reserved",
                Pitch = def?.Params.Pitch ?? 1.0,
                Rate = def?.Params.Rate ?? 1.0,
                Enabled = _s.VoiceEnabled
            };
        }
    }

    public List<SceneSlotSummary> SceneSlots => _context?.IsSimple == true
        ? new() { new SceneSlotSummary { Path = _context.SceneSimple,
            Exists = _context.Frames?.Scene.Exists ?? File.Exists(_context.SceneSimple),
            MediaMode = _context.Pack.Manifest?.MediaMode ?? "video", Sequence = _context.Frames?.Scene.Id } }
        : new()
    {
        new SceneSlotSummary { Path = _context?.SceneDay ?? "", Exists = File.Exists(_context?.SceneDay) },
        new SceneSlotSummary { Path = _context?.SceneNight ?? "", Exists = File.Exists(_context?.SceneNight) },
        new SceneSlotSummary { Path = _context?.SceneSunset ?? "", Exists = File.Exists(_context?.SceneSunset) },
        new SceneSlotSummary { Path = _context?.SceneSunrise ?? "", Exists = File.Exists(_context?.SceneSunrise) }
    };

    public void SetPresence(string? form, string? display, bool? paused, int? volume,
        string? audioOutputMode = null)
    {
        if (form != null) SetForm(CompanionFormInfo.Parse(form));
        if (display != null) SetScreenByDisplay(display);
        if (paused != null && paused.Value != _paused)
        {
            SetPaused(paused.Value);
            SaveSettings();
            UpdateTray();
        }
        if (volume != null) SetVolumePercent(volume.Value, save: true);
        if (audioOutputMode != null) SetAudioOutputMode(audioOutputMode, save: true);
    }

    public void SetHashiInstanceBinding(string? instanceId, string? baseUrl)
    {
        HashiInstanceBindingSnapshot binding;
        try
        {
            binding = HashiInstanceBindingSnapshot.Create(instanceId, baseUrl);
        }
        catch (ArgumentException ex)
        {
            throw new ApiException("bad_request", ex.Message, 400);
        }

        if (QuickRouteBusy || (_quickChanging && !_quickInstanceCommit))
            throw new ApiException("busy", "Finish the current input or setting change before switching instances", 409);
        var previousBinding = CurrentHashiBinding();
        _s.HashiInstanceId = binding.InstanceId;
        _s.HashiBaseUrl = binding.BaseUrl;
        try { _s.Save(strict: true); }
        catch
        {
            _s.HashiInstanceId = previousBinding.InstanceId;
            _s.HashiBaseUrl = previousBinding.BaseUrl;
            throw new ApiException("save_failed", "Could not save the HASHI instance selection", 500);
        }
        RefreshDeviceRoute();
        UpdateTray();
        QuickBindingChanged();
        _ = RestoreVoiceDraftAsync();
        Logger.Info(binding.IsConfigured
            ? $"HASHI instance binding: {binding.InstanceId} via {binding.BaseUrl}"
            : "HASHI binding cleared");
        PushBus.Push("hashi.binding_changed", new Dictionary<string, object?>
        {
            ["configured"] = binding.IsConfigured,
            ["instance_id"] = binding.InstanceId,
            ["base_url"] = binding.BaseUrl,
            ["agent_routing_owner"] = "hashi"
        });
    }

    public void SetSchedule(string dayStart, string nightStart, int sunsetDurationSeconds)
    {
        if (!TimeSpan.TryParse(dayStart, out _) || !TimeSpan.TryParse(nightStart, out _))
            throw new ApiException("bad_request", "day_start / night_start must be HH:mm", 400);
        var sunset = Math.Clamp(sunsetDurationSeconds, 5, 3600);

        _s.DayStart = dayStart;
        _s.NightStart = nightStart;
        _s.SunsetDurationSeconds = sunset;
        SaveSettings();

        _phase.Current = _phase.InitialFor(DateTime.Now, Parse(_s.DayStart), Parse(_s.NightStart));
        if (!_phase.HasOverride && !_paused)
        {
            ApplyPhase();
            UpdateTray();
        }
        PushBus.Push("schedule.changed", new Dictionary<string, object?>
        {
            ["day_start"] = dayStart,
            ["night_start"] = nightStart,
            ["sunset_duration_seconds"] = sunset
        });
        Logger.Info($"schedule updated: day={dayStart} night={nightStart} sunset={sunset}s");
    }

    public void SetFrequency(string preset, double? probability, double? meanIntervalMinutes)
    {
        if (preset is not ("low" or "medium" or "high" or "custom"))
            throw new ApiException("bad_request", "preset must be low | medium | high | custom", 400);

        double p;
        if (preset == "custom")
        {
            if ((probability == null) == (meanIntervalMinutes == null))
                throw new ApiException("bad_request",
                    "custom preset needs exactly one of probability or mean_interval_minutes", 400);
            p = probability != null
                ? Math.Clamp(probability.Value, 0.005, 1.0)
                : Math.Clamp(1.0 / Math.Max(0.5, meanIntervalMinutes!.Value), 0.005, 1.0);
        }
        else
        {
            p = preset switch { "low" => 0.05, "high" => 0.30, _ => 0.15 };
        }

        _s.FrequencyPreset = preset;
        _s.FrequencyProbability = probability != null ? Math.Clamp(probability.Value, 0.005, 1.0) : p;
        _s.FrequencyMeanIntervalMinutes = meanIntervalMinutes ?? 0;
        SaveSettings();
        _scheduler.SetFrequency(p);
        PushBus.Push("frequency.changed", new Dictionary<string, object?>
        {
            ["preset"] = preset,
            ["probability"] = Math.Round(p, 4),
            ["mean_interval_minutes"] = Math.Round(1.0 / p, 2)
        });
        Logger.Info($"frequency updated: preset={preset} p={p:F4}");
    }

    /// <summary>
    /// Live custom-frequency slider from the tray: same settings source as
    /// the API, save debounced (the slider fires many times while dragging).
    /// </summary>
    public void SetFrequencyFromSlider(double percent)
    {
        var p = Math.Clamp(percent / 100.0, 0.005, 1.0);
        _s.FrequencyPreset = "custom";
        _s.FrequencyProbability = p;
        _s.FrequencyMeanIntervalMinutes = 0;
        _scheduler.SetFrequency(p);
        _frequencySaveTimer.Stop();
        _frequencySaveTimer.Start();
        PushBus.Push("frequency.changed", new Dictionary<string, object?>
        {
            ["preset"] = "custom",
            ["probability"] = Math.Round(p, 4),
            ["mean_interval_minutes"] = Math.Round(1.0 / p, 2)
        });
        _tray.SetFrequencyDisplay(p);
        Logger.Info($"frequency updated (tray slider): preset=custom p={p:F4}");
    }

    public void ReleaseHold()
    {
        if (!_window.Engine.IsHolding)
            throw new ApiException("not_holding", "no end-hold freeze is active", 409);
        ReleaseHoldWithReturn();
    }

    /// <summary>
    /// Legacy leave/return animation control (SPEC §4.6), now used by /phone.
    /// The scoped /v1/phone API binds the animation to its logical phone call.
    /// Raises the
    /// active pack's "call.video_incoming" conditional event for the current
    /// phase — day/night versions resolve automatically, so callers never
    /// map event ids. The answer clip ends in an end-hold freeze (empty
    /// chair) until EndCall / the hang-up button / the hold watchdog.
    /// </summary>
    public string IncomingCall()
    {
        StopCallPreview("real_call");
        if (CallVideoVisualActive) throw new ApiException("call_in_progress", "A video call owns presentation", 409);
        if (_paused)
            throw new ApiException("paused", "the companion is paused", 409);
        if (_window.Engine.IsHolding || !_callAnimation.CanAcceptIncoming)
            throw new ApiException("call_in_progress", "a call is already in progress", 409);
        var phase = _callAnimation.ReturnPlaying ? _callAnimation.Phase : EventPhase;
        if (phase == null)
            throw new ApiException("phase_mismatch", "no calls during a scene transition", 409);
        var def = FindCallEvent("call.video_incoming", phase);
        if (def == null)
            throw new ApiException("unavailable",
                "the active pack has no video-call answer event for the current phase", 409);
        if (!FireEvent(def, def.Clips[0], "call"))
            throw new ApiException("renderer_unavailable", "the Call departure clip could not start", 503);
        if (!_callAnimation.BeginIncoming(phase))
            throw new ApiException("call_in_progress", "a call is already in progress", 409);
        _device.SetInCall(true);
        UpdateTray();
        PushBus.Push("call.started", new Dictionary<string, object?>
        {
            ["event_id"] = def.Id,
            ["phase"] = phase
        });
        Logger.Info($"call incoming: {def.Id} (phase={phase})");
        return def.Id;
    }

    /// <summary>
    /// Semantic call control (SPEC §4.6): the call ended. Idempotent and
    /// always succeeds. During the hold freeze the pack's return clip (if
    /// declared) takes the stage; while she is still answering, the answer
    /// departure finishes before a deferred return starts; otherwise nothing
    /// changes.
    /// </summary>
    public string EndCall()
    {
        if (CallVideoVisualActive) return "none"; // AV calls require their scoped end endpoint.
        if (_phoneSession is { } phone) phone.Ended = true;
        var disposition = _callAnimation.EndCall();
        _device.SetInCall(false);
        UpdateTray();
        if (disposition == CallEndDisposition.DeferredUntilDepartureCompletes)
        {
            PushBus.Push("call.ended", new Dictionary<string, object?> { ["action"] = "deferred" });
            Logger.Info("call ended: departure remains locked; return deferred until its final frame");
            return "deferred";
        }
        if (disposition == CallEndDisposition.StartReturn)
        {
            StartCallReturn("call ended after departure completed");
            PushBus.Push("call.ended", new Dictionary<string, object?> { ["action"] = "released" });
            Logger.Info("call ended: return clip takes the stage");
            return "released";
        }
        if (_window.Engine.IsHolding)
        {
            _callAnimation.BeginReturn(EventPhase ?? "");
            StartCallReturn("untracked held Call ended");
            PushBus.Push("call.ended", new Dictionary<string, object?> { ["action"] = "released" });
            Logger.Info("call ended: untracked hold released through the return path");
            return "released";
        }
        Logger.Info("call ended: nothing to do (idempotent)");
        return "none";
    }

    public void TriggerEvent(string id, string? reason, out bool queued)
    {
        if (CallVideoVisualActive) throw new ApiException("call_in_progress", "A video call owns presentation", 409);
        queued = false;
        if (_callAnimation.DepartureLocked)
            throw new ApiException("busy", "the Call departure animation must finish first", 409);
        var def = _scheduler.Find(id);
        if (def == null)
            throw new ApiException("event_not_found", $"event '{id}' not found", 409);
        if (!def.ExternalAllowed)
            throw new ApiException("not_external", $"event '{id}' is not externally triggerable", 409);
        var current = EventPhase;
        if (!string.Equals(def.Phase, current, StringComparison.OrdinalIgnoreCase))
            throw new ApiException("phase_mismatch",
                $"event '{id}' is {def.Phase}, current phase is {current ?? "sunset"}", 409);
        if (def.Clips.Count == 0)
            throw new ApiException("unavailable", $"event '{id}' has no clips", 409);

        if (_window.Engine.IsEventPlaying && !def.Interrupts)
        {
            if (_pendingExternal != null &&
                string.Equals(_pendingExternal.Id, def.Id, StringComparison.OrdinalIgnoreCase))
                throw new ApiException("busy", $"event '{id}' is already queued", 409);
            _pendingExternal = def;
            queued = true;
            Logger.Info($"external event queued: {id} (reason={reason ?? "-"})");
            return;
        }
        FireEvent(def, def.Clips[0], "ext");
        Logger.Info($"external event triggered: {id} (reason={reason ?? "-"})");
    }

    public void SetVoice(string voiceId)
    {
        var voices = _context?.Voice?.Voices;
        if (voices == null || voices.Count == 0 ||
            voices.Find(v => string.Equals(v.Id, voiceId, StringComparison.OrdinalIgnoreCase)) == null)
            throw new ApiException("not_found", $"voice '{voiceId}' not declared by the active pack", 404);
        _s.ActiveVoiceId = voiceId;
        SaveSettings();
        Logger.Info($"voice set: {voiceId}");
    }

    /// <summary>Enable/disable voice-reply playback (the DC as a playback
    /// interface for voice messages from the agentic system).</summary>
    public void SetVoiceEnabled(bool enabled)
    {
        if (_s.VoiceEnabled == enabled) return;
        _s.VoiceEnabled = enabled;
        SaveSettings();
        PushBus.Push("voice.changed", new Dictionary<string, object?> { ["enabled"] = enabled });
        Logger.Info($"voice playback: {(enabled ? "enabled" : "disabled")}");
    }

    /// <summary>True while a voice reply is on stage.</summary>
    public bool VoiceSpeaking => _window.Engine.SpeakPlaying;

    /// <summary>
    /// The display the audio route follows: the DC's target screen in
    /// Full/Half, or the screen under the dragged pet window in Pet form.
    /// </summary>
    private string AudioDisplayDevice()
    {
        if (_form == CompanionForm.Pet && _s.PetX >= 0 && _s.PetY >= 0)
        {
            var dev = Native.GetMonitorDeviceAt(_s.PetX + 4, _s.PetY + 4);
            if (!string.IsNullOrEmpty(dev)) return dev;
        }
        return _targetScreen.DeviceName;
    }

    /// <summary>
    /// Re-resolve and apply the audio output device: audio follows the
    /// display the DC occupies; monitors without speakers fall back to
    /// the system default (SPEC v1.1 audio routing). Cheap while
    /// unchanged; pushes only on real changes.
    /// </summary>
    private void ApplyAudioRoute()
    {
        try
        {
            var mode = _s.AudioOutputMode == "default" ? "default" : "auto";
            var display = AudioDisplayDevice();
            var route = _audioRouter.Resolve(mode, display);
            // While paused there is no companion audio: hand the
            // default device back to the user's original choice.
            if (_paused) route.DeviceId = "";
            if (route.DeviceId.Length == 0)
            {
                // Fallback path (speaker-less monitor / pause / mode
                // "default"). If the engine still holds the system default
                // at a monitor endpoint and the live default is neither that
                // endpoint nor our saved original, the user changed the
                // device by hand: adopt it as the new original and never
                // fight it. Otherwise the engine restores the original.
                if (_window.Engine.SystemDefaultSwitched)
                {
                    var live = route.DefaultDeviceId;
                    var held = _window.Engine.AudioEndpointId;
                    if (live.Length > 0 &&
                        !string.Equals(live, held, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(live, _savedDefaultId, StringComparison.OrdinalIgnoreCase))
                    {
                        _savedDefaultId = live;
                        _savedDefaultName = route.DefaultDeviceName;
                        _s.AudioOriginalDefaultId = live;
                        _s.AudioOriginalDefaultName = route.DefaultDeviceName;
                        _s.Save();
                        Logger.Info($"audio: adopted user-chosen default = {route.DefaultDeviceName}");
                    }
                }
                route.DeviceName = _window.Engine.SystemDefaultSwitched && _savedDefaultName.Length > 0
                    ? _savedDefaultName : route.DefaultDeviceName;
            }
            if (route.Mode == _audioRoute.Mode &&
                route.DeviceId == _audioRoute.DeviceId &&
                route.DisplayDevice == _audioRoute.DisplayDevice &&
                route.DeviceName == _audioRoute.DeviceName &&
                route.DefaultDeviceId == _audioRoute.DefaultDeviceId)
                return;

            _audioRoute = route;
            Logger.Info($"audio route: mode={route.Mode} display={display} -> " +
                        $"{(route.DeviceId.Length > 0 ? route.DeviceName : "system default (" + route.DefaultDeviceName + ")")}" +
                        $" fallback={route.FallbackToDefault}");
            _window.Engine.RouteAudio(route.Mode, route.DeviceId, route.DeviceName, _savedDefaultId);
            PushBus.Push("audio.route_changed", new Dictionary<string, object?>
            {
                ["mode"] = route.Mode,
                ["display"] = display,
                ["device_id"] = route.DeviceId,
                ["device_name"] = route.DeviceName,
                ["fallback"] = route.FallbackToDefault
            });
            UpdateTray();
        }
        catch (Exception ex)
        {
            Logger.Warn($"audio route failed: {ex.Message}");
        }
    }

    /// <summary>Choose the audio output mode: "auto" (follow display) or
    /// "default" (system default device). Persisted.</summary>
    public void SetAudioOutputMode(string mode, bool save = true)
    {
        if (mode is not ("auto" or "default"))
            throw new ApiException("bad_request", "audio_output_mode must be auto | default", 400);
        _s.AudioOutputMode = mode;
        if (save) SaveSettings();
        _audioRoute = new AudioRouter.AudioRoute();
        ApplyAudioRoute();
        Logger.Info($"audio output mode: {mode}");
    }

    public void Dispose()
    {
        DisposeDesktopBridge();
        DisposeCaptions();
        DisposeQuickControls();
        try { _api?.Dispose(); } catch { }
        try { _pttRecorder.Dispose(); } catch { }
        try { _hashiIngress.Dispose(); } catch { }
        try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
        try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        try { _window.DisplayPowerStateChanged -= OnDisplayPowerStateChanged; } catch { }
        try { _window.LayoutChanged -= OnWindowLayoutChanged; } catch { }
        try { _window.PetMoved -= OnPetMoved; } catch { }
        try { _device.PositionChanged -= OnDeviceMoved; } catch { }
        try { _device.MenuRequested -= OnDeviceMenuRequested; } catch { }
        try { _window.MenuRequested -= OnWindowMenuRequested; } catch { }
        try { _window.Engine.PictureInPictureMenuRequested -= OnWindowMenuRequested; } catch { }
        try { _timer.Stop(); } catch { }
        try { _layoutSettleTimer.Stop(); } catch { }
        try { _volumeSaveTimer.Stop(); } catch { }
        try { _frequencySaveTimer.Stop(); } catch { }
        try { _s.Save(); } catch { }
        try { _window.Close(); } catch { }
        try { _device.Close(); } catch { }
        try { _weatherLocation.Dispose(); } catch { }
        try { _tray.Dispose(); } catch { }
        Logger.Info("Agent Presence exited");
    }
}
