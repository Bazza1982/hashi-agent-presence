using System;

namespace Hashiko.Pipeline;

/// <summary>
/// Resolves the ambient scene clips (day / night / sunset) and their still
/// images. Kept as an interface so future sources (streamed presence,
/// TTS-driven lipsync clips) can plug into the same playback pipeline
/// without touching the engine.
/// </summary>
public interface IClipSource
{
    Clip? GetScene(Phase phase);

    /// <summary>Absolute path of the still image for a phase, or null.</summary>
    string? GetStill(Phase phase);
}

/// <summary>
/// Resolves the three ambient phases from the asset paths held by settings
/// (kept for the --wallcheck diagnostic and pre-pack settings files).
/// </summary>
public sealed class SceneClipSource : IClipSource
{
    private readonly AppSettings _s;

    public SceneClipSource(AppSettings settings) => _s = settings;

    public Clip? GetScene(Phase phase) => phase switch
    {
        Phase.Day => new Clip("scene.day", ClipKind.Scene, _s.DayVideo),
        Phase.Night => new Clip("scene.night", ClipKind.Scene, _s.NightVideo),
        Phase.Sunset => new Clip("scene.sunset", ClipKind.Scene, _s.TransitionVideo, Loop: false),
        _ => null
    };

    public string? GetStill(Phase phase) => phase switch
    {
        Phase.Day => _s.DayImage,
        Phase.Night => _s.NightImage,
        Phase.Sunset => _s.TransitionImage,
        _ => null
    };
}

/// <summary>
/// Resolves the three ambient phases from the active Agent Pack (with the
/// per-phase still image as the declared fallback). The pack context already
/// walked the fallback chain (pack → base pack → built-in default pack), so
/// this source only mirrors the resolved slots.
/// </summary>
public sealed class PackSceneSource : IClipSource
{
    private readonly Packs.AgentContext _ctx;

    public PackSceneSource(Packs.AgentContext context) => _ctx = context;
    public Packs.ResolvedFrameSequence? SpeechSequence => _ctx.Frames?.Speech;
    public LiveSurfaceDefinition? LiveSurface => _ctx.Frames != null ? null :
        LiveSurfaceDefinition.LoadForScenes(_ctx.IdentityRoot,
            (_ctx.IsSimple ? new[] { _ctx.SceneSimple } : new[] { _ctx.SceneDay, _ctx.SceneNight })
                .Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToArray());

    public Clip? GetScene(Phase phase) => phase switch
    {
        Phase.Simple when _ctx.IsSimple => new Clip("scene.simple", ClipKind.Scene, _ctx.SceneSimple)
            { ImageSequence = _ctx.Frames?.Scene },
        Phase.Day => new Clip("scene.day", ClipKind.Scene, _ctx.SceneDay),
        Phase.Night => new Clip("scene.night", ClipKind.Scene, _ctx.SceneNight),
        Phase.Sunset => new Clip("scene.sunset", ClipKind.Scene, _ctx.SceneSunset, Loop: false),
        Phase.Sunrise => new Clip("scene.sunrise", ClipKind.Scene, _ctx.SceneSunrise, Loop: false),
        _ => null
    };

    public string? GetStill(Phase phase) => phase switch
    {
        Phase.Simple when _ctx.IsSimple => _ctx.StillSimple,
        Phase.Day => _ctx.StillDay,
        Phase.Night => _ctx.StillNight,
        Phase.Sunset => _ctx.StillSunset,
        _ => null
    };
}
