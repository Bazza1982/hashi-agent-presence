using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;

static class Program
{
    static int count;
    public static void Check(bool ok, string why) { count++; if (!ok) throw new Exception(why); }
    static IEnumerable<ToolStripMenuItem> Walk(ToolStripItemCollection items)
    {
        foreach (var item in items.OfType<ToolStripMenuItem>())
        { yield return item; foreach (var child in Walk(item.DropDownItems)) yield return child; }
    }
    public static string Output => Path.GetFullPath("tmp/verification_20261025/image_sequence");
    public static string Fixtures = "";
    static JsonObject Copy(JsonObject node) => (JsonObject)node.DeepClone();
    public static FramePresentation FixturePresentation() => FramePresentation.Load(Fixtures, "manifests/frame-sequences.json");

    static void Managed()
    {
        var loader = new PackLoader(); var ctx = AgentContext.Resolve(loader, "kai");
        Check(ctx.Pack.Valid && ctx.IsSimple && ctx.IsImageSequence, "Kai is a native fixed-scene image pack");
        Check(ctx.Pack.Manifest!.Schema == "ap-pack/2", "Old application rejects the new schema");
        Check(ctx.AllowedRoots.SequenceEqual(new[] {ctx.IdentityRoot}), "Images cannot borrow another identity");
        // Parser cases use a fixed P0 fixture; the installed content may evolve.
        Fixtures = Path.Combine(Output, "fixtures/packs/frame-test");
        Directory.CreateDirectory(Path.Combine(Fixtures, "manifests"));
        Directory.CreateDirectory(Path.Combine(Fixtures, "events"));
        Directory.CreateDirectory(Path.Combine(Fixtures, "frames/p0_idle_blink"));
        foreach (var f in Directory.GetFiles(Path.Combine(ctx.IdentityRoot, "frames/p0_idle_blink")))
            File.Copy(f, Path.Combine(Fixtures, "frames/p0_idle_blink", Path.GetFileName(f)), true);
        File.WriteAllText(Path.Combine(Fixtures, "manifests/frame-sequences.json"), """
        {"schema":"ap-frames/1","width":1672,"height":941,"anchor":"frames/p0_idle_blink/01_open_master.png",
         "scene":"idle_blink","sequences":{"idle_blink":{"playback":"loop","frames":[
           {"file":"frames/p0_idle_blink/01_open_master.png","hold_ms":4000},
           {"file":"frames/p0_idle_blink/02_half_blink_candidate.png","hold_ms":60},
           {"file":"frames/p0_idle_blink/03_closed_blink_candidate.png","hold_ms":80},
           {"file":"frames/p0_idle_blink/01_open_master.png","hold_ms":2000}]}}}
        """);
        File.WriteAllText(Path.Combine(Fixtures, "events/manifest.json"),
            """{"schema_version":"ap-events/1.0","events":[]}""");
        var frames = FixturePresentation();
        Check(ctx.Frames!.Warnings.Count == 0, "Installed image content has no unavailable declarations");
        Check(frames.Width == 1672 && frames.Height == 941, "Odd source dimensions preserved");
        Check(frames.Scene.DurationMs == 6140, "Exact 4/0.06/0.08/2 second timing");
        Check(frames.Scene.Frames.Count == 4 && frames.Scene.Frames.Select(f => f.Path).Distinct().Count() == 3,
            "Four slots reuse the master");
        Check(frames.Scene.Frames.First().Path == frames.Scene.Frames.Last().Path, "Own anchor at both ends");
        Check(frames.Scene.AudioPath == null && frames.Speech == null, "No invented audio or speech visuals");
        Check(!Directory.GetFiles(ctx.IdentityRoot, "*.mp4", SearchOption.AllDirectories).Any(), "No video placeholders");
        var scene = new PackSceneSource(ctx).GetScene(Phase.Simple)!;
        Check(scene.Exists && scene.ImageSequence == ctx.Frames!.Scene, "Typed pipeline resource");
        var scheduler = new EventScheduler(); scheduler.LoadManifests(new[] {Path.Combine(Fixtures, "events/manifest.json")}, frames); scheduler.SetPhase("simple");
        Check(scheduler.Definitions.Count == 0 && scheduler.LoadError == null, "P0 exposes no nonexistent events");
        foreach (var id in new[] {"hashiko", "kasumi", "lily", "sunny", "pudding", "apty"})
        {
            var old = AgentContext.Resolve(loader, id);
            Check(old.Pack.Valid && !old.IsImageSequence && old.Frames == null, "Legacy video default: " + id);
            Check(new PackSceneSource(old).GetScene(old.IsSimple ? Phase.Simple : Phase.Day)?.Exists == true,
                "Legacy scene still resolves: " + id);
        }
        foreach (var language in new[] {"zh", "en", "ja"})
        {
            Loc.Initialize(language);
            var name = language == "zh" ? "凯" : language == "ja" ? "カイ" : "Kai";
            Check(ctx.DisplayName == name, "Supplied multilingual identity");
            using var tray = new TrayIcon();
            tray.Build(new TrayState { SimpleMode = true, CurrentPhase = "simple",
                Packs = loader.Packs.Select(p => new PackMenuItem { Id = p.Id, Name = p.DisplayName(), Active = p.Id == "kai" }).ToList() });
            var menu = (ContextMenuStrip)typeof(TrayIcon).GetField("_menu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tray)!;
            var items = Walk(menu.Items).ToList();
            Check(items.Any(i => i.Checked && i.Text == name), "Kai uses the existing role menu");
            Check(!items.Any(i => ((string?)i.Tag)?.StartsWith("preview-call:") == true ||
                ((string?)i.Tag)?.StartsWith("preview-away:") == true ||
                ((string?)i.Tag)?.StartsWith("preview-speak:") == true || ((string?)i.Tag)?.StartsWith("event:") == true),
                "Unsupported image sets have no menu entries");
        }
        Fixtures = Path.Combine(Output, "fixtures/packs/frame-test");
        Directory.CreateDirectory(Path.Combine(Fixtures, "manifests"));
        Directory.CreateDirectory(Path.Combine(Fixtures, "events"));
        Directory.CreateDirectory(Path.Combine(Fixtures, "frames/p0_idle_blink"));
        foreach (var f in Directory.GetFiles(Path.Combine(ctx.IdentityRoot, "frames/p0_idle_blink")))
            File.Copy(f, Path.Combine(Fixtures, "frames/p0_idle_blink", Path.GetFileName(f)), true);
        var original = JsonNode.Parse(File.ReadAllText(frames.ManifestPath))!.AsObject();
        var manifestPath = Path.Combine(Fixtures, "manifests/frame-sequences.json");
        void Write(JsonObject value) => File.WriteAllText(manifestPath, value.ToJsonString());
        void Reject(Action<JsonObject> mutate, string why)
        {
            var doc = Copy(original); mutate(doc); Write(doc);
            bool failed = false;
            try { FramePresentation.Load(Fixtures, "manifests/frame-sequences.json"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException) { failed = true; }
            Check(failed, why);
        }
        Reject(n => n["schema"] = "ap-frames/9", "Unknown sequence schema rejected");
        Reject(n => n["width"] = 9999, "Dimension budget checked");
        Reject(n => n["height"] = 940, "Every PNG must match exact dimensions");
        Reject(n => n["anchor"] = "../outside.png", "Traversal rejected");
        Reject(n => n["anchor"] = "C:/Windows/file.png", "Absolute paths rejected");
        Reject(n => n["anchor"] = "https://example.com/master.png", "Remote media rejected");
        Reject(n => n["scene"] = "absent", "Missing required scene rejected");
        foreach (var hold in new[] {0, 19, -1, 60001})
            Reject(n => n["sequences"]!["idle_blink"]!["frames"]![0]!["hold_ms"] = hold, "Invalid frame timing rejected");
        Reject(n => n["sequences"]!["idle_blink"]!["playback"] = "once", "Idle cannot accidentally finish");
        Reject(n => n["sequences"]!["idle_blink"]!["transition"] = new JsonObject {["type"] = "crossfade", ["duration_ms"] = 100},
            "Crossfade cannot exceed half a blink hold");
        Reject(n => n["sequences"]!["idle_blink"]!["frames"]![1]!["file"] = "missing.png", "Missing required frame rejected");
        Reject(n => n["scenee"] = "idle_blink", "Typos are not silently accepted");
        var optional = Copy(original);
        optional["sequences"]!["broken"] = new JsonObject { ["frames"] = new JsonArray(new JsonObject {["file"] = "missing.png", ["hold_ms"] = 50}) };
        Write(optional);
        var partial = FixturePresentation();
        Check(partial.Scene.Exists && !partial.Sequences.ContainsKey("broken") && partial.Warnings.Count == 1,
            "An unavailable optional action leaves its own idle usable");
        var sound = Copy(original);
        sound["sequences"]!["idle_blink"]!["audio"] = new JsonObject {["file"] = "missing.wav"};
        Write(sound);
        Check(FixturePresentation().Scene.AudioPath == null, "Optional sound failure cannot disable or stall visuals");

        var prototype = Copy(original);
        JsonObject Sequence(string playback) => new() {
            ["playback"] = playback,
            ["frames"] = new JsonArray(
                new JsonObject { ["file"] = "frames/p0_idle_blink/01_open_master.png", ["hold_ms"] = 80 },
                new JsonObject { ["file"] = "frames/p0_idle_blink/02_half_blink_candidate.png", ["hold_ms"] = 60 },
                new JsonObject { ["file"] = "frames/p0_idle_blink/03_closed_blink_candidate.png", ["hold_ms"] = 80 },
                new JsonObject { ["file"] = "frames/p0_idle_blink/01_open_master.png", ["hold_ms"] = 80 })
        };
        prototype["sequences"]!["test_once"] = Sequence("once");
        prototype["sequences"]!["test_hold"] = Sequence("hold");
        prototype["sequences"]!["test_speech"] = Sequence("loop");
        prototype["sequences"]!["test_bad_sound"] = Sequence("once");
        prototype["sequences"]!["test_bad_sound"]!["audio"] = new JsonObject {["file"] = "broken.wav"};
        File.WriteAllText(Path.Combine(Fixtures, "broken.wav"), "not a wave file");
        prototype["speech"] = "test_speech";
        Write(prototype);
        var fixtureFrames = FixturePresentation();
        Check(fixtureFrames.Sequences.Count == 5 && fixtureFrames.Speech != null, "Test-only action/speech fixtures resolve");
        var eventPath = Path.Combine(Fixtures, "events/manifest.json");
        File.WriteAllText(eventPath, """
        {"schema_version":"ap-events/1.0","events":[
          {"id":"once","label":"TEST ONLY","phase":"simple","weight":1,"cooldown_seconds":1800,
           "clips":[{"id":"a","sequence":"test_once"}]},
          {"id":"leaving","kind":"conditional","condition":"call.video_incoming","phase":"simple",
           "clips":[{"id":"a","sequence":"test_hold"}]},
          {"id":"invalid","phase":"simple","clips":[{"id":"a","sequence":"missing"}]}
        ]}
        """);
        scheduler.LoadManifests(new[] {eventPath}, fixtureFrames); scheduler.SetPhase("simple");
        Check(scheduler.Definitions.Count == 2, "Missing optional sequence is excluded from scheduler");
        Check(scheduler.Find("once")!.Clips[0].ImageSequence?.Playback == "once", "Existing scheduler receives a typed finite action");
        Check(scheduler.Find("leaving")!.Clips[0].EndHold, "Phone lifecycle can own an image hold");
        int due = 0; scheduler.EventDue += (_, _) => due++;
        scheduler.SetFrequency(1); scheduler.IsBusy = () => true; scheduler.Tick(DateTime.Now.AddMinutes(3));
        Check(due == 0, "Image actions share busy exclusion with calls/voice");
        scheduler.IsBusy = () => false; scheduler.Tick(DateTime.Now.AddMinutes(4));
        Check(due == 1, "Existing random opportunity can select a finite image action");
        scheduler.LoadManifests(new[] {eventPath}); Check(scheduler.Definitions.Count == 0, "Sequence declarations cannot leak into video mode");

        // Test loader capability gates in a separate root; installed packages are never edited.
        var pack = JsonNode.Parse(File.ReadAllText(Path.Combine(ctx.IdentityRoot, "pack.json")))!.AsObject();
        pack["id"] = "frame-test";
        var scan = typeof(PackLoader).GetMethod("Scan", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var effective = typeof(PackLoader).GetMethod("ValidateExtends", BindingFlags.NonPublic | BindingFlags.Instance)!;
        bool Scan(JsonObject doc)
        {
            File.WriteAllText(Path.Combine(Fixtures, "pack.json"), doc.ToJsonString());
            scan.Invoke(loader, new object?[] {Path.GetDirectoryName(Fixtures), false}); effective.Invoke(loader, null);
            return loader.Find("frame-test")!.Valid;
        }
        Check(Scan(pack), "Native image pack validates without an MP4");
        foreach (var field in new[] {"schema", "media_mode", "ap_version_min", "kind"})
        {
            var doc = Copy(pack); doc[field] = field switch { "schema" => "ap-pack/1", "media_mode" => "unknown", "kind" => "full", _ => "99.0.0" };
            Check(!Scan(doc), "Unsupported native pack contract rejected: " + field);
        }
        var noCap = Copy(pack); noCap["required_capabilities"] = new JsonArray();
        Check(!Scan(noCap), "Capability is mandatory for the new media mode");
        var future = Copy(pack); future["required_capabilities"] = new JsonArray("image_sequences.v99");
        Check(!Scan(future), "Unknown capability cannot silently degrade");
        Check(Scan(pack), "Valid fixture restored");
        File.WriteAllText(Path.Combine(Output, "managed_tests.json"), JsonSerializer.Serialize(new {assertions = count, status = "PASS",
            packs = new PackLoader().Packs.Select(p => new {p.Id, p.Valid, mode = p.Manifest?.MediaMode})}, new JsonSerializerOptions {WriteIndented = true}));
        Console.WriteLine("Image schema, loader, scheduler and multilingual menus: " + count + " assertions passed.");
    }
    [STAThread]
    static int Main(string[] args)
    {
        try {
            Directory.CreateDirectory(Output); Managed();
            return args.Contains("--native") ? NativePlayback.Run(Output, args.Contains("--endurance")) : 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
