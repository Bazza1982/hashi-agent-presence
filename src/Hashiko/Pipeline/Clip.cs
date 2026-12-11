using System;

namespace Hashiko.Pipeline;

/// <summary>
/// Kind of a clip: an ambient scene loop, a one-shot event clip, or a future
/// answer/speech clip. The kind only affects scheduling semantics; the
/// playback pipeline treats every clip uniformly.
/// </summary>
public enum ClipKind
{
    Scene,
    Event,
    Answer
}

/// <summary>
/// Immutable description of one playable video clip. Paths are absolute file
/// paths; the pipeline loads them into a playback slot on demand.
/// </summary>
public sealed record Clip(
    string Id,
    ClipKind Kind,
    string Path,
    bool Loop = true,
    double Volume = 1.0,
    bool DuckBase = true,
    bool HoldOnEnd = false,
    double HoldAt = 0.0,
    int HoldMaxSeconds = 0,
    string? HoldLoopPath = null)
{
    public Packs.ResolvedFrameSequence? ImageSequence { get; init; }
    public bool Exists => ImageSequence?.Exists ??
        (!string.IsNullOrEmpty(Path) && System.IO.File.Exists(Path));
}
