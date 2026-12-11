using System;
using System.IO;
using System.Text.Json;

namespace Hashiko;

public class AppSettings
{
    // ---------------- legacy scene slots ----------------
    // Kept so pre-pack settings files and the --wallcheck diagnostic keep
    // working; the running companion resolves its media through the active
    // Agent Pack instead (Hashiko.Packs.AgentContext).
    public string DayVideo { get; set; } = "";
    public string NightVideo { get; set; } = "";
    public string TransitionVideo { get; set; } = "";
    public string DayImage { get; set; } = "";
    public string NightImage { get; set; } = "";
    public string TransitionImage { get; set; } = "";

    public string DayStart { get; set; } = "06:00";
    public string NightStart { get; set; } = "18:00";

    /// <summary>Declared length of the sunset transition (seconds).</summary>
    public int SunsetDurationSeconds { get; set; } = 120;

    public int ScreenIndex { get; set; } = -1;   // -1 = auto (largest secondary screen)
    public string? ScreenDevice { get; set; }    // remember the last effective display for auto mode

    public bool AudioEnabled { get; set; } = true;

    /// <summary>
    /// Master gain, 0..4 (1 = the level baked into the clip, 4 = +12 dB).
    /// The clips are mastered around -41 dBFS, so ~3 is a comfortable
    /// background level and 0.85 was almost inaudible.
    /// </summary>
    public double MasterVolume { get; set; } = DefaultVolume;

    /// <summary>0 = the old 0..1 scale; 2 = the current 0..400% scale.</summary>
    public int VolumeScale { get; set; } = 0;

    public const double DefaultVolume = 3.0;
    public const int MaxVolumePercent = 400;

    // ---------------- Desktop Companion (DC) ----------------

    /// <summary>full | half | pet</summary>
    public string Form { get; set; } = "full";

    /// <summary>Pet form size / corner when it has not been dragged.</summary>
    public int PetWidth { get; set; } = 480;
    public string PetCorner { get; set; } = "bottom_right";

    /// <summary>Dragged pet position in physical pixels (-1 = use corner).</summary>
    public int PetX { get; set; } = -1;
    public int PetY { get; set; } = -1;

    /// <summary>Floating walkie-talkie interaction device.</summary>
    public bool DeviceVisible { get; set; } = true;
    public int DeviceX { get; set; } = -1;
    public int DeviceY { get; set; } = -1;

    /// <summary>Communicator density and text scaling, independent of monitor DPI.</summary>
    public string DeviceDensity { get; set; } = "compact";
    public double DeviceTextScale { get; set; } = 1;
    public const int MinDeviceSizePercent = 50;
    public const int MaxDeviceSizePercent = 200;
    public const int DefaultDeviceSizePercent = 100;
    private int _deviceSizePercent = DefaultDeviceSizePercent;
    /// <summary>Relative to the compact half-size communicator; independent of monitor DPI.</summary>
    public int DeviceSizePercent
    {
        get => _deviceSizePercent;
        set => _deviceSizePercent = Math.Clamp(value, MinDeviceSizePercent, MaxDeviceSizePercent);
    }

    /// <summary>User-selected Workbench executable or shortcut; private local configuration.</summary>
    public string WorkbenchLauncher { get; set; } = "";

    /// <summary>Caption presentation preferences; no transcript or source content is persisted.</summary>
    public bool CaptionsEnabled { get; set; } = true;
    public double CaptionFontSize { get; set; } = 26;
    public bool CaptionHighContrast { get; set; } = true;

    /// <summary>Event manifest path (resolved against the asset root on load).</summary>
    public string EventManifest { get; set; } = "";

    /// <summary>
    /// UI language: "auto" (follow the OS UI language) | "zh" | "en" | "ja".
    /// Applies to the tray/device menu and the device surface.
    /// </summary>
    public string Language { get; set; } = "auto";

    /// <summary>Global PiP preference, preserved across identity and form changes.</summary>
    public bool PictureInPictureEnabled { get; set; } = true;
    public string PictureInPictureStyle { get; set; } = "solid";
    public bool PictureInPicturePositioned { get; set; }
    public int PictureInPictureX { get; set; }
    public int PictureInPictureY { get; set; }

    /// <summary>pack | windows | ip. Permission and all fixes/IPs stay out of settings.</summary>
    public string WeatherLocationSource { get; set; } = "pack";

    /// <summary>Stable content stream id; display calibration still belongs to each pack.</summary>
    public string PictureInPictureStream { get; set; } = Presence.PictureInPictureController.CalendarWeatherStream;

    /// <summary>
    /// Audio output routing: "auto" = follow the speakers of the display the
    /// DC occupies (monitor without speakers → system default); "default" =
    /// always the system default device. On this OS build "auto" is realized
    /// by switching the system default endpoint (per-app routing was removed
    /// in 26H2); the original default is restored on fallback, pause, mode
    /// change and exit.
    /// </summary>
    public string AudioOutputMode { get; set; } = "auto";

    /// <summary>
    /// The user's chosen default render endpoint captured before the first
    /// auto switch, persisted so a killed session cannot poison the next
    /// startup's capture with the monitor endpoint it had switched to.
    /// Fallback (speaker-less monitor / pause / mode "default") and exit
    /// restore this endpoint.
    /// </summary>
    public string AudioOriginalDefaultId { get; set; } = "";
    public string AudioOriginalDefaultName { get; set; } = "";

    // ---------------- Agent Packs & API (SPEC-AgentPresence.md) ----------------

    /// <summary>Active pack id; falls back to the built-in default pack.</summary>
    public string ActivePack { get; set; } = "hashiko";

    /// <summary>Random event frequency preset: low | medium | high | custom.</summary>
    public string FrequencyPreset { get; set; } = "medium";

    /// <summary>Per-60s-window probability for the custom preset (0.005..1).</summary>
    public double FrequencyProbability { get; set; } = 0.15;

    /// <summary>Alternative expression of the custom frequency: mean interval in
    /// minutes. Zero means "use FrequencyProbability".</summary>
    public double FrequencyMeanIntervalMinutes { get; set; }

    /// <summary>Local API port (127.0.0.1 only).</summary>
    public int ApiPort { get; set; } = 7740;

    /// <summary>Active voice id inside the pack's voice.json (declarative only).</summary>
    public string ActiveVoiceId { get; set; } = "";

    /// <summary>Whether voice-reply playback is enabled (the DC plays voice
    /// messages from the agentic system, SPEC §6).</summary>
    public bool VoiceEnabled { get; set; } = true;

    /// <summary>Migration marker: pre-engine builds defaulted VoiceEnabled
    /// off without the user ever choosing it; epoch &lt; 1 re-enables.</summary>
    public int VoiceEnabledEpoch { get; set; }

    // ---------------- HASHI ingress binding ----------------

    /// <summary>The one HASHI instance this companion may send user input to.</summary>
    public string HashiInstanceId { get; set; } = "";

    /// <summary>Loopback Backend API origin for the bound HASHI instance.</summary>
    public string HashiBaseUrl { get; set; } = "";

    // ---------------- legacy keys kept for settings compatibility ----------------

    public string Mode { get; set; } = "auto";   // no longer used (replaced by Form)
    public int IdleSeconds { get; set; } = 120;  // no longer used
    public bool PetEnabled { get; set; }         // no longer used (replaced by Form)
    public bool Paused { get; set; }

    public static string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AgentPresence");

    /// <summary>Pre-rename settings location (migrated automatically, kept read-only).</summary>
    public static string LegacyAppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hashiko");

    public static string SettingsPath => Path.Combine(AppDataDir, "settings.json");
    public static string LegacySettingsPath => Path.Combine(LegacyAppDataDir, "settings.json");

    /// <summary>
    /// Root of the active/default pack media. With the packs/ layout this is
    /// packs/hashiko (or the legacy assets/hashiko tree during development).
    /// </summary>
    public static string FindAssetRoot()
    {
        if (Hashiko.Packs.PackLoader.BaseOnly) return "";
        var packRoot = Hashiko.Packs.PackLoader.FindDefaultPackRoot();
        if (!string.IsNullOrEmpty(packRoot) && Directory.Exists(packRoot) &&
            Directory.Exists(Path.Combine(packRoot, "scenes")))
            return packRoot;

        var baseDir = AppContext.BaseDirectory;
        foreach (var rel in new[]
                 {
                     "assets/hashiko",
                     "../assets/hashiko",
                     "../../assets/hashiko",
                     "../../../assets/hashiko",
                     "../../../../assets/hashiko"
                 })
        {
            var p = Path.GetFullPath(Path.Combine(baseDir, rel));
            if (Directory.Exists(p)) return p;
        }
        return "";
    }

    public static AppSettings Load()
    {
        // one-time migration from the pre-rename %APPDATA%\Hashiko
        if (!File.Exists(SettingsPath) && File.Exists(LegacySettingsPath))
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.Copy(LegacySettingsPath, SettingsPath);
                Logger.Info($"settings: migrated from {LegacySettingsPath}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"settings: migration failed: {ex.Message}");
            }
        }

        var existed = File.Exists(SettingsPath);
        AppSettings s;
        if (existed)
        {
            try { s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new AppSettings(); }
            catch { s = new AppSettings(); }
        }
        else
        {
            s = new AppSettings();
        }

        // Old builds exposed 0..1 with a 0.85 default. That assumed a normally
        // mastered clip; these ambience clips sit around -41 dBFS, so migrate
        // once to the new scale instead of leaving the user with a whisper.
        if (s.VolumeScale < 2)
        {
            s.MasterVolume = DefaultVolume;
            s.VolumeScale = 2;
            Logger.Info("settings: volume migrated to the 0-400% scale (default 300%)");
        }
        s.MasterVolume = Math.Clamp(s.MasterVolume, 0.0, MaxVolumePercent / 100.0);

        var root = FindAssetRoot();
        var scenes = Path.Combine(root, "scenes");
        var norm = Path.Combine(root, "normalized");
        s.DayVideo = Resolve(s.DayVideo, Path.Combine(scenes, "day.mp4"),
            Path.Combine(norm, "day.mp4"), Path.Combine(root, "Hashiko full size - day basic.mp4"));
        s.NightVideo = Resolve(s.NightVideo, Path.Combine(scenes, "night.mp4"),
            Path.Combine(norm, "night.mp4"), Path.Combine(root, "Hashiko full size - night basic.mp4"));
        s.TransitionVideo = Resolve(s.TransitionVideo, Path.Combine(scenes, "sunset.mp4"),
            Path.Combine(norm, "transition.mp4"), Path.Combine(root, "Hashiko full size - day night transition.mp4"));
        s.DayImage = Resolve(s.DayImage, Path.Combine(scenes, "day.png"),
            Path.Combine(root, "Hashiko full size - day.png"), Path.Combine(root, "Hashiko full size - day.png"));
        s.NightImage = Resolve(s.NightImage, Path.Combine(scenes, "night.png"),
            Path.Combine(root, "Hashiko full size - night.png"), Path.Combine(root, "Hashiko full size - night.png"));
        s.TransitionImage = Resolve(s.TransitionImage, Path.Combine(scenes, "sunset.png"),
            Path.Combine(root, "Hashiko full size - night.png"), Path.Combine(root, "Hashiko full size - night.png"));

        s.EventManifest = !string.IsNullOrEmpty(s.EventManifest) && File.Exists(s.EventManifest)
            ? s.EventManifest
            : Path.Combine(root, "events", "manifest.json");

        // migration from the old pet/mode model to the DC forms
        if (existed && s.Mode == "pet") s.Form = "pet";
        if (string.IsNullOrEmpty(s.Form)) s.Form = "full";

        // language: unknown values fall back to "auto" (follow the OS)
        if (s.Language is not ("auto" or "zh" or "en" or "ja"))
        {
            s.Language = "auto";
            Logger.Info("settings: language reset to auto");
        }
        s.PictureInPictureStream = Presence.PictureInPictureController.NormalizeStream(s.PictureInPictureStream);
        s.PictureInPictureStyle = Presence.GenericPictureInPictureWindow.NormalizeStyle(s.PictureInPictureStyle);
        s.WeatherLocationSource = Presence.WeatherLocationController.NormalizeSource(s.WeatherLocationSource);
        if (s.AudioOutputMode is not ("auto" or "default"))
        {
            s.AudioOutputMode = "auto";
            Logger.Info("settings: audio output mode reset to auto");
        }

        // frequency / api / voice sanity
        if (s.FrequencyPreset is not ("low" or "medium" or "high" or "custom"))
            s.FrequencyPreset = "medium";
        s.FrequencyProbability = Math.Clamp(s.FrequencyProbability, 0.005, 1.0);
        s.FrequencyMeanIntervalMinutes = Math.Max(0, s.FrequencyMeanIntervalMinutes);
        if (s.ApiPort is < 1024 or > 65535) s.ApiPort = 7740;
        if (s.SunsetDurationSeconds is < 5 or > 3600) s.SunsetDurationSeconds = 120;
        if (string.IsNullOrEmpty(s.ActivePack)) s.ActivePack = "hashiko";

        // AP owns only one explicit HASHI instance. A partial or invalid
        // legacy/manual edit is never treated as permission to guess a route.
        // The old HashiDefaultAgent JSON field is intentionally ignored and
        // disappears on save; Agent selection now belongs to HASHI.
        if (!Hashiko.Presence.HashiInstanceBindingSnapshot.TryCreate(
                s.HashiInstanceId, s.HashiBaseUrl, out var hashiBinding))
        {
            s.HashiInstanceId = "";
            s.HashiBaseUrl = "";
            Logger.Warn("settings: invalid HASHI binding cleared");
        }
        else
        {
            s.HashiInstanceId = hashiBinding.InstanceId;
            s.HashiBaseUrl = hashiBinding.BaseUrl;
        }

        // voice playback engine landed: previous builds defaulted the flag
        // off before the engine existed, so treat that as "not chosen yet"
        if (s.VoiceEnabledEpoch < 1)
        {
            s.VoiceEnabled = true;
            s.VoiceEnabledEpoch = 1;
            Logger.Info("settings: voice playback enabled (speak engine landed)");
        }
        if (!existed)
        {
            Logger.Info("first run: DC full form + device by default");
        }
        s.Save();
        return s;
    }

    private static string Resolve(string current, params string[] candidates)
    {
        if (!string.IsNullOrEmpty(current) && File.Exists(current)) return current;
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        return candidates.Length > 0 ? candidates[0] : "";
    }

    public void Save(bool strict = false)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            if (!strict) File.WriteAllText(SettingsPath, json);
            else
            {
                var temporary = SettingsPath + ".hap-" + Guid.NewGuid().ToString("N");
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(System.Text.Encoding.UTF8.GetBytes(json));
                        stream.Flush(flushToDisk: true);
                    }
                    File.Move(temporary, SettingsPath, overwrite: true);
                }
                finally { try { File.Delete(temporary); } catch { } }
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"save settings: {ex.Message}");
            if (strict) throw;
        }
    }
}
