using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Hashiko.Packs;

/// <summary>pack.json (schema ap-pack/1) — see docs/SPEC-AgentPresence.md §3.</summary>
public class PackManifest
{
    [JsonPropertyName("schema")] public string Schema { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("ap_version_min")] public string ApVersionMin { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "full";
    [JsonPropertyName("video_tts_supported")] public bool VideoTtsSupported { get; set; } = true;
    [JsonPropertyName("media_mode")] public string MediaMode { get; set; } = "video";
    [JsonPropertyName("required_capabilities")] public List<string> RequiredCapabilities { get; set; } = new();
    [JsonPropertyName("presentation_manifest")] public string? PresentationManifest { get; set; }
    [JsonPropertyName("extends")] public string? Extends { get; set; }
    [JsonPropertyName("name")] public Dictionary<string, string>? Name { get; set; }
    [JsonPropertyName("location")] public string? Location { get; set; }
    [JsonPropertyName("description")] public Dictionary<string, string>? Description { get; set; }
    [JsonPropertyName("authors")] public List<string>? Authors { get; set; }
    [JsonPropertyName("license")] public string? License { get; set; }

    /// <summary>Optional boot experience declaration (pack.json "boot").</summary>
    [JsonPropertyName("boot")] public BootDecl? Boot { get; set; }
}

/// <summary>One installed pack plus its validation verdict.</summary>
public class PackInfo
{
    public string Id = "";
    public string Directory = "";
    public bool UserInstalled;
    /// <summary>Distribution only; private packs remain available locally.</summary>
    public string Visibility = "public";
    public PackManifest? Manifest;
    public bool Valid;
    public string? Error;
    public FramePresentation? Frames;

    /// <summary>Optional character location; legacy packs use a neutral node.</summary>
    public string ResolvedLocation => string.IsNullOrWhiteSpace(Manifest?.Location)
        ? "PLANET_EARTH" : Manifest.Location.Trim();

    /// <summary>Display name for the current UI language (zh → en → ja → id).</summary>
    public string DisplayName()
    {
        var n = Manifest?.Name;
        if (n == null) return Id;
        switch (Loc.Effective)
        {
            case UiLanguage.Zh: if (n.TryGetValue("zh", out var z) && !string.IsNullOrWhiteSpace(z)) return z; break;
            case UiLanguage.Ja: if (n.TryGetValue("ja", out var j) && !string.IsNullOrWhiteSpace(j)) return j; break;
        }
        if (n.TryGetValue("en", out var e) && !string.IsNullOrWhiteSpace(e)) return e;
        foreach (var kv in n) if (!string.IsNullOrWhiteSpace(kv.Value)) return kv.Value;
        return Id;
    }
}

/// <summary>voice.json (schema ap-voice/1) — see docs/SPEC-AgentPresence.md §3.5.</summary>
public class VoiceParams
{
    [JsonPropertyName("pitch")] public double Pitch { get; set; } = 1.0;
    [JsonPropertyName("rate")] public double Rate { get; set; } = 1.0;
}

public class VoiceDefinition
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("engine")] public string Engine { get; set; } = "reserved";
    [JsonPropertyName("params")] public VoiceParams Params { get; set; } = new();

    /// <summary>context id → language → line list.</summary>
    [JsonPropertyName("lines")]
    public Dictionary<string, Dictionary<string, List<string>>>? Lines { get; set; }
}

/// <summary>
/// One speak-clip declaration (voice.json "speak" section, ap-voice/1.1).
/// The clip shows the agent pick up her phone, talk with the phone covering
/// her mouth (the loop segment loop_from → loop_to is therefore invisible),
/// and put it down again. An optional audio lead starts voice during pickup;
/// otherwise the first loop frame is the voice-start marker. The player loops
/// the middle segment for the remaining incoming
/// voice audio lasts (SPEC §6).
/// </summary>
public class SpeakClipDecl
{
    /// <summary>Video path, relative to the voice.json directory.</summary>
    [JsonPropertyName("clip")] public string Clip { get; set; } = "";

    /// <summary>Start of the loopable talking segment (seconds).</summary>
    [JsonPropertyName("loop_from")] public double LoopFrom { get; set; }

    /// <summary>Seconds before the intro ends to start audio (default 0).</summary>
    [JsonPropertyName("audio_lead_seconds")] public double AudioLeadSeconds { get; set; }

    /// <summary>End of the loopable talking segment (seconds).</summary>
    [JsonPropertyName("loop_to")] public double LoopTo { get; set; }

    /// <summary>Safety cap on total loop time; the voice is cut and the
    /// closing segment plays if a reply ever exceeds this.</summary>
    [JsonPropertyName("max_loop_seconds")] public double MaxLoopSeconds { get; set; } = 600;
}

public class VoiceFile
{
    [JsonPropertyName("schema")] public string Schema { get; set; } = "";
    [JsonPropertyName("default_voice")] public string DefaultVoice { get; set; } = "";
    [JsonPropertyName("voices")] public List<VoiceDefinition> Voices { get; set; } = new();

    /// <summary>phase ("day" | "night") → speaking visual + loop points.</summary>
    [JsonPropertyName("speak")]
    public Dictionary<string, SpeakClipDecl>? Speak { get; set; }
}

/// <summary>boot 体验声明（pack.json "boot"）：启动后的一次性问候。</summary>
public class BootDecl
{
    /// <summary>Optional phase-matched periodic event ids played once after boot.</summary>
    [JsonPropertyName("greeting_day")] public string? GreetingDay { get; set; }
    [JsonPropertyName("greeting_night")] public string? GreetingNight { get; set; }
    [JsonPropertyName("greeting_simple")] public string? GreetingSimple { get; set; }
}
