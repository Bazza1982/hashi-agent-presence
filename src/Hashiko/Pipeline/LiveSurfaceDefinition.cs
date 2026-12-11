using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hashiko.Pipeline;

/// <summary>A calibrated source video; only an identity pack's resolved ambient clips are allowed.</summary>
public class LiveSurfaceCalibration
{
    public string Scene { get; init; } = "";
    public string SceneSha256 { get; init; } = "";
    public int SourceWidth { get; init; }
    public int SourceHeight { get; init; }
    public int ContentWidth { get; init; } = 1280;
    public int ContentHeight { get; init; } = 600;
    public double[][] Corners { get; init; } = [];
    public string Theme { get; init; } = "";
    internal string ScenePath { get; private set; } = "";

    internal void ValidateCalibration(string identityRoot, IReadOnlyCollection<string> scenePaths)
    {
        if (SourceWidth is < 1 or > 16384 || SourceHeight is < 1 or > 16384 ||
            ContentWidth is < 320 or > 4096 || ContentHeight is < 200 or > 2160)
            throw new InvalidDataException("Invalid live surface dimensions");
        if (Theme is not ("" or "day" or "night"))
            throw new InvalidDataException("Unknown live surface theme");
        if (Corners == null || Corners.Length != 4 ||
            Corners.Any(p => p == null || p.Length != 2 || p.Any(n => !double.IsFinite(n) || n < 0 || n > 1)))
            throw new InvalidDataException("Surface corners must be normalized coordinates");
        double sign = 0;
        for (var i = 0; i < 4; i++)
        {
            var a = Corners[i]; var b = Corners[(i + 1) % 4]; var c = Corners[(i + 2) % 4];
            var cross = (b[0]-a[0])*(c[1]-b[1])-(b[1]-a[1])*(c[0]-b[0]);
            if (Math.Abs(cross) < 1e-7 || (sign != 0 && Math.Sign(cross) != Math.Sign(sign)))
                throw new InvalidDataException("Surface must be a convex quadrilateral in winding order");
            sign = cross;
        }
        var root = Path.GetFullPath(identityRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (string.IsNullOrWhiteSpace(Scene) || Path.IsPathRooted(Scene))
            throw new InvalidDataException("Surface scene must be pack-relative");
        var full = Path.GetFullPath(Path.Combine(root, Scene));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
            !scenePaths.Any(p => full.Equals(Path.GetFullPath(p), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Surface scene does not match the identity pack's resolved ambient scene");
        if (!File.Exists(full)) throw new InvalidDataException("Surface scene missing");
        using var input = File.OpenRead(full);
        var hash = Convert.ToHexString(SHA256.HashData(input));
        if (!hash.Equals(SceneSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Live surface calibration hash is stale");
        ScenePath = full;
    }
}

/// <summary>Identity-owned content and presentation with one or several calibrated ambient views.</summary>
public sealed class LiveSurfaceDefinition : LiveSurfaceCalibration
{
    public string Schema { get; init; } = "ap-live-surface/1";
    public string Id { get; init; } = "";
    public string Presentation { get; init; } = "glass";
    public LiveSurfaceCalibration[] Scenes { get; init; } = [];
    public LiveSurfaceCard Card { get; init; } = new();
    public LiveSurfaceWidgetOptions? Widget { get; init; }
    [JsonIgnore]
    internal IReadOnlyList<LiveSurfaceCalibration> Calibrations =>
        Schema == "ap-live-surface/1" ? new LiveSurfaceCalibration[] { this } : Scenes;
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public void Validate(string identityRoot, string scenePath) => ValidateForScenes(identityRoot, [scenePath]);

    public void ValidateForScenes(string identityRoot, IReadOnlyCollection<string> scenePaths)
    {
        if (Card == null) throw new InvalidDataException("Surface card missing");
        Widget?.Validate();
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 80 ||
            Presentation is not ("glass" or "window") || Scenes == null)
            throw new InvalidDataException("Unsupported live surface definition");
        if (Schema == "ap-live-surface/1")
        {
            if (Scenes.Length != 0) throw new InvalidDataException("Version 1 requires a single calibration");
        }
        else if (Schema == "ap-live-surface/2")
        {
            if (!string.IsNullOrEmpty(Scene) || Scenes.Length is < 1 or > 4 || Scenes.Any(s => s == null))
                throw new InvalidDataException("Version 2 requires explicit scene calibrations");
        }
        else throw new InvalidDataException("Unsupported live surface definition");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var calibration in Calibrations)
        {
            calibration.ValidateCalibration(identityRoot, scenePaths);
            if (!seen.Add(calibration.ScenePath)) throw new InvalidDataException("Duplicate calibrated scene");
            if (Presentation == "window" && calibration.Theme is not ("day" or "night"))
                throw new InvalidDataException("Window presentation needs an explicit day or night theme");
        }
    }

    public static LiveSurfaceDefinition? Load(string identityRoot, string? scenePath) =>
        LoadForScenes(identityRoot, string.IsNullOrEmpty(scenePath) ? [] : [scenePath]);

    public static LiveSurfaceDefinition? LoadForScenes(string identityRoot, IReadOnlyCollection<string> scenePaths)
    {
        var path = Path.Combine(identityRoot, "live-surface.json");
        if (!File.Exists(path) || scenePaths.Count == 0) return null;
        try
        {
            if (new FileInfo(path).Length > 32768) throw new InvalidDataException("Surface definition too large");
            var value = JsonSerializer.Deserialize<LiveSurfaceDefinition>(File.ReadAllText(path), Json)
                ?? throw new InvalidDataException("Empty live surface definition");
            value.ValidateForScenes(identityRoot, scenePaths);
            return value;
        }
        catch (Exception e)
        {
            Logger.Warn($"live surface disabled for {identityRoot}: {e.Message}");
            return null;
        }
    }
}

public sealed record LiveSurfaceCard(string Title = "今天学一点新知识",
    string Body = "把复杂的问题，一步一步讲清楚。", string Status = "准备就绪");

public sealed record LiveSurfaceCityNames(string? Zh = null, string? En = null, string? Ja = null);

public sealed record LiveSurfaceWidgetOptions(string City, double Latitude, double Longitude, string TimeZone,
    LiveSurfaceCityNames? CityNames = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(City) || City.Length > 80 ||
            !double.IsFinite(Latitude) || Latitude < -90 || Latitude > 90 ||
            !double.IsFinite(Longitude) || Longitude < -180 || Longitude > 180)
            throw new InvalidDataException("Invalid weather city or coordinates");
        if (CityNames is { } names &&
            new[] { names.Zh, names.En, names.Ja }.Any(n => n != null && (string.IsNullOrWhiteSpace(n) || n.Length > 80)))
            throw new InvalidDataException("Invalid localized weather city name");
        try { TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (Exception e) { throw new InvalidDataException("Invalid widget time zone", e); }
    }
}
