using System.IO;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Hashiko.Presence;

/// <summary>AP-owned, phase-frozen assets. No service or HASHI file paths belong here.</summary>
public sealed record CallVideoAssets(string Phase, string Enter, string Idle, string Exit, byte[] Reference)
{
    public static CallVideoAssets Load(string packRoot, string phase, bool away = false)
    {
        if (phase is not ("day" or "night" or "simple")) throw new InvalidDataException("A valid call phase is required");
        var root = Path.GetFullPath(Path.Combine(packRoot, away ? "call/away" : "call"));
        using var idle = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "manifest.json")));
        using var transitions = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "transitions.json")));
        var loop = idle.RootElement.GetProperty("phases").GetProperty(phase);
        var actions = transitions.RootElement.GetProperty("phases").GetProperty(phase);
        string Resolve(JsonElement item, string key, string hashKey)
        {
            var relative = item.GetProperty(key).GetString() ?? "";
            var path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (Path.IsPathRooted(relative) || !path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Call asset escapes its pack");
            for (var p = path; p.Length >= root.Length; p = Path.GetDirectoryName(p) ?? "")
            {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Linked call assets are not supported");
                if (p == root) break;
            }
            if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() != item.GetProperty(hashKey).GetString())
                throw new InvalidDataException("Call asset hash differs from catalogue");
            return path;
        }
        if (!loop.GetProperty("loop").GetBoolean() || !loop.GetProperty("muted").GetBoolean())
            throw new InvalidDataException("Call idle must be a muted loop");
        var enter = actions.GetProperty("enter");
        var exit = actions.GetProperty("exit");
        if (loop.GetProperty("phase").GetString() != phase ||
            enter.GetProperty("phase").GetString() != phase || exit.GetProperty("phase").GetString() != phase)
            throw new InvalidDataException("Call asset phase mismatch");
        foreach (var item in new[] { enter, exit })
            if (item.GetProperty("loop").GetBoolean() || !item.GetProperty("muted").GetBoolean())
                throw new InvalidDataException("Call transitions must play once, muted");
        var reference = File.ReadAllBytes(Resolve(loop, "videotts_reference", "reference_sha256"));
        if (reference.Length > 2 * 1024 * 1024) throw new InvalidDataException("Reference image is too large");
        return new(phase, Resolve(enter, "path", "sha256"), Resolve(loop, "path", "sha256"),
            Resolve(exit, "path", "sha256"), reference);
    }
}

/// <summary>Validate the advertised MP4/H.264/AAC envelope before it reaches the renderer.
/// Actual decoding and presentation are reported separately by WebView2.</summary>
public static class CallVideoMp4
{
    public const int MaxBytes = 64 * 1024 * 1024;
    public static double Validate(byte[] bytes)
    {
        if (bytes.Length is < 32 or > MaxBytes) throw new InvalidDataException("Invalid media size");
        var tracks = new List<(string Handler, string Codec, double Duration)>();
        int moov = 0;
        void Scan(int start, int end, string parent, Dictionary<string, object>? track)
        {
            var p = start;
            while (p < end)
            {
                if (end - p < 8) throw new InvalidDataException("Truncated MP4 box");
                ulong size = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(p, 4));
                var type = Encoding.ASCII.GetString(bytes, p + 4, 4);
                int header = 8;
                if (size == 1)
                {
                    if (end - p < 16) throw new InvalidDataException("Truncated MP4 large box");
                    size = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(p + 8, 8)); header = 16;
                }
                if (size == 0) size = (ulong)(end - p);
                if (size < (ulong)header || size > (ulong)(end - p)) throw new InvalidDataException("Invalid MP4 box length");
                int body = p + header, limit = p + (int)size;
                if (type == "moov" && parent == "") { moov++; Scan(body, limit, type, null); }
                else if (type == "trak" && parent == "moov")
                {
                    var t = new Dictionary<string, object>();
                    Scan(body, limit, type, t);
                    if (t.TryGetValue("handler", out var h) && t.TryGetValue("codec", out var c) && t.TryGetValue("duration", out var d))
                        tracks.Add(((string)h, (string)c, (double)d));
                }
                else if (track != null && ((parent == "trak" && type == "mdia") ||
                         (parent == "mdia" && type == "minf") || (parent == "minf" && type == "stbl")))
                    Scan(body, limit, type, track);
                else if (track != null && type == "hdlr" && limit - body >= 12)
                    track["handler"] = Encoding.ASCII.GetString(bytes, body + 8, 4);
                else if (track != null && type == "mdhd")
                {
                    if (limit - body < 24) throw new InvalidDataException("Truncated media header");
                    bool v1 = bytes[body] == 1;
                    int timeOffset = v1 ? 20 : 12;
                    int durationOffset = v1 ? 24 : 16;
                    if (limit - body < durationOffset + (v1 ? 8 : 4)) throw new InvalidDataException("Truncated media header");
                    uint timescale = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(body + timeOffset, 4));
                    ulong duration = v1 ? BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(body + durationOffset, 8))
                        : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(body + durationOffset, 4));
                    if (timescale == 0) throw new InvalidDataException("Invalid media timescale");
                    track["duration"] = (double)duration / timescale;
                }
                else if (track != null && type == "stsd" && limit - body >= 16)
                    track["codec"] = Encoding.ASCII.GetString(bytes, body + 12, 4);
                p = limit;
            }
        }
        if (Encoding.ASCII.GetString(bytes, 4, 4) != "ftyp") throw new InvalidDataException("Expected a complete MP4 file");
        Scan(0, bytes.Length, "", null);
        var video = tracks.FirstOrDefault(t => t.Handler == "vide" && t.Codec is "avc1" or "avc3");
        var audio = tracks.FirstOrDefault(t => t.Handler == "soun" && t.Codec == "mp4a");
        if (moov != 1 || video.Duration <= 0 || audio.Duration <= 0 || video.Duration > 90 ||
            Math.Abs(video.Duration - audio.Duration) > .35)
            throw new InvalidDataException("A bounded, synchronized H.264 video and AAC audio track are required");
        return video.Duration;
    }
}
