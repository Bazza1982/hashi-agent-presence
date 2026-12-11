using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Hashiko.Presence;

/// <summary>One video clip reference inside an event definition.</summary>
public class EventClipRef
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public bool Loop { get; set; }
    public string Sequence { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public Packs.ResolvedFrameSequence? ImageSequence { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Exists => ImageSequence?.Exists ?? File.Exists(Path);

    /// <summary>Linear gain applied at playback so the clip's loudness matches
    /// the ambient scene of the same phase (1 = the level baked into the clip).
    /// Scenes are mastered to a -41 dB mean; events carry their own value.</summary>
    public double AudioGain { get; set; } = 1.0;

    /// <summary>Whether the ambient base audio ducks while this clip plays.
    /// Near-silent clips set this to false so the room tone keeps playing
    /// behind them instead of dropping out for no reason.</summary>
    public bool DuckBase { get; set; } = true;

    /// <summary>Freeze the clip's last frame once it ends (e.g. she leaves
    /// the desk to answer a video call). The frozen frame stays on stage
    /// until the hold is released via the API or the tray menu.</summary>
    public bool EndHold { get; set; }

    /// <summary>Optional freeze timestamp in seconds. 0 (default) freezes on
    /// the clip's own last frame; a value freezes exactly there, so a pack can
    /// pin the hold to a clean pose instead of a tail frame.</summary>
    public double HoldAt { get; set; }

    /// <summary>Optional silent video that repeats while this end hold owns
    /// presentation. Empty keeps the existing frozen-frame behavior.</summary>
    public string? HoldLoop { get; set; }

    /// <summary>Safety net for an end-hold: release automatically after this
    /// many seconds when no client ever sends the call-end signal. 0 = use the
    /// product default (1800 s).</summary>
    public int HoldMaxSeconds { get; set; }
}

/// <summary>
/// One event definition from the manifest.
/// </summary>
public class EventDefinition
{
    public string Id { get; set; } = "";

    /// <summary>Human-readable name shown in the tray preview menu.</summary>
    public string Label { get; set; } = "";

    /// <summary>Optional English label; falls back to <see cref="Label"/>.</summary>
    public string LabelEn { get; set; } = "";

    /// <summary>Optional Japanese label; falls back to <see cref="Label"/>.</summary>
    public string LabelJa { get; set; } = "";

    /// <summary>
    /// Required: "day" or "night". An event without a valid phase is rejected
    /// at load time so a daytime action can never appear over the night scene
    /// (and vice versa).
    /// </summary>
    public string Phase { get; set; } = "";

    /// <summary>"periodic" (random idle behaviours) or "conditional" (triggered).</summary>
    public string Kind { get; set; } = "periodic";

    /// <summary>Condition id for conditional events, e.g. "device.ptt_started".</summary>
    public string Condition { get; set; } = "";

    /// <summary>Periodic: minimum seconds between fires (across all events).</summary>
    public double MinIntervalSeconds { get; set; } = 600;

    /// <summary>Periodic: maximum seconds between fires.</summary>
    public double MaxIntervalSeconds { get; set; } = 1800;

    /// <summary>Minimum gap since this event last fired.</summary>
    public double CooldownSeconds { get; set; } = 30;

    /// <summary>Relative chance vs other periodic events.</summary>
    public double Weight { get; set; } = 1;

    /// <summary>Whether a conditional event may displace a playing event.</summary>
    public bool Interrupts { get; set; } = true;

    /// <summary>Whether the ambient base loop pauses while this clip plays.</summary>
    public bool PausesBase { get; set; }

    /// <summary>
    /// Whether an external client may trigger this event through the API.
    /// Null = default by kind (conditional → true, periodic → false).
    /// </summary>
    public bool? External { get; set; }

    /// <summary>Effective external-trigger permission.</summary>
    public bool ExternalAllowed => External ?? Kind == "conditional";

    public List<EventClipRef> Clips { get; set; } = new();

    /// <summary>Label resolved for the current UI language (falls back to any).</summary>
    public string DisplayLabel() => Loc.Effective switch
    {
        UiLanguage.En => FirstNonEmpty(LabelEn, Label, Id),
        UiLanguage.Ja => FirstNonEmpty(LabelJa, Label, Id),
        _ => FirstNonEmpty(Label, LabelEn, Id)
    };

    private static string FirstNonEmpty(params string[] candidates)
    {
        foreach (var c in candidates)
            if (!string.IsNullOrWhiteSpace(c))
                return c;
        return "";
    }
}

public class EventManifest
{
    public string SchemaVersion { get; set; } = "ap-events/1.0";
    public List<EventDefinition> Events { get; set; } = new();
}

/// <summary>
/// Event scheduling (SPEC §5). Loads one or more event manifests (extension
/// packs merge over their base pack) and offers two trigger paths:
///   periodic    — 60-second opportunity windows with probability p; a hit
///                 draws one weighted, cooled-down periodic event
///   conditional — raised synchronously by Trigger(condition)
///   external    — raised by the API through the host core (bypasses cooldown,
///                 honours interrupts)
///
/// Every event must carry phase = "day" or "night". The scheduler is given the
/// current phase by the host and will only consider matching events. Events
/// missing a valid phase are rejected at load time.
/// </summary>
public class EventScheduler
{
    private readonly Random _rng = new();
    private readonly Dictionary<string, DateTime> _lastFired = new();
    private List<EventDefinition> _events = new();
    private DateTime _nextWindow = DateTime.MaxValue;
    private string? _phase;

    /// <summary>Chance that a 60-second opportunity window draws an event
    /// (low 5% / medium 15% / high 30% / custom, SPEC §5).</summary>
    private double _probability = 0.15;

    /// <summary>Raised when an event clip should go on stage.</summary>
    public event Action<EventDefinition, EventClipRef>? EventDue;

    /// <summary>Set by the host: true while an event clip is on stage.</summary>
    public Func<bool>? IsBusy { get; set; }

    public IReadOnlyList<EventDefinition> Definitions => _events;

    /// <summary>Current day/night phase, or null during the sunset transition.</summary>
    public string? CurrentPhase => _phase;

    public string? LoadedPath { get; private set; }
    public string? LoadError { get; private set; }
    public List<string> LoadedPaths { get; } = new();
    public double Probability => _probability;

    /// <summary>
    /// Labels are the only localised text in the manifest, and a tool that
    /// rewrites the file with the wrong code page turns them into mojibake.
    /// Repair them in memory so the menus stay readable even if the file is
    /// damaged, and log it so the file gets fixed properly
    /// (scripts/fix_manifest_encoding.py).
    /// </summary>
    private static void RepairLabels(EventDefinition e)
    {
        var label = TextRepair.Fix(e.Label);
        var labelEn = TextRepair.Fix(e.LabelEn);
        var labelJa = TextRepair.Fix(e.LabelJa);
        if (label != e.Label || labelEn != e.LabelEn || labelJa != e.LabelJa)
            Logger.Warn($"event {e.Id}: manifest label was double-encoded; repaired in memory");
        e.Label = label;
        e.LabelEn = labelEn;
        e.LabelJa = labelJa;
    }

    /// <summary>
    /// Load one or more manifests. With more than one path the FIRST manifest
    /// wins on id conflicts (extension packs merge over their base pack).
    /// </summary>
    private Packs.FramePresentation? _frames;
    public void LoadManifests(IEnumerable<string>? paths, Packs.FramePresentation? frames = null)
    {
        _frames = frames;
        var list = (paths ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrEmpty(p)).ToList();
        _events = new List<EventDefinition>();
        LoadedPaths.Clear();
        LoadError = null;
        if (list.Count == 0)
        {
            LoadedPath = null;
            Logger.Info("no event manifests (scheduler idle)");
            _nextWindow = DateTime.MaxValue;
            return;
        }

        LoadedPath = list[0];
        LoadedPaths.AddRange(list);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in list)
        {
            var loaded = ParseManifest(path);
            if (loaded == null)
            {
                LoadError ??= $"manifest failed: {path}";
                continue;
            }
            foreach (var e in loaded)
            {
                if (seen.Add(e.Id)) _events.Add(e);
                else Logger.Info($"event {e.Id}: duplicate id (kept first definition)");
            }
        }
        Logger.Info($"event manifests loaded: {_events.Count} definition(s) from {list.Count} file(s)");
        foreach (var e in _events)
            Logger.Info($"  event {e.Id} phase={e.Phase} kind={e.Kind} external={e.ExternalAllowed} label={e.Label} clips={e.Clips.Count}");
        ScheduleNextWindow(DateTime.Now);
    }

    /// <summary>Back-compatible single-manifest entry point.</summary>
    public void LoadManifest(string? path) => LoadManifests(path == null ? Enumerable.Empty<string>() : new[] { path });

    private List<EventDefinition>? ParseManifest(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Logger.Info($"event manifest not found (scheduler idle): {path}");
            return new List<EventDefinition>();
        }

        try
        {
            // the manifest uses snake_case keys; without an explicit naming
            // policy every timing/weight field would silently stay at its
            // default value
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
            };
            // explicit UTF-8: the manifest carries Chinese/Japanese labels and
            // must never be decoded with the process ANSI code page
            var manifest = JsonSerializer.Deserialize<EventManifest>(
                File.ReadAllText(path, Encoding.UTF8), options);
            if (!string.IsNullOrEmpty(manifest?.SchemaVersion) &&
                !manifest.SchemaVersion.StartsWith("ap-events/1", StringComparison.OrdinalIgnoreCase) &&
                !manifest.SchemaVersion.StartsWith("hashiko-events/", StringComparison.OrdinalIgnoreCase))
            {
                LoadError = $"unsupported events schema '{manifest.SchemaVersion}' (expected ap-events/1.x)";
                Logger.Error(LoadError);
                return null;
            }
            var raw = manifest?.Events?
                .Where(e => !string.IsNullOrEmpty(e.Id))
                .ToList() ?? new List<EventDefinition>();

            // clip paths may be relative to the manifest folder; resolve them
            // once so the playback engine only ever sees absolute paths
            var baseDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            var accepted = new List<EventDefinition>();
            foreach (var e in raw)
            {
                RepairLabels(e);
                e.Clips ??= new List<EventClipRef>();
                foreach (var c in e.Clips)
                {
                    if (_frames != null)
                    {
                        if (string.IsNullOrEmpty(c.Sequence) || !_frames.Sequences.TryGetValue(c.Sequence, out var sequence))
                            continue;
                        // Presentation owns loop/hold semantics. Reuse the same scheduler.
                        c.ImageSequence = sequence;
                        c.Path = _frames.ManifestPath;
                        c.Loop = sequence.Playback == "loop";
                        c.EndHold = sequence.Playback == "hold";
                        c.HoldAt = 0; c.HoldLoop = null;
                        continue;
                    }
                    // A sequence id cannot fall through to video playback.
                    if (!string.IsNullOrEmpty(c.Sequence)) continue;
                    if (string.IsNullOrWhiteSpace(c.Path)) continue;
                    if (!Path.IsPathRooted(c.Path))
                        c.Path = Path.GetFullPath(Path.Combine(baseDir, c.Path));
                    if (!string.IsNullOrWhiteSpace(c.HoldLoop))
                        c.HoldLoop = Path.GetFullPath(Path.Combine(baseDir, c.HoldLoop));
                }

                if (_frames != null)
                    e.Clips.RemoveAll(c => c.ImageSequence == null);
                else e.Clips.RemoveAll(c => !string.IsNullOrEmpty(c.Sequence));
                var phase = NormalizePhase(e.Phase);
                if (phase == null)
                {
                    Logger.Warn($"event rejected: {e.Id} has no valid phase " +
                                $"(got '{e.Phase}'); every event must be day or night");
                    continue;
                }
                e.Phase = phase;

                if (e.Kind is not ("periodic" or "conditional"))
                {
                    Logger.Warn($"event rejected: {e.Id} kind '{e.Kind}' is not periodic|conditional");
                    continue;
                }

                if (e.Kind == "conditional" && string.IsNullOrWhiteSpace(e.Condition))
                {
                    Logger.Warn($"event rejected: {e.Id} is conditional but declares no trigger");
                    continue;
                }
                if (e.Kind == "conditional") e.Condition = e.Condition.Trim();

                if (e.Clips.Count == 0)
                {
                    Logger.Warn($"event rejected: {e.Id} has no clips");
                    continue;
                }
                accepted.Add(e);
            }
            Logger.Info($"event manifest file parsed: {accepted.Count} definition(s) from {path}");
            return accepted;
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
            Logger.Error($"event manifest load failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Set the active day/night phase. Null means "no events" (sunset
    /// transition). A change re-arms the window timer so night events do not
    /// inherit the day schedule.
    /// </summary>
    public void SetPhase(string? phase)
    {
        var normalized = NormalizePhase(phase);
        if (string.Equals(_phase, normalized, StringComparison.Ordinal)) return;
        _phase = normalized;
        Logger.Info($"event scheduler phase: {_phase ?? "(none)"}");
        ScheduleNextWindow(DateTime.Now);
    }

    private static string? NormalizePhase(string? phase)
    {
        if (string.IsNullOrWhiteSpace(phase)) return null;
        var p = phase.Trim().ToLowerInvariant();
        return p is "day" or "night" or "simple" ? p : null;
    }

    private bool MatchesPhase(EventDefinition e) =>
        _phase != null && string.Equals(e.Phase, _phase, StringComparison.OrdinalIgnoreCase);

    /// <summary>Set the per-opportunity-window probability (SPEC §5).</summary>
    public void SetFrequency(double probability)
    {
        _probability = Math.Clamp(probability, 0.005, 1.0);
        ScheduleNextWindow(DateTime.Now);
        Logger.Info($"event frequency: p={_probability:F3} per 60s window");
    }

    private void ScheduleNextWindow(DateTime now)
    {
        var periodic = _events
            .Where(e => e.Kind == "periodic" && e.Clips.Count > 0 && MatchesPhase(e))
            .ToList();
        if (periodic.Count == 0)
        {
            _nextWindow = DateTime.MaxValue;
            return;
        }
        // One opportunity window every 60 seconds; the first window starts a
        // short while after load so a fresh start does not fire instantly.
        _nextWindow = now.AddSeconds(45 + _rng.NextDouble() * 30);
    }

    /// <summary>Host timer tick.</summary>
    public void Tick(DateTime now)
    {
        if (_events.Count == 0 || _phase == null || now < _nextWindow) return;

        // every 60s one opportunity; draw against the configured probability
        _nextWindow = now.AddSeconds(60);

        if (IsBusy?.Invoke() == true) return;
        if (_rng.NextDouble() >= _probability) return;

        var pick = PickPeriodic(now);
        if (pick != null)
        {
            _lastFired[pick.Id] = now;
            var clip = pick.Clips[_rng.Next(pick.Clips.Count)];
            Logger.Info($"periodic event due: {pick.Id} phase={pick.Phase} clip={clip.Id}");
            EventDue?.Invoke(pick, clip);
        }
    }

    private EventDefinition? PickPeriodic(DateTime now)
    {
        var candidates = _events
            .Where(e => e.Kind == "periodic" && e.Clips.Count > 0 &&
                        MatchesPhase(e) && CooledDown(e, now))
            .ToList();
        if (candidates.Count == 0) return null;

        var total = candidates.Sum(e => Math.Max(0.01, e.Weight));
        var roll = _rng.NextDouble() * total;
        foreach (var e in candidates)
        {
            roll -= Math.Max(0.01, e.Weight);
            if (roll <= 0) return e;
        }
        return candidates[^1];
    }

    /// <summary>The legacy min/max_interval fields act as per-event boundary
    /// gating inside the probability-window model (SPEC §5 兼容过渡).</summary>
    private bool CooledDown(EventDefinition e, DateTime now) =>
        !_lastFired.TryGetValue(e.Id, out var t) ||
        (now - t).TotalSeconds >= Math.Max(0, Math.Max(e.CooldownSeconds, e.MinIntervalSeconds));

    /// <summary>Find a definition by id (used by the tray preview menu).</summary>
    public EventDefinition? Find(string id) =>
        _events.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Last fire time of an event, if any (API cooldown status).</summary>
    public DateTime? LastFired(string id) =>
        _lastFired.TryGetValue(id, out var t) ? t : null;

    /// <summary>Raise a conditional trigger, e.g. "device.ptt_started".
    /// Returns true when a matching event was staged (false = nothing to fire).</summary>
    public bool Trigger(string condition)
    {
        if (_phase == null) return false;
        var matches = _events.Where(e =>
            e.Kind == "conditional" &&
            e.Clips.Count > 0 &&
            MatchesPhase(e) &&
            string.Equals(e.Condition, condition, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return false;
        var match = matches[_rng.Next(matches.Count)];

        var now = DateTime.Now;
        if (!CooledDown(match, now)) return false;
        if (IsBusy?.Invoke() == true && !match.Interrupts) return false;

        _lastFired[match.Id] = now;
        var clip = match.Clips[_rng.Next(match.Clips.Count)];
        Logger.Info($"conditional event triggered: {match.Id} phase={match.Phase} " +
                    $"({condition}) clip={clip.Id}");
        EventDue?.Invoke(match, clip);
        return true;
    }

    /// <summary>Diagnostics: number of loaded events for a phase.</summary>
    public int CountForPhase(string phase) =>
        _events.Count(e => string.Equals(e.Phase, phase, StringComparison.OrdinalIgnoreCase));
}
