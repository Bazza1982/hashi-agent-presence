using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Hashiko.Packs;
using Hashiko.Presence;

namespace Hashiko;

public static class SelfCheck
{
    /// <summary>
    /// Voice declarations are an optional pack capability.  When a pack does
    /// provide voice/voice.json, however, it must resolve to at least one
    /// voice; an absent file is valid while a broken declaration is not.
    /// </summary>
    public static bool VoiceDeclarationValid(AgentContext context)
    {
        var declared = context.AllowedRoots.Exists(root =>
            File.Exists(Path.Combine(root, "voice", "voice.json")));
        return !declared || context.Voice?.Voices.Count > 0;
    }

    public static int Run()
    {
        var sb = new StringBuilder();
        var failures = 0;

        void Line(string s)
        {
            sb.AppendLine(s);
            try { Console.WriteLine(s); } catch { }
        }

        void Check(bool ok, string msg)
        {
            Line((ok ? "PASS " : "FAIL ") + msg);
            if (!ok) failures++;
        }

        Line("Agent Presence selfcheck " + DateTime.Now);

        // WPF resolves the active keyboard layout through CultureInfo when a
        // text box receives focus. Globalization-invariant builds therefore
        // crash on non-English input methods before the user can type.
        try
        {
            var chineseInputCulture = CultureInfo.GetCultureInfo(2052);
            Check(
                string.Equals(chineseInputCulture.Name, "zh-CN", StringComparison.OrdinalIgnoreCase),
                $"Chinese input culture available: {chineseInputCulture.Name}");
        }
        catch (Exception ex)
        {
            Check(false, $"Chinese input culture available: {ex.GetType().Name}: {ex.Message}");
        }

        // ---- packs root + built-in pack ----
        var packsRoot = PackLoader.FindPacksRoot();
        Check(packsRoot != null, "packs root found: " + (packsRoot ?? "MISSING"));

        var loader = new PackLoader();
        Check(loader.Packs.Count > 0, $"packs discovered: {loader.Packs.Count}");
        foreach (var p in loader.Packs)
            Check(p.Valid, $"pack {p.Id} valid" + (p.Error == null ? "" : " — " + p.Error));

        AgentContext? ctx = null;
        var active = AppSettings.Load().ActivePack;
        try { ctx = AgentContext.Resolve(loader, active); }
        catch (Exception ex) { Line("FAIL active pack resolve: " + ex.Message); failures++; }
        if (ctx == null && loader.Packs.Count > 0)
        {
            try { ctx = AgentContext.Resolve(loader, PackLoader.BuiltinPackId); }
            catch (Exception ex) { Line("FAIL built-in pack resolve: " + ex.Message); failures++; }
        }

        // ---- scenes ----
        if (ctx != null)
        {
            foreach (var (name, path) in ctx.IsSimple
                ? new[] { ("scene.simple", ctx.SceneSimple) }
                : new[]
                     {
                         ("scene.day", ctx.SceneDay),
                         ("scene.night", ctx.SceneNight),
                         ("scene.sunset", ctx.SceneSunset)
                     })
            {
                var ok = File.Exists(path);
                Check(ok, $"{name}: {path}" + (ok ? $" ({new FileInfo(path).Length} bytes)" : " MISSING"));
            }
            if (!string.IsNullOrEmpty(ctx.SceneSunrise))
                Check(File.Exists(ctx.SceneSunrise), $"scene.sunrise: {ctx.SceneSunrise}");
            foreach (var (name, path) in ctx.IsSimple
                ? new[] { ("still.simple", ctx.StillSimple) }
                : new[]
                     {
                         ("still.day", ctx.StillDay),
                         ("still.night", ctx.StillNight),
                         ("still.sunset", ctx.StillSunset)
                     })
                Check(File.Exists(path), $"{name}: {path}" + (File.Exists(path) ? "" : " MISSING"));

            var voiceDeclared = ctx.AllowedRoots.Exists(root =>
                File.Exists(Path.Combine(root, "voice", "voice.json")));
            Check(VoiceDeclarationValid(ctx), voiceDeclared
                ? $"voice: {(ctx.Voice == null ? "invalid" : ctx.Voice.DefaultVoice)} " +
                  $"({(ctx.Voice?.Voices.Count ?? 0)} voice(s))"
                : "voice: not declared (optional capability)");
            Line($"agent: pack={ctx.Pack.Id} name={ctx.DisplayName} roots={ctx.AllowedRoots.Count}");
        }

        var screens = System.Windows.Forms.Screen.AllScreens;
        Line($"screens: {screens.Length}");
        for (var i = 0; i < screens.Length; i++)
            Line($"  screen {i}: {screens[i].Bounds} primary={screens[i].Primary} dev={screens[i].DeviceName}");

        // ---- events ----
        var sched = new EventScheduler();
        sched.LoadManifests(ctx?.EventManifestPaths ?? new List<string>());
        Check(sched.LoadError == null, "event manifests parsed" +
            (sched.LoadError == null ? "" : ": " + sched.LoadError));
        var dayCount = sched.CountForPhase("day");
        var nightCount = sched.CountForPhase("night");
        if (ctx?.IsSimple == true) Check(sched.CountForPhase("simple") > 0, "simple events loaded");
        else
        {
            Check(dayCount > 0, $"day events loaded: {dayCount}");
            Check(nightCount > 0, $"night events loaded: {nightCount}");
        }
        var externals = 0;
        foreach (var ev in sched.Definitions)
        {
            Check(ctx?.IsSimple == true ? ev.Phase == "simple" : ev.Phase is "day" or "night", $"event {ev.Id} phase={ev.Phase}");
            Check(ev.Kind is "periodic" or "conditional", $"event {ev.Id} kind={ev.Kind}");
            if (ev.ExternalAllowed) externals++;
            foreach (var c in ev.Clips)
                Check(File.Exists(c.Path), $"clip {ev.Id}/{c.Id}: {c.Path}");
        }
        Line($"external-triggerable events: {externals}");
        foreach (var phase in ctx?.IsSimple == true ? new[] { "simple" } : new[] { "day", "night" })
        {
            sched.SetPhase(phase);
            Check(sched.CurrentPhase == phase, $"scheduler phase {phase} -> {sched.CurrentPhase}");
        }

        // ---- schedule / frequency sanity ----
        var s = AppSettings.Load();
        Line($"settings: day={s.DayStart} night={s.NightStart} sunset={s.SunsetDurationSeconds}s " +
             $"form={s.Form} screenIdx={s.ScreenIndex} audio={s.AudioEnabled} vol={s.MasterVolume} " +
             $"pack={s.ActivePack} freq={s.FrequencyPreset} p={s.FrequencyProbability} " +
             $"apiPort={s.ApiPort} lang={s.Language}");
        Check(s.FrequencyProbability is >= 0.005 and <= 1.0, "frequency probability in range");

        Line("phase simulation:");
        var engine = new PhaseEngine { SimpleMode = ctx?.IsSimple == true };
        var dayStart = TimeSpan.Parse(s.DayStart);
        var nightStart = TimeSpan.Parse(s.NightStart);
        foreach (var t in new[] { "05:59", "06:00", "11:00", "17:59", "18:00", "23:30" })
        {
            var now = DateTime.Today.Add(TimeSpan.Parse(t));
            engine.Tick(now, dayStart, nightStart, out _);
            if (engine.Current == Phase.Sunrise) engine.SunriseCompleted();
            if (engine.Current == Phase.Sunset) engine.SunsetCompleted();
            Line($"  {t} -> {engine.Current}");
        }

        Line(failures == 0 ? "SELFCHECK OK" : $"SELFCHECK FAILED ({failures})");

        try
        {
            var dir = Path.Combine(AppSettings.AppDataDir, "logs");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "selfcheck.txt"), sb.ToString());
        }
        catch { }

        return failures == 0 ? 0 : 1;
    }
}
