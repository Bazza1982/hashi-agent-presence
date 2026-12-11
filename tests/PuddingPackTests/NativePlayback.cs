using System.IO;
using System.Reflection;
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
    static void Check(bool ok,string why) { if(!ok) throw new Exception(why); }
    static async Task<JsonElement> State(WebView2 view) =>
        JsonDocument.Parse(await view.CoreWebView2.ExecuteScriptAsync("""
        (()=>({videos:["b0","b1","cv0","cv1"].map(id=>{const v=document.getElementById(id);return{
          id,display:getComputedStyle(v).display,paused:v.paused,time:v.currentTime,
          frames:v.getVideoPlaybackQuality().totalVideoFrames,width:v.videoWidth,muted:v.muted,
          source:v.currentSrc}})}))()
        """)).RootElement.Clone();
    static async Task Wait(Func<Task<bool>> predicate,string why,int seconds=15)
    {
        var deadline=DateTime.UtcNow.AddSeconds(seconds);
        while(DateTime.UtcNow<deadline) { if(await predicate()) return;await Task.Delay(100); }
        throw new Exception(why);
    }
    static JsonElement Base(JsonElement s) => s.GetProperty("videos")[0];
    static async Task Capture(WebView2 view,string path)
    {
        await using var stream=File.Create(path);
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
    }
    static async Task RunAsync(string pack,string output)
    {
        Directory.CreateDirectory(output);
        var engine=new PlaybackEngine("pudding-native-audit");
        typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(engine,Path.Combine(output,"isolated-pudding-webview"));
        var view=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.NonPublic|BindingFlags.Instance)!
            .GetValue(engine)!;
        var ctx=AgentContext.Resolve(new PackLoader(),"pudding");
        var reports=new List<JsonElement>();
        var win=new Window { Width=800,Height=450,WindowStyle=WindowStyle.None,
            Left=300,Top=100,ShowActivated=false,ShowInTaskbar=false,
            Title="Pudding native media audit",Content=engine.Host };
        try
        {
            engine.CallVideoMessage+=(context,detail)=>reports.Add(JsonDocument.Parse(detail).RootElement.Clone());
            engine.SetAllowedRoots([pack]);engine.SetSceneClips(new PackSceneSource(ctx));
            engine.SetVolume(0);engine.PlayPhase(Phase.Simple);
            win.Loaded+=(_,_)=>engine.OnHostLoaded();win.Show();
            await Wait(()=>Task.FromResult(engine.Ready),"Native WebView startup");
            await Wait(async()=>{var v=Base(await State(view));return v.GetProperty("width").GetInt32()==1280 &&
                v.GetProperty("frames").GetInt32()>0 && !v.GetProperty("paused").GetBoolean();},"Own base did not decode");
            var first=await State(view);
            await Capture(view,Path.Combine(output,"pudding_native_scene.png"));
            await Wait(async()=>Base(await State(view)).GetProperty("frames").GetInt32()-
                Base(first).GetProperty("frames").GetInt32()>=464,"Two native base loops did not decode",30);
            var twoLoops=await State(view);
            var call=CallVideoAssets.Load(pack,"simple");
            engine.BeginCallPreview("preview-pudding-native",call.Enter,call.Idle,call.Exit,"full");
            await Wait(()=>Task.FromResult(reports.Any(x=>x.GetProperty("stage").GetString()=="idle")),
                       "Camera approach did not reach idle",18);
            var idle=await State(view);
            Check(idle.GetProperty("videos").EnumerateArray().Any(v=>
                v.GetProperty("id").GetString()!.StartsWith("cv") &&
                v.GetProperty("display").GetString()=="block" && v.GetProperty("width").GetInt32()==1280 &&
                v.GetProperty("muted").GetBoolean()),"Own muted camera image was not presented");
            await Capture(view,Path.Combine(output,"pudding_native_call.png"));
            await Wait(()=>Task.FromResult(reports.Any(x=>x.GetProperty("event").GetString()=="finished")),
                       "Full camera preview did not return to base",16);
            Check(!reports.Any(x=>x.GetProperty("event").GetString() is "visual_failed" or "aborted"),
                  "Camera preview failed");
            var before=await State(view);await Task.Delay(400);var restored=await State(view);
            Check(Base(restored).GetProperty("frames").GetInt32()>Base(before).GetProperty("frames").GetInt32(),
                  "Restored base did not advance");
            await Capture(view,Path.Combine(output,"pudding_native_restored.png"));
            File.WriteAllText(Path.Combine(output,"native_playback.json"),
                JsonSerializer.Serialize(new{passed=true,first,twoLoops,callIdle=idle,restored,reports,
                    note="Native WebView rendered-frame captures; Windows desktop remained locked."},
                new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine("Native Pudding playback: two decoded base loops, complete camera preview and advancing restored base passed.");
        }
        finally {engine.StopAll();engine.Dispose();win.Close();}
    }
    public static int Run(string pack,string output)
    {
        var app=new System.Windows.Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async(_,_)=>{
            try {await RunAsync(pack,output);app.Shutdown(0);}
            catch(Exception ex) {Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
}
