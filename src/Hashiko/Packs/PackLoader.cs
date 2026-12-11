using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hashiko.Packs;

/// <summary>
/// Discovers, parses and validates Agent Packs.
///
/// Two roots are scanned:
///   · &lt;appdir&gt;\packs            — built-in packs shipped with the program
///   · %APPDATA%\AgentPresence\packs — user-installed packs (override same id)
///
/// Packs are declarative only: media + JSON, never executables (SPEC §3.8).
/// </summary>
public class PackLoader
{
    public const string BuiltinPackId = "hashiko";
    public const string PrivateMarkerName = ".private";

    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{1,63}$", RegexOptions.Compiled);

    private readonly List<PackInfo> _packs = new();
    private readonly string? _builtinRoot;
    private readonly string? _userRoot;
    private bool _scanned;

    public IReadOnlyList<PackInfo> Packs
    {
        get { ScanIfNeeded(); return _packs; }
    }

    /// <summary>
    /// Root of the active pack's media. The web player serves every clip from
    /// this tree on one origin (Web Audio needs same-origin media), so the
    /// playback engine is pointed here by the core whenever the pack changes.
    /// </summary>
    public static string ActivePackRoot { get; set; } = "";

    public static bool BaseOnly => Environment.GetEnvironmentVariable("AGENT_PRESENCE_BASE_ONLY") == "1";
    public PackLoader() : this(BaseOnly ? null : FindPacksRoot(), BaseOnly ? null : UserPacksDir) { }

    public PackLoader(string? builtinRoot, string? userRoot)
    {
        _builtinRoot = builtinRoot;
        _userRoot = userRoot;
        ScanIfNeeded();
    }

    public static string? FindPacksRoot()
    {
        if (BaseOnly) return null;
        var baseDir = AppContext.BaseDirectory;
        foreach (var rel in new[]
                 {
                     "packs",
                     "../packs",
                     "../../packs",
                     "../../../packs",
                     "../../../../packs",
                     "../../../../../packs"
                 })
        {
            try
            {
                var p = Path.GetFullPath(Path.Combine(baseDir, rel));
                if (Directory.Exists(p) &&
                    File.Exists(Path.Combine(p, BuiltinPackId, "pack.json")))
                    return p;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Root of the built-in default pack (may be empty if missing).</summary>
    public static string FindDefaultPackRoot()
    {
        var root = FindPacksRoot();
        return root == null ? "" : Path.Combine(root, BuiltinPackId);
    }

    private static string UserPacksDir =>
        Path.Combine(AppSettings.AppDataDir, "packs");

    private void ScanIfNeeded()
    {
        if (_scanned) return;
        _scanned = true;
        Scan(_builtinRoot, user: false);
        Scan(_userRoot, user: true);
        ValidateExtends();
        foreach (var p in _packs)
            Logger.Info($"pack: {p.Id} kind={p.Manifest?.Kind} visibility={p.Visibility} valid={p.Valid} dir={p.Directory}" +
                        (p.Error != null ? $" error={p.Error}" : ""));
    }

    private void Scan(string? root, bool user)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        string[] dirs;
        try { dirs = Directory.GetDirectories(root); } catch { return; }
        foreach (var dir in dirs)
        {
            var manifestPath = Path.Combine(dir, "pack.json");
            if (!File.Exists(manifestPath)) continue;
            var info = new PackInfo
            {
                Directory = dir,
                UserInstalled = user,
                Visibility = File.Exists(Path.Combine(dir, PrivateMarkerName)) ? "private" : "public"
            };
            try
            {
                var manifest = JsonSerializer.Deserialize<PackManifest>(
                    File.ReadAllText(manifestPath, Encoding.UTF8));
                info.Manifest = manifest;
                if (manifest == null) throw new Exception("empty pack.json");
                info.Id = manifest.Id;

                var errors = new List<string>();
                var images = manifest.MediaMode == "image_sequence";
                if (manifest.MediaMode is not ("video" or "image_sequence"))
                    errors.Add($"unsupported media_mode '{manifest.MediaMode}'");
                if (!(images ? manifest.Schema == "ap-pack/2" :
                    manifest.Schema.StartsWith("ap-pack/1", StringComparison.OrdinalIgnoreCase)))
                    errors.Add($"unsupported schema '{manifest.Schema}'");
                if (!IdPattern.IsMatch(manifest.Id))
                    errors.Add($"invalid id '{manifest.Id}'");
                if (manifest.Kind is not ("full" or "simple" or "extension"))
                    errors.Add($"invalid kind '{manifest.Kind}'");
                if (manifest.Kind == "extension" &&
                    string.IsNullOrWhiteSpace(manifest.Extends))
                    errors.Add("extension pack must declare 'extends'");
                foreach (var capability in manifest.RequiredCapabilities ?? new())
                    if (capability != FramePresentation.Capability)
                        errors.Add($"unsupported capability '{capability}'");
                if (images)
                {
                    if (manifest.Kind != "simple" || !string.IsNullOrEmpty(manifest.Extends))
                        errors.Add("image_sequences.v1 supports standalone simple packs only");
                    if (!(manifest.RequiredCapabilities?.Contains(FramePresentation.Capability) ?? false))
                        errors.Add("image sequences require image_sequences.v1 capability");
                    var current = typeof(PackLoader).Assembly.GetName().Version ?? new Version(0, 0);
                    if (!Version.TryParse(manifest.ApVersionMin, out var minimum) ||
                        minimum < new Version(1, 9, 0) || minimum > current)
                        errors.Add("image sequences require a supported ap_version_min >= 1.9.0");
                    if (errors.Count == 0)
                    {
                        try { info.Frames = FramePresentation.Load(dir, manifest.PresentationManifest ?? ""); }
                        catch (Exception ex) { errors.Add("frame presentation: " + ex.Message); }
                    }
                }
                if (manifest.Kind == "simple")
                {
                    if (!string.IsNullOrWhiteSpace(manifest.Extends)) errors.Add("simple packs cannot extend another identity");
                    foreach (var relative in images ? new[] { "events/manifest.json" } :
                        new[] { "scenes/simple.mp4", "scenes/simple.png", "events/manifest.json" })
                        if (!File.Exists(Path.Combine(dir, relative)))
                            errors.Add("simple pack missing " + relative);
                }
                if (manifest.Name == null || manifest.Name.Count == 0)
                    errors.Add("missing multilingual 'name'");

                // pack security: declarative only (SPEC §3.8)
                var banned = BannedExecutables(dir);
                if (banned.Count > 0)
                    errors.Add("pack contains executable content: " + string.Join(", ", banned));

                if (errors.Count > 0)
                {
                    info.Valid = false;
                    info.Error = string.Join("; ", errors);
                }
                else
                {
                    info.Valid = true;
                }
            }
            catch (Exception ex)
            {
                info.Valid = false;
                info.Error = $"pack.json unreadable: {ex.Message}";
            }
            _packs.Add(info);
        }
    }

    private static List<string> BannedExecutables(string dir)
    {
        var banned = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jse",
            ".msi", ".com", ".scr", ".pif", ".py", ".sh", ".reg"
        };
        var found = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (banned.Contains(Path.GetExtension(f)))
                    found.Add(Path.GetFileName(f));
            }
        }
        catch { }
        return found;
    }

    private void ValidateExtends()
    {
        // user-installed packs override built-in ones with the same id; the
        // later entry in the list wins in Find(), so keep one effective list.
        var effective = new List<PackInfo>();
        foreach (var p in _packs)
        {
            var existing = effective.FindIndex(x =>
                string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) effective[existing] = p;
            else effective.Add(p);
        }
        _packs.Clear();
        _packs.AddRange(effective);

        foreach (var p in _packs)
        {
            if (!p.Valid || p.Manifest?.Kind != "extension") continue;
            var target = p.Manifest.Extends;
            if (_packs.Find(x => x.Id == target)?.Manifest?.MediaMode == "image_sequence")
            {
                p.Valid = false;
                p.Error = "image sequence identities cannot be extended in v1";
                continue;
            }
            if (string.IsNullOrEmpty(target) ||
                _packs.Find(x => string.Equals(x.Id, target, StringComparison.OrdinalIgnoreCase)) == null)
            {
                p.Valid = false;
                p.Error = $"extension target '{target}' not installed";
            }
        }
    }

    /// <summary>User-installed packs win over built-in ones.</summary>
    public PackInfo? Find(string id)
    {
        ScanIfNeeded();
        foreach (var p in _packs)
            if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
                return p;
        return null;
    }
}
