using System.Reflection;
using System.Text.Json;
using System.Windows;
using Hashiko;
using Hashiko.Pipeline;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    private sealed class Source(string path) : IClipSource
    {
        public Clip? GetScene(Phase phase) => phase == Phase.Simple ? null : new("visibility-test", ClipKind.Scene, path);
        public string? GetStill(Phase phase) => null;
    }
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static async Task<JsonElement> State(WebView2 view)
    {
        var raw = await view.CoreWebView2.ExecuteScriptAsync("""
        (() => ({visible:document.body.style.visibility,
          videos:["b0","b1"].map(id=>{const v=document.getElementById(id);return {
            id,display:getComputedStyle(v).display,paused:v.paused,time:v.currentTime,
            width:v.videoWidth,ready:v.readyState,frames:v.getVideoPlaybackQuality().totalVideoFrames}})}))()
        """);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }
    private static async Task Wait(Func<Task<bool>> predicate, string reason)
    {
        var until = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < until) { if (await predicate()) return; await Task.Delay(100); }
        throw new Exception(reason);
    }
    private static async Task Run(string clip, string evidence)
    {
        var engine = new PlaybackEngine("visibility-regression");
        typeof(PlaybackEngine).GetField("_userDataDir", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(engine, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(evidence)!, "isolated-webview"));
        var view = (WebView2)typeof(PlaybackEngine).GetField("_view", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        view.CoreWebView2InitializationCompleted += (_, e) => {
            if (!e.IsSuccess) Console.Error.WriteLine("WebView init: " + e.InitializationException);
        };
        var win = new Window { Width=320, Height=180, Left=400, Top=120, ShowInTaskbar=false,
            ShowActivated=false, Title="HAP visibility regression", Content=engine.Host };
        var cases = new List<object>();
        try
        {
            engine.SetAllowedRoots([System.IO.Path.GetDirectoryName(clip)!]);
            engine.SetSceneClips(new Source(clip)); engine.SetVolume(0); engine.PlayPhase(Phase.Day);
            engine.SetPresentationVisible(false);
            win.Loaded += (_, _) => engine.OnHostLoaded();
            win.Show();
            await Wait(() => Task.FromResult(engine.Ready), "native WebView did not become ready");
            await Task.Delay(150);
            for (var cycle=0; cycle<3; cycle++)
            {
                engine.SetPresentationVisible(false); win.Hide();
                var phase = cycle==0 ? Phase.Day : Phase.Night;
                engine.PlayPhase(phase);
                await Task.Delay(100);
                var hidden=await State(view);
                Check(hidden.GetProperty("visible").GetString()=="hidden","hidden body still visible");
                Check(hidden.GetProperty("videos").EnumerateArray().All(v=>v.GetProperty("paused").GetBoolean()),
                    "hidden ambient video did not pause");
                engine.SetPresentationVisible(true); win.Show();
                var index=cycle==0 ? 0 : 1;
                Console.WriteLine("Checking native cycle " + cycle);
                await Wait(async () => {
                    var s=await State(view);var v=s.GetProperty("videos")[index];
                    return s.GetProperty("visible").GetString()=="visible" &&
                        v.GetProperty("display").GetString()!="none" &&
                        !v.GetProperty("paused").GetBoolean() && v.GetProperty("width").GetInt32()>0 &&
                        v.GetProperty("frames").GetInt32()>0;
                },"show did not restore an actual decoded, visible video");
                var first=await State(view);await Task.Delay(300);var second=await State(view);
                var a=first.GetProperty("videos")[index];var b=second.GetProperty("videos")[index];
                Check(b.GetProperty("time").GetDouble()>a.GetProperty("time").GetDouble() &&
                    b.GetProperty("frames").GetInt32()>a.GetProperty("frames").GetInt32(),
                    "visible media did not advance its time and decoded frames");
                cases.Add(new { cycle, hidden, visible=second });
            }
            System.IO.File.WriteAllText(evidence,JsonSerializer.Serialize(new { passed=cases.Count, cases },
                new JsonSerializerOptions { WriteIndented=true }));
            Console.WriteLine("Native WebView hide/show recovery: 3 cycles passed with visible advancing video frames.");
        }
        finally { engine.StopAll(); engine.Dispose(); win.Close(); }
    }
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length!=2) { Console.Error.WriteLine("Provide a local test clip and evidence JSON path."); return 2; }
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) => {
            try { await Run(args[0],args[1]); app.Shutdown(0); }
            catch(Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        };
        return app.Run();
    }
}
