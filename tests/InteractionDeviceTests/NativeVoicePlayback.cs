using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Wpf;

internal static class NativeVoicePlayback
{
    private static int _checks;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        _checks++;
    }
    private static async Task Wait(Func<Task<bool>> test, string name, int seconds = 20)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            if (await test()) return;
            await Task.Delay(30);
        }
        throw new Exception(name);
    }
    private static async Task<JsonElement> Script(WebView2 view, string source) =>
        JsonDocument.Parse(await view.CoreWebView2.ExecuteScriptAsync(source)).RootElement.Clone();
    private static void Wave(string path, double seconds)
    {
        const int rate = 44100;
        var count = (int)(seconds * rate);
        using var writer = new BinaryWriter(File.Create(path));
        void Tag(string value) => writer.Write(Encoding.ASCII.GetBytes(value));
        Tag("RIFF"); writer.Write(36 + count * 2); Tag("WAVE"); Tag("fmt "); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
        writer.Write((short)2); writer.Write((short)16); Tag("data"); writer.Write(count * 2);
        for (var i = 0; i < count; i++) writer.Write((short)(160 * Math.Sin(2 * Math.PI * 220 * i / rate)));
    }
    private static async Task Native()
    {
        var output = Path.GetFullPath("tmp/verification_20261026/voice_stop/native");
        Directory.CreateDirectory(output);
        Loc.Initialize("zh");
        var engine = new PlaybackEngine("voice-stop-verification");
        typeof(PlaybackEngine).GetField("_userDataDir", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(engine, Path.Combine(output, "isolated-webview"));
        var view = (WebView2)typeof(PlaybackEngine).GetField("_view", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine)!;
        var boots = 0;
        var expectedBoot = 0;
        view.CoreWebView2InitializationCompleted += (_, ready) =>
        {
            if (!ready.IsSuccess) return;
            view.CoreWebView2.WebMessageReceived += (_, message) =>
            {
                string raw;
                try { raw = message.TryGetWebMessageAsString(); } catch { raw = message.WebMessageAsJson; }
                using var parsed = JsonDocument.Parse(raw);
                var value = parsed.RootElement;
                if (value.GetProperty("type").GetString() == "boot" &&
                    (value.GetProperty("detail").GetString() ?? "").StartsWith("handover done"))
                    boots++;
            };
        };
        var device = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
        var button = (Button)typeof(InteractionDevice).GetField("_stopVoice", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(device)!;
        engine.SpeakPlayingChanged += device.SetVoicePlayback;
        device.VoiceStopRequested += engine.StopSpeak;
        var ended = new List<(string Token, string Reason)>();
        var failures = new List<string>();
        var changes = new List<bool>();
        engine.SpeakPlayingChanged += changes.Add;
        engine.SpeakEnded += (token, reason) => ended.Add((token, reason));
        engine.SpeakFailed += (token, reason) => failures.Add(token + ":" + reason);
        var window = new Window { Width = 720, Height = 420, Left = 200, Top = 80, ShowActivated = false,
            ShowInTaskbar = false, Title = "Voice stop native verification", Content = engine.Host };
        var loader = new PackLoader();
        AgentContext Configure(string id, bool reload)
        {
            if (reload) engine.StopAll();
            expectedBoot++;
            var context = AgentContext.Resolve(loader, id);
            engine.SetAllowedRoots(context.AllowedRoots.Append(output));
            var scenes = new PackSceneSource(context);
            engine.SetSceneClips(scenes); engine.SetBootMasters(scenes);
            engine.SetBootGreetings(null, null); engine.SetVolume(0);
            if (reload) engine.ReloadForPack();
            engine.PlayPhase(Phase.Simple);
            return context;
        }
        async Task Instrument()
        {
            await Wait(() => Task.FromResult(engine.Ready), "Native renderer readiness");
            await Wait(() => Task.FromResult(boots >= expectedBoot), "Boot handover", 35);
            await Script(view, """
                (() => {
                  window.__voiceStopProbe = [];
                  const original = AudioContext.prototype.createBufferSource;
                  AudioContext.prototype.createBufferSource = function() {
                    const source = original.call(this), record = {started:false,stopped:false,ended:false,duration:0};
                    window.__voiceStopProbe.push(record);
                    const start = source.start.bind(source), stop = source.stop.bind(source);
                    source.start = (...args) => {record.started=true;record.duration=source.buffer ? source.buffer.duration : 0;return start(...args);};
                    source.stop = (...args) => {record.stopped=true;return stop(...args);};
                    source.addEventListener('ended',()=>record.ended=true);
                    return source;
                  };
                  return true;
                })()
                """);
        }
        async Task<bool> AudioStarted() => (await Script(view,
            "window.__voiceStopProbe.some(s=>s.started && !s.ended && Math.abs(s.duration-20)<.01)")).GetBoolean();
        async Task Stop(string token, bool audio, bool images)
        {
            Check(engine.SpeakPlaying && button.Visibility == Visibility.Visible, token + ": stop button appears");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!engine.SpeakPlaying && button.Visibility == Visibility.Collapsed, token + ": ownership and button clear immediately");
            await Wait(async () => (await Script(view,
                "['sp0','sp1','sp2'].every(id=>{const v=document.getElementById(id);return v.paused && v.style.display==='none';})")).GetBoolean(),
                token + ": all reply videos stop");
            if (audio)
                await Wait(async () => (await Script(view,
                    "window.__voiceStopProbe.filter(s=>s.started && Math.abs(s.duration-20)<.01).every(s=>s.stopped && s.ended)")).GetBoolean(),
                    token + ": Web Audio source must actually stop");
            if (images)
                Check(!(await Script(view, "hashiko.imageState().voice")).GetBoolean(), token + ": image speech releases");
            Check(ended.Count(e => e.Token == token && e.Reason == "interrupted") == 1, token + ": exactly one interruption receipt");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            engine.StopSpeak();
            await Task.Delay(120);
            Check(ended.Count(e => e.Token == token) == 1, token + ": repeated stop is inert");
        }
        try
        {
            var context = Configure("kasumi", false);
            window.Loaded += (_, _) => engine.OnHostLoaded();
            window.Show(); device.Show();
            await Instrument();
            var voice = context.SpeakForPhase("simple")!.Value;
            var longAudio = Path.Combine(output, "long.wav"); Wave(longAudio, 20);
            var shortAudio = Path.Combine(output, "short.wav"); Wave(shortAudio, .25);
            Check(engine.BeginSpeak(voice.Intro, voice.Loop, voice.Outro, longAudio, 600, "intro-stop"), "Video intro starts");
            await Wait(async () => (await Script(view, "document.getElementById('sp0').style.display==='block'")).GetBoolean(), "Visible intro");
            await Stop("intro-stop", false, false);
            Check(engine.BeginSpeak(voice.Intro, voice.Loop, voice.Outro, longAudio, 600, "loop-stop"), "Video speech starts");
            await Wait(AudioStarted, "Voice audio really starts");
            await Stop("loop-stop", true, false);
            await Wait(async () => (await Script(view,
                "[...document.querySelectorAll('video')].some(v=>/^b/.test(v.id)&&v.style.display==='block'&&!v.paused)")).GetBoolean(),
                "Video ambient loop resumes");
            Check(engine.BeginAudioOnly(shortAudio, "natural-end"), "A new reply remains playable after stop");
            await Wait(() => Task.FromResult(ended.Any(e => e.Token == "natural-end")), "Natural audio completion");
            Check(!engine.SpeakPlaying && button.Visibility == Visibility.Collapsed &&
                ended.Single(e => e.Token == "natural-end").Reason == "completed", "Natural completion hides stop");
            Configure("kai", true);
            await Instrument();
            Check(engine.BeginAudioOnly(longAudio, "image-stop"), "Image speech starts");
            await Wait(AudioStarted, "Image audio starts");
            await Stop("image-stop", true, true);
            engine.SetPresentationVisible(false);
            Check(engine.BeginAudioOnly(longAudio, "hidden-stop"), "Hidden companion still plays audio");
            await Wait(AudioStarted, "Hidden audio starts");
            await Stop("hidden-stop", true, true);
            engine.SetPresentationVisible(true);
            Check(!engine.BeginAudioOnly(Path.Combine(output, "missing.wav"), "missing"), "Missing audio rejected");
            Check(button.Visibility == Visibility.Collapsed, "Rejected playback has no stop button");
            Check(changes.Count(x => x) == changes.Count(x => !x), "All voice states have balanced transitions");
            Check(failures.Count == 0, "No native media failures");
            File.WriteAllText(Path.Combine(output, "verification.json"), JsonSerializer.Serialize(
                new { checks = _checks, ended = ended.Select(e => new { e.Token, e.Reason }), changes, failures,
                    scope = "Real muted WebView video/image/hidden audio with actual AudioBufferSource stop/end instrumentation" },
                new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Native voice stop: {_checks} assertions passed for video, images and hidden playback.");
        }
        finally { engine.StopAll(); device.Close(); engine.Dispose(); window.Close(); }
    }
    public static int Run()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try { await Native(); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }
}
