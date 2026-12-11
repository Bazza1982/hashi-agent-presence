using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

static class NativePlayback
{
    record Trace(string Case, string Type, string Token, string Detail, double Ms);
    static async Task Wait(Func<Task<bool>> test, string why, int seconds = 25)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until) { if (await test()) return; await Task.Delay(40); }
        throw new Exception(why);
    }
    static async Task<JsonElement> Script(WebView2 view, string js)
    {
        var raw = await view.CoreWebView2.ExecuteScriptAsync(js);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }
    static async Task<JsonElement> State(WebView2 view) => await Script(view, """
        (()=>({images:hashiko.imageState(),visible:hashiko.presentationState(),
          canvases:[...document.querySelectorAll(".image-sequence-layer")].map(c=>({
            id:c.id,display:getComputedStyle(c).display,width:c.width,height:c.height,frame:c.dataset.frame,
            box:{width:c.getBoundingClientRect().width,height:c.getBoundingClientRect().height}})),
          videos:[...document.querySelectorAll("video")].map(v=>({id:v.id,src:v.currentSrc,paused:v.paused,
            display:getComputedStyle(v).display,frames:v.getVideoPlaybackQuality().totalVideoFrames,time:v.currentTime})),
          badge:document.getElementById("badge").textContent}))()
        """);
    static async Task Capture(WebView2 view, string path)
    {
        await using var stream = File.Create(path);
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
    }
    static void Wave(string path, double seconds)
    {
        const int sr = 44100; var samples = (int)(seconds * sr);
        using var w = new BinaryWriter(File.Create(path));
        void Tag(string value) => w.Write(Encoding.ASCII.GetBytes(value));
        Tag("RIFF"); w.Write(36 + samples * 2); Tag("WAVE"); Tag("fmt "); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(sr); w.Write(sr * 2); w.Write((short)2); w.Write((short)16);
        Tag("data"); w.Write(samples * 2);
        for (var i = 0; i < samples; i++) w.Write((short)(350 * Math.Sin(2 * Math.PI * 330 * i / sr)));
    }
    static async Task RunAsync(string output, bool endurance)
    {
        Loc.Initialize("zh");
        var engine = new PlaybackEngine("image-sequence-native-audit");
        typeof(PlaybackEngine).GetField("_userDataDir", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(engine, Path.Combine(output, "isolated-image-webview"));
        var view = (WebView2)typeof(PlaybackEngine).GetField("_view", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine)!;
        var loader = new PackLoader(); var fixtures = Program.FixturePresentation();
        var traces = new List<Trace>(); var results = new List<object>();
        var began = Stopwatch.StartNew(); var testCase = "startup";
        view.CoreWebView2InitializationCompleted += (_, args) => {
            if (!args.IsSuccess) return;
            view.CoreWebView2.WebMessageReceived += (_, e) => {
                string raw; try { raw = e.TryGetWebMessageAsString(); } catch { raw = e.WebMessageAsJson; }
                using var d = JsonDocument.Parse(raw); var j = d.RootElement;
                var type = j.GetProperty("type").GetString() ?? "";
                if (type is "ready" or "boot" or "bootgreeting" or "imagesequence" or "imageerror" or "imageaudio" or "voiceended" or "voicefailed" or "voicespeak")
                    traces.Add(new(testCase, type, j.GetProperty("token").GetString() ?? "",
                        j.GetProperty("detail").GetString() ?? "", began.Elapsed.TotalMilliseconds));
            };
        };
        void Configure(string id, bool reload, bool fixtureGreeting = false)
        {
            if (reload) engine.StopAll();
            var ctx = AgentContext.Resolve(loader, id);
            engine.SetAllowedRoots(ctx.AllowedRoots.Append(Program.Fixtures));
            var scenes = new PackSceneSource(ctx);
            engine.SetSceneClips(scenes); engine.SetBootMasters(scenes);
            engine.SetBootGreetings(fixtureGreeting ? new EventClipRef {Id = "fixture", Path = fixtures.ManifestPath,
                ImageSequence = fixtures.Sequences["test_once"]} : null, null);
            engine.SetAgentIdentity(ctx.DisplayName, Loc.T("boot.agent_online", ctx.DisplayName), ctx.Location);
            if (reload) engine.ReloadForPack();
            engine.PlayPhase(Phase.Simple);
        }
        var win = new Window {Width = 900, Height = 560, Left = 250, Top = 80, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, Title = "Kai native image mode verification", Content = engine.Host};
        var ended = new List<string>(); var held = new List<string>(); var failed = new List<string>();
        var voiceEnds = new List<(string Token,string Reason)>();
        engine.EventClipEnded += ended.Add; engine.EventHoldStarted += held.Add;
        engine.EventClipFailed += (token, _) => failed.Add(token);
        engine.SpeakEnded += (token, reason) => voiceEnds.Add((token, reason));
        engine.SpeakFailed += (token, _) => voiceEnds.Add((token, "failed"));
        Clip ImageEvent(string id) => new(id, ClipKind.Event, fixtures.ManifestPath, Loop:false)
            {ImageSequence = fixtures.Sequences[id]};
        async Task Booted(string label, bool images)
        {
            await Wait(async () => {
                if (!engine.Ready || !traces.Any(t => t.Case == label && t.Type == "boot" && t.Detail.StartsWith("handover done")))
                    return false;
                var state = await State(view);
                return images ? state.GetProperty("images").GetProperty("base").GetProperty("ready").GetBoolean()
                    : state.GetProperty("videos").EnumerateArray().Any(v => v.GetProperty("id").GetString() == "b0" &&
                        v.GetProperty("frames").GetInt32() > 0 && !v.GetProperty("paused").GetBoolean());
            }, "Native handover failed: " + label);
        }
        try
        {
            Configure("kai", false); win.Show(); engine.OnHostLoaded(); engine.SetVolume(0);
            await Booted("startup", true);
            var start = await State(view);
            Program.Check(start.GetProperty("canvases")[0].GetProperty("width").GetInt32() == 1672 &&
                start.GetProperty("canvases")[0].GetProperty("height").GetInt32() == 941, "Native canvas keeps all odd-height pixels");
            Program.Check(start.GetProperty("videos").EnumerateArray().All(v => v.GetProperty("src").GetString() == ""),
                "Kai loads zero video sources");
            var idleStarted = Stopwatch.StartNew();
            var installedScene = AgentContext.Resolve(loader, "kai").Frames!.Scene;
            var expectedIdleBytes = installedScene.Frames.Select(f => f.Path).Distinct().Count() * 1672L * 941 * 4;
            int seconds = endurance ? 600 : Math.Max(14, (int)Math.Ceiling(installedScene.DurationMs / 1000.0 * 2) + 1);
            var samples = new List<object>();
            var firstResources = Resources(view);
            while (idleStarted.Elapsed.TotalSeconds < seconds)
            {
                await Task.Delay(endurance ? 10000 : 1000);
                var state = await State(view); var images = state.GetProperty("images");
                Program.Check(images.GetProperty("cache_bytes").GetInt64() == expectedIdleBytes, "Decoded cache remains bounded");
                Program.Check(!engine.IsEventPlaying && !engine.IsHolding && !engine.SpeakPlaying, "Idle has no leaked owner");
                samples.Add(new {seconds = idleStarted.Elapsed.TotalSeconds, state = images, resources = Resources(view)});
                if ((int)idleStarted.Elapsed.TotalSeconds % 30 < 11)
                    Console.WriteLine("Native idle: " + (int)idleStarted.Elapsed.TotalSeconds + "/" + seconds + "s, cache=" + images.GetProperty("cache_bytes"));
            }
            var idleEnd = await State(view);
            var idleResources = new {start = firstResources, end = Resources(view), elapsed_seconds = idleStarted.Elapsed.TotalSeconds};
            var frameTraces = traces.Where(t => t.Case == "startup" && t.Type == "imagesequence")
                .Select(t => JsonDocument.Parse(t.Detail).RootElement.Clone()).Where(j => j.GetProperty("status").GetString() == "frame").ToList();
            Program.Check(Enumerable.Range(0, installedScene.Frames.Count).All(i => frameTraces.Any(t => t.GetProperty("frame").GetInt32() == i)),
                "All installed idle slots actually present in native WebView");
            Program.Check(frameTraces.Max(t => t.GetProperty("cycle").GetInt32()) >= 2, "At least two complete native loops");
            await Capture(view, Path.Combine(output, "kai_native_idle.png"));
            results.Add(new {test = "idle", duration_seconds = seconds, resources = idleResources, samples, before = start, after = idleEnd});
            Console.WriteLine("Native idle passed.");

            testCase = "pause";
            engine.PauseBase(true); await Task.Delay(100);
            var paused = (await State(view)).GetProperty("images").GetProperty("base");
            await Task.Delay(600);
            var frozen = (await State(view)).GetProperty("images").GetProperty("base");
            Program.Check(frozen.GetProperty("elapsed_ms").GetDouble() == paused.GetProperty("elapsed_ms").GetDouble(),
                "Native pause freezes the hold clock");
            engine.PauseBase(false);

            testCase = "hidden";
            engine.SetPresentationVisible(false); await Task.Delay(100);
            var hidden = (await State(view)).GetProperty("images").GetProperty("base");
            await Task.Delay(600);
            var hiddenAfter = (await State(view)).GetProperty("images").GetProperty("base");
            Program.Check(!hiddenAfter.GetProperty("timer").GetBoolean() &&
                hidden.GetProperty("ticks").GetInt32() == hiddenAfter.GetProperty("ticks").GetInt32(),
                "Hidden native idle has no sequence timer or redraws");
            engine.SetPresentationVisible(true); await Task.Delay(100);
            var restored = await State(view);
            Program.Check(restored.GetProperty("canvases")[0].GetProperty("display").GetString() == "block", "Native hidden restore paints current frame");

            testCase = "events";
            for (int i = 0; i < 10; i++)
            {
                var token = "repeat-" + i;
                Program.Check(engine.PlayEvent(ImageEvent("test_once"), token), "Finite native image action accepted");
                await Wait(() => Task.FromResult(ended.Contains(token)), "Image event did not finish", 4);
                Program.Check(ended.Count(t => t == token) == 1 && !engine.IsEventPlaying, "Exactly one native event completion");
            }
            engine.PlayEvent(ImageEvent("test_once"), "paused-base-action"); engine.PauseBase(true);
            await Wait(() => Task.FromResult(ended.Contains("paused-base-action")), "Pausing the background froze the finite image event", 4);
            engine.PauseBase(false);
            Program.Check(engine.PlayEvent(ImageEvent("test_bad_sound"), "bad-sound"), "Optional invalid sound still accepts visuals");
            await Wait(() => Task.FromResult(ended.Contains("bad-sound")), "Optional sound failure stalled visuals", 4);
            Program.Check(traces.Any(t => t.Type == "imageaudio" && t.Detail.Contains("failed")), "Optional sound error reported");
            Program.Check(failed.Count == 0, "No successful image action was failed by optional audio");

            testCase = "hold";
            var holdClip = ImageEvent("test_hold") with {HoldOnEnd = true};
            Program.Check(engine.PlayEvent(holdClip, "phone-hold"), "Phone image departure accepted");
            await Wait(() => Task.FromResult(engine.IsHolding), "Image phone did not enter held state", 4);
            await Task.Delay(500);
            Program.Check(engine.IsHolding && held.Count(t => t == "phone-hold") == 1 && !ended.Contains("phone-hold"),
                "Native hold outlives sequence duration without false completion");
            engine.SetPresentationVisible(false); await Task.Delay(100);
            engine.SetPresentationVisible(true); await Task.Delay(100);
            Program.Check(engine.IsHolding, "Hidden restore preserves call-owned image hold");
            engine.ReleaseHold(); engine.ReleaseHold();
            Program.Check(!engine.IsHolding, "Idempotent image hold release");

            testCase = "hidden-event";
            engine.SetPresentationVisible(false);
            engine.PlayEvent(ImageEvent("test_once"), "hidden-finite");
            await Wait(() => Task.FromResult(ended.Contains("hidden-finite")), "Hidden finite timeline never ended", 4);
            engine.SetPresentationVisible(true);

            testCase = "visible-voice";
            var wave = Path.Combine(output, "test_reply.wav"); Wave(wave, 2.0);
            Program.Check(engine.BeginAudioOnly(wave, "visible-reply"), "Real voice accepted with visible PNGs and no speak video");
            await Wait(async () => (await State(view)).GetProperty("images").GetProperty("voice").GetBoolean(), "Voice anchor never displayed");
            await Capture(view, Path.Combine(output, "kai_native_voice_anchor.png"));
            var voiceStart = Stopwatch.StartNew();
            await Wait(() => Task.FromResult(voiceEnds.Any(v => v.Token == "visible-reply")), "Real audio never completed", 5);
            Program.Check(voiceEnds.Single(v => v.Token == "visible-reply").Reason == "completed" && voiceStart.Elapsed.TotalSeconds > 1.5,
                "Voice duration follows decoded audio, not a frame count");
            Program.Check(!(await State(view)).GetProperty("images").GetProperty("voice").GetBoolean(), "Voice returns to idle anchor");
            engine.BeginAudioOnly(wave, "interrupted-reply"); await Task.Delay(100); engine.StopSpeak();
            Program.Check(voiceEnds.Count(v => v.Token == "interrupted-reply" && v.Reason == "interrupted") == 1,
                "Voice interruption acknowledged once");
            engine.BeginAudioOnly(Path.Combine(Program.Fixtures, "broken.wav"), "bad-reply");
            await Wait(() => Task.FromResult(voiceEnds.Any(v => v.Token == "bad-reply")), "Invalid voice audio hung", 4);
            Program.Check(voiceEnds.Single(v => v.Token == "bad-reply").Reason == "failed", "Invalid audio fails and restores image presentation");

            testCase = "runtime-failure";
            var corrupt = Path.Combine(Program.Fixtures, "corrupt.png"); File.WriteAllText(corrupt, "not a PNG");
            var brokenFrame = fixtures.Sequences["test_once"] with {
                Frames = new[] {new ResolvedFrame(fixtures.Anchor, 50), new ResolvedFrame(corrupt, 50)}
            };
            Program.Check(engine.PlayEvent(new Clip("corrupt", ClipKind.Event, fixtures.ManifestPath, Loop:false)
                {ImageSequence = brokenFrame}, "corrupt-frame"), "Test-only runtime failure accepted for decode check");
            await Wait(() => Task.FromResult(failed.Contains("corrupt-frame")), "Corrupt PNG did not fail", 10);
            Program.Check(failed.Count(t => t == "corrupt-frame") == 1 && !engine.IsEventPlaying, "Corrupt event fails once and releases owner");
            Program.Check((await State(view)).GetProperty("canvases")[0].GetProperty("display").GetString() == "block",
                "Bad optional event preserves own idle");

            testCase = "audio-buses";
            Wave(Path.Combine(Program.Fixtures, "room.wav"), 1);
            var frameJson = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fixtures.ManifestPath))!;
            frameJson["sequences"]!["idle_blink"]!["audio"] = new System.Text.Json.Nodes.JsonObject {["file"] = "room.wav", ["gain"] = 0.5};
            var ambientManifest = Path.Combine(Program.Fixtures, "manifests/audio-fixture.json");
            File.WriteAllText(ambientManifest, frameJson.ToJsonString());
            var ambientFrames = FramePresentation.Load(Program.Fixtures, "manifests/audio-fixture.json");
            var synthetic = new AgentContext {Pack = new PackInfo {Id = "test-only", Valid = true, Frames = ambientFrames,
                Manifest = new PackManifest {Kind = "simple", MediaMode = "image_sequence"}},
                SceneSimple = ambientManifest, StillSimple = fixtures.Anchor};
            engine.SetSceneClips(new PackSceneSource(synthetic));
            await Wait(async () => (await State(view)).GetProperty("images").GetProperty("audio").GetProperty("ambient").GetBoolean(),
                "Optional ambient audio did not start");
            await Task.Delay(6300);
            Program.Check(traces.Count(t => t.Case == testCase && t.Type == "imageaudio" && t.Detail == "ambient started") == 1,
                "Frame changes do not restart ambience");
            var noDuck = ImageEvent("test_once") with {DuckBase = false};
            engine.PlayEvent(noDuck, "no-duck"); await Task.Delay(80);
            engine.SetPresentationVisible(false); engine.SetPresentationVisible(true); await Task.Delay(80);
            Program.Check((await State(view)).GetProperty("images").GetProperty("audio").GetProperty("ambient_gain").GetDouble() > 0.4,
                "Event duck=false survives visibility refresh");
            await Wait(() => Task.FromResult(ended.Contains("no-duck")), "No-duck image event did not finish", 4);
            engine.BeginAudioOnly(wave, "speech-fixture");
            await Task.Delay(350);
            var speechState = (await State(view)).GetProperty("images");
            Program.Check(speechState.GetProperty("speech").GetProperty("id").GetString() == "test_speech" &&
                speechState.GetProperty("speech").GetProperty("ready").GetBoolean(), "Optional speech sequence follows real audio");
            Program.Check(speechState.GetProperty("audio").GetProperty("ambient_gain").GetDouble() < 0.06,
                "Voice ducks ambience through the shared output chain");
            await Wait(() => Task.FromResult(voiceEnds.Any(v => v.Token == "speech-fixture")), "Speech image loop outlived real audio", 5);
            await Task.Delay(350);
            Program.Check((await State(view)).GetProperty("images").GetProperty("audio").GetProperty("ambient_gain").GetDouble() > 0.4,
                "Ambience restores after actual audio completion");

            testCase = "video-switch"; Configure("sunny", true); await Booted(testCase, false);
            var videoStart = await State(view); var videoResourcesStart = Resources(view);
            var measure = Stopwatch.StartNew(); await Task.Delay(endurance ? 30000 : 5000); var videoEnd = await State(view);
            Program.Check(videoEnd.GetProperty("videos")[0].GetProperty("frames").GetInt32() >
                videoStart.GetProperty("videos")[0].GetProperty("frames").GetInt32(), "Old video decoding continues after leaving images");
            Program.Check(videoEnd.GetProperty("images").GetProperty("cache_bytes").GetInt64() == 0, "Leaving image mode releases decoded images");
            results.Add(new {test = "video_baseline", elapsed_seconds = measure.Elapsed.TotalSeconds,
                start = videoResourcesStart, end = Resources(view), before = videoStart, after = videoEnd});
            await Capture(view, Path.Combine(output, "legacy_video_native.png"));

            testCase = "image-return"; Configure("kai", true); await Booted(testCase, true);
            Program.Check(!(await State(view)).GetProperty("images").GetProperty("voice").GetBoolean(), "Old audio callback cannot seize the new pack");
            testCase = "fixture-greeting"; Configure("kai", true, true); await Booted(testCase, true);
            await Wait(() => Task.FromResult(!engine.BootGreetingActive), "Image fixture greeting never finished", 4);
            Program.Check(traces.Any(t => t.Case == testCase && t.Type == "boot" && t.Detail.Contains("greeting=true")),
                "A declared image greeting is the first startup action");
            Program.Check(traces.Count(t => t.Case == testCase && t.Type == "bootgreeting" && t.Detail.StartsWith("started")) == 1,
                "Image fixture greeting starts once per activation");
            await Capture(view, Path.Combine(output, "kai_native_final.png"));
            testCase = "hidden-start"; Configure("kai", true, true); engine.SetPresentationVisible(false);
            await Wait(() => Task.FromResult(engine.Ready && traces.Any(t => t.Case == testCase && t.Type == "ready") &&
                !engine.BootGreetingActive), "Hidden startup left a consumed image greeting permanently busy", 10);
            engine.SetPresentationVisible(true); await Task.Delay(200);
            Program.Check((await State(view)).GetProperty("canvases")[0].GetProperty("display").GetString() == "block",
                "Hidden startup restores the current image scene");
            Console.WriteLine("Native image events, voice, holds, visibility and hot switching passed.");
        }
        finally
        {
            File.WriteAllText(Path.Combine(output, endurance ? "native_endurance.json" : "native_playback.json"),
                JsonSerializer.Serialize(new {results, traces, assertions = "See managed checks; exceptions fail process", native = true,
                    audio = "Actual WebAudio decoding, source clock and completion verified. Test master volume is zero.",
                    note = "Installed Kai idle runs natively; synthetic hold/greeting fixtures remain isolated under tmp."},
                    new JsonSerializerOptions {WriteIndented = true}));
            engine.StopAll(); engine.Dispose(); win.Close();
        }
    }

    // Same-host process family, including renderer/GPU/audio children. CPU is
    // cumulative CPU seconds; compare deltas over each recorded interval.
    sealed record ResourceSample(double CpuSeconds, long PrivateBytes, long WorkingSetBytes, int Processes);
    static ResourceSample Resources(WebView2 view)
    {
        var browser = (int)view.CoreWebView2.BrowserProcessId;
        var ids = new HashSet<int> {browser, Environment.ProcessId};
        var parents = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(2, 0);
        var entry = new ProcessEntry {dwSize = (uint)Marshal.SizeOf<ProcessEntry>()};
        if (Process32First(snap, ref entry)) do {parents[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;} while (Process32Next(snap, ref entry));
        CloseHandle(snap);
        for (int i = 0; i < 8; i++) foreach (var (pid, parent) in parents) if (ids.Contains(parent)) ids.Add(pid);
        double cpu = 0; long priv = 0, work = 0; int count = 0;
        foreach (var id in ids) try {using var p = Process.GetProcessById(id); cpu += p.TotalProcessorTime.TotalSeconds; priv += p.PrivateMemorySize64; work += p.WorkingSet64; count++;} catch {}
        return new(cpu, priv, work, count);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase;
        public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32First(IntPtr h,ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32Next(IntPtr h,ref ProcessEntry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    public static int Run(string output, bool endurance)
    {
        var app = new System.Windows.Application {ShutdownMode = ShutdownMode.OnExplicitShutdown};
        app.Startup += async (_, _) => {
            try {await RunAsync(output, endurance); app.Shutdown(0);}
            catch (Exception e) {Console.Error.WriteLine(e); app.Shutdown(1);}
        };
        return app.Run();
    }
}
