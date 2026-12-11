using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace Hashiko.Packs;

/// <summary>Native PNG presentation contract. Paths stay inside this identity;
/// only the current action is decoded by the renderer (96 MiB pixel budget).</summary>
public sealed class FramePresentation
{
    public const string Capability = "image_sequences.v1";
    public const long MaxDecodedBytes = 96L * 1024 * 1024;
    public string Anchor { get; private set; } = "";
    public string ManifestPath { get; private set; } = "";
    public int Width { get; private set; }
    public int Height { get; private set; }
    public ResolvedFrameSequence Scene { get; private set; } = null!;
    public ResolvedFrameSequence? Speech { get; private set; }
    public Dictionary<string, ResolvedFrameSequence> Sequences { get; } = new(StringComparer.Ordinal);
    public List<string> Warnings { get; } = new();

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static FramePresentation Load(string root, string manifest)
    {
        var result = new FramePresentation { ManifestPath = OwnFile(root, manifest, ".json") };
        if (new FileInfo(result.ManifestPath).Length > 1024 * 1024)
            throw new InvalidDataException("frame manifest exceeds 1 MiB");
        var data = JsonSerializer.Deserialize<FramePresentationDecl>(
            File.ReadAllText(result.ManifestPath), JsonOptions) ?? throw new InvalidDataException("empty frame manifest");
        if (data.Schema != "ap-frames/1") throw new InvalidDataException("expected ap-frames/1");
        if (data.Width < 1 || data.Height < 1 || data.Width > 4096 || data.Height > 4096 ||
            (long)data.Width * data.Height > 8_388_608)
            throw new InvalidDataException("frame dimensions exceed 4096 per side / 8 megapixels");
        result.Width = data.Width; result.Height = data.Height;
        result.Anchor = OwnFile(root, data.Anchor, ".png");
        var decoded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void CheckImage(string path)
        {
            if (!decoded.Add(path)) return;
            if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("PNG exceeds 32 MiB");
            using var stream = File.OpenRead(path);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            if (decoder.Frames.Count != 1 || frame.PixelWidth != data.Width || frame.PixelHeight != data.Height)
                throw new InvalidDataException("PNG dimensions differ from the anchor: " + Path.GetFileName(path));
            // Copy the whole frame, so truncated IDAT data cannot pass a header-only check.
            var stride = (frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8;
            frame.CopyPixels(new byte[checked(stride * frame.PixelHeight)], stride, 0);
        }
        CheckImage(result.Anchor);
        if (data.Sequences == null || data.Sequences.Count is < 1 or > 64)
            throw new InvalidDataException("frame manifest requires 1..64 sequences");
        foreach (var (id, decl) in data.Sequences)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(id) || id.Length > 64 || decl == null)
                    throw new InvalidDataException("invalid sequence id");
                if (decl.Playback is not ("once" or "loop" or "hold"))
                    throw new InvalidDataException("playback must be once, loop or hold");
                if (decl.Frames == null || decl.Frames.Count is < 1 or > 128)
                    throw new InvalidDataException("requires 1..128 frames");
                var frames = new List<ResolvedFrame>();
                foreach (var f in decl.Frames)
                {
                    if (f == null || f.HoldMs is < 20 or > 60000)
                        throw new InvalidDataException("hold_ms must be an integer in 20..60000");
                    var path = OwnFile(root, f.File, ".png");
                    CheckImage(path);
                    frames.Add(new(path, f.HoldMs));
                }
                var unique = frames.Select(f => f.Path).Append(result.Anchor).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if (unique * (long)data.Width * data.Height * 4 > MaxDecodedBytes)
                    throw new InvalidDataException("sequence exceeds 96 MiB decoded pixel budget");
                if (frames.Sum(f => f.HoldMs) > 300000)
                    throw new InvalidDataException("sequence exceeds five minutes");
                var transition = decl.Transition ?? new FrameTransitionDecl();
                if (transition.Type is not ("cut" or "crossfade") ||
                    transition.Type == "cut" && transition.DurationMs != 0 ||
                    transition.Type == "crossfade" &&
                    (transition.DurationMs is < 1 or > 200 || frames.Any(f => f.HoldMs < transition.DurationMs * 2)))
                    throw new InvalidDataException("invalid transition (crossfade <= 200ms and half of every hold)");
                string? audio = null;
                var gain = 1.0;
                if (decl.Audio != null)
                {
                    if (!double.IsFinite(decl.Audio.Gain) || decl.Audio.Gain is < 0 or > 4)
                        throw new InvalidDataException("audio gain must be 0..4");
                    gain = decl.Audio.Gain;
                    // Invalid/missing optional sound is reported; it cannot disable a visual action.
                    try
                    {
                        audio = OwnFile(root, decl.Audio.File, ".wav", ".mp3", ".m4a", ".ogg");
                        if (new FileInfo(audio).Length > 32 * 1024 * 1024)
                        {
                            audio = null;
                            throw new InvalidDataException("optional sound exceeds 32 MiB");
                        }
                    }
                    catch (Exception ex) { result.Warnings.Add(id + ": optional audio unavailable: " + ex.Message); }
                }
                result.Sequences.Add(id, new(id, result.Anchor, data.Width, data.Height, decl.Playback,
                    frames, transition.Type, transition.DurationMs, audio, gain));
            }
            catch (Exception ex)
            {
                result.Warnings.Add(id + ": sequence unavailable: " + ex.Message);
            }
        }
        if (!result.Sequences.TryGetValue(data.Scene ?? "", out var scene) || scene.Playback != "loop")
            throw new InvalidDataException("scene must reference a valid looping image sequence");
        if (!string.Equals(scene.Frames[0].Path, result.Anchor, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("scene must begin at its own anchor");
        result.Scene = scene;
        if (!string.IsNullOrEmpty(data.Speech))
        {
            if (result.Sequences.TryGetValue(data.Speech, out var speech) && speech.Playback == "loop" && speech.AudioPath == null)
                result.Speech = speech;
            else result.Warnings.Add("speech must reference a silent looping sequence; using anchor during voice");
        }
        foreach (var warning in result.Warnings) Logger.Warn("frames: " + warning);
        return result;
    }

    /// <summary>Reject traversal, remote paths and reparse points before resolving assets.</summary>
    public static string OwnFile(string root, string relative, params string[] extensions)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split('/', '\\').Any(p => p is ".." or "." or ""))
            throw new InvalidDataException("expected a relative pack asset path");
        var basePath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(basePath, relative));
        if (!path.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(path) || !extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("missing or unsupported pack asset: " + relative);
        for (var p = path; p != null && p.Length >= basePath.Length; p = Path.GetDirectoryName(p))
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("pack assets cannot use reparse points");
        return path;
    }
}

public sealed record ResolvedFrame(string Path, int HoldMs);
public sealed record ResolvedFrameSequence(string Id, string Anchor, int Width, int Height, string Playback,
    IReadOnlyList<ResolvedFrame> Frames, string Transition, int TransitionMs, string? AudioPath, double AudioGain)
{
    public bool Exists => File.Exists(Anchor) && Frames.All(f => File.Exists(f.Path));
    public int DurationMs => Frames.Sum(f => f.HoldMs);
}

// This schema is deliberately strict. A typo cannot silently change an action's timing.
public sealed class FramePresentationDecl
{
    public string Schema { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string Anchor { get; set; } = "";
    public string Scene { get; set; } = "";
    public string? Speech { get; set; }
    public Dictionary<string, FrameSequenceDecl?>? Sequences { get; set; }
}
public sealed class FrameSequenceDecl
{
    public string Playback { get; set; } = "once";
    public List<FrameDecl?>? Frames { get; set; }
    public FrameTransitionDecl? Transition { get; set; }
    public FrameAudioDecl? Audio { get; set; }
}
public sealed class FrameDecl
{
    public string File { get; set; } = "";
    public int HoldMs { get; set; }
}
public sealed class FrameTransitionDecl
{
    public string Type { get; set; } = "cut";
    public int DurationMs { get; set; }
}
public sealed class FrameAudioDecl
{
    public string File { get; set; } = "";
    public double Gain { get; set; } = 1;
}
