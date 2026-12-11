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

static class GreetingPlayback
{
    sealed record Trace(string Cycle,string Type,string Detail,double Milliseconds);
    static void Check(bool ok,string why) {if(!ok) throw new Exception(why);}
    static async Task Wait(Func<Task<bool>> predicate,string why,int seconds=30)
    {
        var until=DateTime.UtcNow.AddSeconds(seconds);
        while(DateTime.UtcNow<until){if(await predicate()) return;await Task.Delay(80);}
        throw new Exception(why);
    }
    static async Task<JsonElement> State(WebView2 view) =>
        JsonDocument.Parse(await view.CoreWebView2.ExecuteScriptAsync("""
        (()=>({videos:["b0","b1","g0","g1","e0","e1"].map(id=>{const v=document.getElementById(id);return{
          id,display:getComputedStyle(v).display,paused:v.paused,time:v.currentTime,
          frames:v.getVideoPlaybackQuality().totalVideoFrames,width:v.videoWidth,
          source:v.currentSrc}})}))()
        """)).RootElement.Clone();
    static async Task Capture(WebView2 view,string path)
    {
        await using var stream=File.Create(path);
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
    }
    static async Task RunAsync(string output)
    {
        Directory.CreateDirectory(output);
        var engine=new PlaybackEngine("apty-greeting-audit");
        typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(engine,Path.Combine(output,"isolated-greeting-webview"));
        var view=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(engine)!;
        var loader=new PackLoader();var traces=new List<Trace>();var cases=new List<object>();
        var began=DateTime.UtcNow;var cycle="startup";
        view.CoreWebView2InitializationCompleted+=(_,args)=>{
            if(!args.IsSuccess)return;
            view.CoreWebView2.WebMessageReceived+=(_,e)=>{
                string raw;try{raw=e.TryGetWebMessageAsString();}catch{raw=e.WebMessageAsJson;}
                using var doc=JsonDocument.Parse(raw);var j=doc.RootElement;
                var type=j.GetProperty("type").GetString()??"";
                if(type is "boot" or "bootgreeting")
                    traces.Add(new(cycle,type,j.GetProperty("detail").GetString()??"",
                                   (DateTime.UtcNow-began).TotalMilliseconds));
            };
        };
        void Configure(string id,bool reload)
        {
            if(reload)engine.StopAll();
            var context=AgentContext.Resolve(loader,id);
            var scheduler=new EventScheduler();scheduler.LoadManifests(context.EventManifestPaths);
            var greeting=scheduler.Definitions.Single(e=>e.Id==context.BootGreetingSimple).Clips.Single();
            engine.SetAllowedRoots(context.AllowedRoots);
            var source=new PackSceneSource(context);engine.SetSceneClips(source);engine.SetBootMasters(source);
            engine.SetBootGreetings(greeting,null);
            engine.SetAgentIdentity(context.DisplayName,Loc.T("boot.agent_online",context.DisplayName),context.Location);
            if(reload)engine.ReloadForPack();
            engine.PlayPhase(Phase.Simple);
        }
        var win=new Window {Width=800,Height=450,WindowStyle=WindowStyle.None,
            Left=300,Top=100,ShowActivated=false,ShowInTaskbar=false,
            Title="Apty greeting media audit",Content=engine.Host};
        async Task ObserveGreeting(string label)
        {
            await Wait(async()=>{
                if(!engine.Ready)return false;
                var state=await State(view);
                return traces.Any(t=>t.Cycle==label&&t.Type=="bootgreeting"&&t.Detail.StartsWith("started")) &&
                  state.GetProperty("videos").EnumerateArray().Any(v=>
                    v.GetProperty("id").GetString()!.StartsWith("g")&&
                    v.GetProperty("display").GetString()=="block"&&
                    v.GetProperty("source").GetString()!.Contains("apty_greet.mp4")&&
                    v.GetProperty("frames").GetInt32()>0);
            },"The supplied greeting was not the first presented action: "+label);
            var handover=traces.First(t=>t.Cycle==label&&t.Type=="boot"&&t.Detail.StartsWith("handover start"));
            Check(handover.Detail.Contains("greeting=true"),"Startup handed over to a base loop instead of the greeting");
            await Wait(async()=> (await State(view)).GetProperty("videos").EnumerateArray().Any(v=>
                v.GetProperty("id").GetString()!.StartsWith("g")&&
                v.GetProperty("display").GetString()=="block"&&v.GetProperty("time").GetDouble()>3.5),
                "Greeting frame clock did not advance");
            var action=await State(view);
            await Capture(view,Path.Combine(output,label+"_greeting.png"));
            await Wait(async()=>{
                if(engine.BootGreetingActive)return false;
                var state=await State(view);var b=state.GetProperty("videos")[0];
                return b.GetProperty("display").GetString()=="block"&&!b.GetProperty("paused").GetBoolean()&&
                       b.GetProperty("source").GetString()!.Contains("scenes/simple.mp4");
            },"Greeting did not return to the own base loop");
            var first=await State(view);await Task.Delay(400);var restored=await State(view);
            Check(restored.GetProperty("videos")[0].GetProperty("frames").GetInt32()>
                  first.GetProperty("videos")[0].GetProperty("frames").GetInt32(),
                  "Restored base did not continue decoding");
            Check(traces.Count(t=>t.Cycle==label&&t.Type=="bootgreeting"&&t.Detail.StartsWith("started"))==1,
                  "Greeting repeated during one entry");
            await Capture(view,Path.Combine(output,label+"_restored.png"));
            cases.Add(new {cycle=label,action,restored,firstHandover=handover});
            Console.WriteLine("Native greeting passed: "+label);
        }
        try
        {
            Configure("apty",false);engine.SetVolume(0);
            win.Loaded+=(_,_)=>engine.OnHostLoaded();win.Show();
            await ObserveGreeting("startup");
            var baseBefore=await State(view);
            await Wait(async()=> (await State(view)).GetProperty("videos")[0].GetProperty("frames").GetInt32()-
                baseBefore.GetProperty("videos")[0].GetProperty("frames").GetInt32()>=1152,
                "Two complete standby loops did not decode",58);
            var twoLoops=await State(view);
            await Capture(view,Path.Combine(output,"apty_native_standby.png"));
            var apty=AgentContext.Resolve(loader,"apty");var pool=new EventScheduler();
            pool.LoadManifests(apty.EventManifestPaths);
            var jets=pool.Definitions.Single(e=>e.Id=="jet_boost").Clips.Single();
            bool boostCompleted=false;
            Check(engine.PlayEvent(new Clip("jet_boost",ClipKind.Event,jets.Path,false),
                  "apty-native-jet-boost",()=>boostCompleted=true),"Jet boost rejected");
            await Wait(async()=> (await State(view)).GetProperty("videos").EnumerateArray().Any(v=>
                v.GetProperty("id").GetString()!.StartsWith("e")&&
                v.GetProperty("display").GetString()=="block"&&
                v.GetProperty("source").GetString()!.Contains("apty_jet_boost.mp4")&&
                v.GetProperty("time").GetDouble()>3),
                "Jet boost did not present decoded frames",12);
            var boost=await State(view);
            await Capture(view,Path.Combine(output,"apty_native_jet_boost.png"));
            await Wait(()=>Task.FromResult(boostCompleted),"Jet boost did not complete",15);
            var restoredBefore=await State(view);await Task.Delay(500);var afterBoost=await State(view);
            Check(afterBoost.GetProperty("videos")[0].GetProperty("frames").GetInt32()>
                restoredBefore.GetProperty("videos")[0].GetProperty("frames").GetInt32(),
                "Standby stopped after jet boost");
            File.WriteAllText(Path.Combine(output,"native_actions.json"),JsonSerializer.Serialize(
                new{passed=true,baseBefore,twoLoops,boost,boostCompleted,afterBoost,audioMuted=true},
                new JsonSerializerOptions{WriteIndented=true}));
            cycle="other_pack";Configure("sunny",true);
            await Wait(()=>Task.FromResult(traces.Any(t=>t.Cycle=="other_pack"&&t.Type=="bootgreeting"&&
                t.Detail.StartsWith("started"))),"Other character did not enter");
            cycle="switch_to_apty";Configure("apty",true);
            await ObserveGreeting("switch_to_apty");
            File.WriteAllText(Path.Combine(output,"native_greeting.json"),JsonSerializer.Serialize(
                new {passed=true,cases,traces,renderedFrames=true,
                     note="Native WebView startup and actual Sunny-to-Apty reload; test audio muted."},
                new JsonSerializerOptions{WriteIndented=true}));
        }
        finally{engine.StopAll();engine.Dispose();win.Close();}
    }
    public static int Run(string output)
    {
        var app=new System.Windows.Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async(_,_)=>{
            try{await RunAsync(output);app.Shutdown(0);}
            catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
}