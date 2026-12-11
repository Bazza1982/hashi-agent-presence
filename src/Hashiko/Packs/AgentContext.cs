using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Hashiko.Packs;

/// <summary>
/// Runtime resolution of the active pack: identity, scene slots, event
/// manifests, voice declaration and i18n overrides.
///
/// Fallback chain (SPEC §2.2): active pack → extends base pack → built-in
/// default pack. Scenes additionally fall back to the per-phase still image,
/// so the companion never renders nothing.
/// </summary>
public class AgentContext
{
    public PackInfo Pack = null!;
    public PackInfo? BasePack;
    public string IdentityRoot = "";       // full pack dir (extension packs use their base)
    public string EventRoot = "";          // extension dir when the pack adds events

    public bool IsSimple => (BasePack?.Manifest ?? Pack.Manifest)?.Kind == "simple";
    public bool IsImageSequence => Pack.Manifest?.MediaMode == "image_sequence";
    public bool VideoTtsSupported =>
        (BasePack?.Manifest ?? Pack.Manifest)?.VideoTtsSupported ?? true;
    public FramePresentation? Frames => Pack.Frames;
    public string SceneSimple = "", StillSimple = "";
    public string SceneDay = "", SceneNight = "", SceneSunset = "", SceneSunrise = "";
    public string StillDay = "", StillNight = "", StillSunset = "";
    public List<string> EventManifestPaths = new();
    public VoiceFile? Voice;
    public Dictionary<string, Dictionary<string, string>>? I18n;

    // ---- voice-reply speak slots (voice.json "speak", ap-voice/1.1) ----
    public string SpeakDay = "", SpeakNight = "", SpeakSimple = "";
    public double SpeakSimpleLoopFrom, SpeakSimpleLoopTo;
    public double SpeakDayLoopFrom, SpeakDayLoopTo, SpeakNightLoopFrom, SpeakNightLoopTo;
    public double SpeakMaxLoopSeconds = 600;

    public string BootGreetingDay = "", BootGreetingNight = "", BootGreetingSimple = "";

    /// <summary>Display name in the current UI language.</summary>
    public string DisplayName => Pack.DisplayName();
    public string Location => (BasePack ?? Pack).ResolvedLocation;

    /// <summary>
    /// Directories the web player may serve clips from, in lookup priority
    /// order. Every clip the context can play lives under one of these roots.
    /// </summary>
    public List<string> AllowedRoots { get; } = new();

    public static AgentContext Resolve(PackLoader loader, string packId)
    {
        var info = loader.Find(packId);
        if (info == null)
            throw new InvalidOperationException($"pack '{packId}' is not installed");
        if (!info.Valid || info.Manifest == null)
            throw new InvalidOperationException(
                $"pack '{packId}' is invalid: {info.Error ?? "unknown error"}");

        var ctx = new AgentContext { Pack = info };

        // extension packs borrow the identity of their base pack
        if (info.Manifest.Kind == "extension" && !string.IsNullOrWhiteSpace(info.Manifest.Extends))
        {
            ctx.BasePack = loader.Find(info.Manifest.Extends);
            if (ctx.BasePack == null || !ctx.BasePack.Valid)
                throw new InvalidOperationException(
                    $"pack '{packId}' extends missing/invalid '{info.Manifest.Extends}'");
            ctx.IdentityRoot = ctx.BasePack.Directory;
        }
        else
        {
            ctx.IdentityRoot = info.Directory;
        }

        var builtinRoot = PackLoader.FindDefaultPackRoot();

        // allowed roots in priority order: extension dir, base/identity dir,
        // built-in default dir (so fallback media is always reachable)
        var roots = new List<string>();
        if (Directory.Exists(info.Directory)) roots.Add(info.Directory);
        if (!string.IsNullOrEmpty(ctx.BasePack?.Directory) &&
            Directory.Exists(ctx.BasePack.Directory) &&
            !roots.Contains(ctx.BasePack.Directory))
            roots.Add(ctx.BasePack.Directory);
        if (!ctx.IsSimple && !string.IsNullOrEmpty(builtinRoot) && Directory.Exists(builtinRoot) &&
            !roots.Contains(builtinRoot))
            roots.Add(builtinRoot);
        ctx.AllowedRoots.AddRange(roots);

        // ---- scenes (with still fallback per phase) ----
        if (ctx.IsImageSequence)
        {
            var frames = ctx.Frames ?? throw new InvalidOperationException("Image pack has no validated presentation");
            ctx.SceneSimple = frames.ManifestPath;
            ctx.StillSimple = frames.Anchor;
        }
        else if (ctx.IsSimple)
        {
            ctx.SceneSimple = CheckFile(ctx.IdentityRoot, "scenes", "simple.mp4") ??
                throw new InvalidOperationException("Simple pack has no own base loop");
            ctx.StillSimple = CheckFile(ctx.IdentityRoot, "scenes", "simple.png") ??
                throw new InvalidOperationException("Simple pack has no own fallback image");
        }
        foreach (var (scene, still) in ctx.IsSimple
            ? Array.Empty<(string, string)>()
            : new[] { ("day", "day"), ("night", "night"), ("sunset", "sunset"), ("sunrise", "night") })
        {
            var v = FindFile(roots, Path.Combine("scenes", scene + ".mp4"));
            var p = FindFile(roots, Path.Combine("scenes", still + ".png"));
            // legacy asset naming (pre-pack layouts) as a final courtesy
            v ??= FindLegacyScene(roots, scene);
            switch (scene)
            {
                case "day": ctx.SceneDay = v ?? p ?? ""; ctx.StillDay = p ?? ""; break;
                case "night": ctx.SceneNight = v ?? p ?? ""; ctx.StillNight = p ?? ""; break;
                case "sunrise": ctx.SceneSunrise = v ?? ""; break;
                default: ctx.SceneSunset = v ?? p ?? ""; ctx.StillSunset = p ?? ""; break;
            }
        }

        // ---- events ----
        var extensionManifest = info.Manifest.Kind == "extension"
            ? CheckFile(info.Directory, "events", "manifest.json")
            : null;
        var baseManifest = CheckFile(ctx.IdentityRoot, "events", "manifest.json");
        if (!string.IsNullOrEmpty(extensionManifest)) ctx.EventManifestPaths.Add(extensionManifest);
        if (!string.IsNullOrEmpty(baseManifest) && !ctx.EventManifestPaths.Contains(baseManifest))
            ctx.EventManifestPaths.Add(baseManifest);
        if (!ctx.IsSimple && ctx.EventManifestPaths.Count == 0 && !string.IsNullOrEmpty(builtinRoot))
        {
            var builtinManifest = CheckFile(builtinRoot, "events", "manifest.json");
            if (!string.IsNullOrEmpty(builtinManifest)) ctx.EventManifestPaths.Add(builtinManifest);
        }

        // ---- voice (+ speak slots, resolved against the voice.json dir) ----
        string voiceRoot = "";
        foreach (var root in roots)
        {
            var vp = Path.Combine(root, "voice", "voice.json");
            if (!File.Exists(vp)) continue;
            try
            {
                ctx.Voice = JsonSerializer.Deserialize<VoiceFile>(
                    File.ReadAllText(vp, Encoding.UTF8));
                if (ctx.Voice != null)
                {
                    voiceRoot = Path.GetDirectoryName(Path.GetFullPath(vp)) ?? "";
                    break;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"pack {info.Id}: voice.json unreadable: {ex.Message}");
            }
        }
        ctx.ResolveSpeakClips(voiceRoot);

        // ---- i18n overrides ----
        foreach (var root in roots)
        {
            var ip = Path.Combine(root, "i18n", "strings.json");
            if (!File.Exists(ip)) continue;
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
                    File.ReadAllText(ip, Encoding.UTF8));
                if (parsed != null)
                {
                    ctx.I18n ??= new Dictionary<string, Dictionary<string, string>>();
                    foreach (var (lang, table) in parsed)
                        ctx.I18n[lang] = table;
                    break;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"pack {info.Id}: i18n/strings.json unreadable: {ex.Message}");
            }
        }

        ctx.BootGreetingDay = info.Manifest.Boot?.GreetingDay ?? "";
        ctx.BootGreetingNight = info.Manifest.Boot?.GreetingNight ?? "";
        ctx.BootGreetingSimple = info.Manifest.Boot?.GreetingSimple ?? "";

        Logger.Info($"agent context: pack={info.Id} identity={ctx.IdentityRoot} " +
                    $"events={ctx.EventManifestPaths.Count} voice={(ctx.Voice == null ? "none" : ctx.Voice.DefaultVoice)} " +
                    $"speak={(ctx.SpeakDay.Length > 0 ? "day" : "-")}/{(ctx.SpeakNight.Length > 0 ? "night" : "-")}");
        return ctx;
    }

    /// <summary>Resolve the speak clips declared by voice.json against its
    /// own directory, so clip paths stay relative inside the pack.</summary>
    private void ResolveSpeakClips(string voiceRoot)
    {
        if (Voice?.Speak == null || voiceRoot.Length == 0) return;
        foreach (var (phase, decl) in Voice.Speak)
        {
            if (decl == null || string.IsNullOrWhiteSpace(decl.Clip)) continue;
            var path = Path.IsPathRooted(decl.Clip)
                ? decl.Clip
                : Path.Combine(voiceRoot, decl.Clip);
            path = Path.GetFullPath(path);
            var loopLen = decl.LoopTo - decl.LoopFrom;
            if (loopLen < 0.1)
            {
                Logger.Warn($"pack {Pack.Id}: speak '{phase}' ignored (loop_to - loop_from < 0.1s)");
                continue;
            }
            var maxLoop = Math.Clamp(decl.MaxLoopSeconds, 30, 3600);
            if (string.Equals(phase, "day", StringComparison.OrdinalIgnoreCase))
            {
                SpeakDay = path;
                SpeakDayLoopFrom = decl.LoopFrom;
                SpeakDayLoopTo = decl.LoopTo;
            }
            else if (IsSimple && string.Equals(phase, "simple", StringComparison.OrdinalIgnoreCase))
            {
                SpeakSimple = path;
                SpeakSimpleLoopFrom = decl.LoopFrom;
                SpeakSimpleLoopTo = decl.LoopTo;
            }
            else if (string.Equals(phase, "night", StringComparison.OrdinalIgnoreCase))
            {
                SpeakNight = path;
                SpeakNightLoopFrom = decl.LoopFrom;
                SpeakNightLoopTo = decl.LoopTo;
            }
            else
            {
                Logger.Warn($"pack {Pack.Id}: speak phase '{phase}' ignored (must be day|night)");
                continue;
            }
            SpeakMaxLoopSeconds = Math.Max(SpeakMaxLoopSeconds, maxLoop);
            Logger.Info($"pack {Pack.Id}: speak {phase} clip={Path.GetFileName(path)} " +
                        $"loop={decl.LoopFrom:0.##}..{decl.LoopTo:0.##}s max={maxLoop:0}s");
        }
    }

    /// <summary>Per-clip voice cue; missing/unsafe values keep the loop-frame gate.</summary>
    public double SpeakAudioLeadForPhase(string phase)
    {
        if (Voice?.Speak == null) return 0;
        var decl = Voice.Speak.FirstOrDefault(kv =>
            string.Equals(kv.Key, phase, StringComparison.OrdinalIgnoreCase)).Value;
        if (decl == null || !double.IsFinite(decl.AudioLeadSeconds) ||
            !double.IsFinite(decl.LoopFrom) || decl.AudioLeadSeconds < 0)
            return 0;
        return Math.Min(decl.AudioLeadSeconds, Math.Max(0, decl.LoopFrom));
    }

    /// <summary>Zero-seek speak parts (intro / loop / outro, split by
    /// scripts/prepare_voice_clips.py) for the current event phase, or null
    /// when the pack declares none or the parts are missing.</summary>
    public (string Intro, string Loop, string Outro, double LoopFrom, double LoopTo,
        double MaxLoopSeconds)? SpeakForPhase(string phase)
    {
        if (IsSimple)
            return string.Equals(phase, "simple", StringComparison.OrdinalIgnoreCase) && SpeakSimple.Length > 0
                ? SpeakParts(SpeakSimple, SpeakSimpleLoopFrom, SpeakSimpleLoopTo) : null;
        if (string.Equals(phase, "day", StringComparison.OrdinalIgnoreCase) && SpeakDay.Length > 0)
            return SpeakParts(SpeakDay, SpeakDayLoopFrom, SpeakDayLoopTo);
        if (string.Equals(phase, "night", StringComparison.OrdinalIgnoreCase) && SpeakNight.Length > 0)
            return SpeakParts(SpeakNight, SpeakNightLoopFrom, SpeakNightLoopTo);
        return null;
    }

    /// <summary>Resolve the three zero-seek parts derived from the declared
    /// speak clip; null when the pack was not processed with the prepare
    /// script (splitting) yet.</summary>
    public (string Intro, string Loop, string Outro, double LoopFrom, double LoopTo,
        double MaxLoopSeconds)? SpeakParts(string clip, double loopFrom, double loopTo)
    {
        var intro = PartPath(clip, "_intro");
        var loop = PartPath(clip, "_loop");
        var outro = PartPath(clip, "_outro");
        if (!File.Exists(intro) || !File.Exists(loop) || !File.Exists(outro))
        {
            Logger.Warn($"pack {Pack.Id}: speak clip '{Path.GetFileName(clip)}' is missing its " +
                        "_intro/_loop/_outro parts (run scripts/prepare_voice_clips.py)");
            return null;
        }
        return (intro, loop, outro, loopFrom, loopTo, SpeakMaxLoopSeconds);
    }

    private static string PartPath(string clip, string suffix) =>
        Path.Combine(Path.GetDirectoryName(clip) ?? "",
            Path.GetFileNameWithoutExtension(clip) + suffix + Path.GetExtension(clip));

    private static string? CheckFile(string root, params string[] parts)
    {
        var p = Path.Combine(root, Path.Combine(parts));
        return File.Exists(p) ? Path.GetFullPath(p) : null;
    }

    private static string? FindFile(List<string> roots, string relative)
    {
        foreach (var root in roots)
        {
            var p = Path.Combine(root, relative);
            if (File.Exists(p)) return Path.GetFullPath(p);
        }
        return null;
    }

    private static string? FindLegacyScene(List<string> roots, string scene)
    {
        // pre-pack asset naming used before the packs/ layout existed
        foreach (var root in roots)
        {
            foreach (var name in new[]
                     {
                         Path.Combine("normalized", scene + ".mp4"),
                         scene switch
                         {
                             "day" => "Hashiko full size - day basic.mp4",
                             "night" => "Hashiko full size - night basic.mp4",
                             _ => "Hashiko full size - day night transition.mp4"
                         }
                     })
            {
                var p = Path.Combine(root, name);
                if (File.Exists(p)) return Path.GetFullPath(p);
            }
        }
        return null;
    }
}
