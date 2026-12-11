using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Forms;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

static class Program
{
    static int count;
    static string output = Path.GetFullPath("tmp/verification_20261026/kai_lifelike");
    static AgentContext context = null!;
    static EventScheduler scheduler = null!;
    static void Check(bool ok,string why) {count++;if(!ok)throw new Exception(why);}
    static IEnumerable<ToolStripMenuItem> Walk(ToolStripItemCollection items)
    {
        foreach(var i in items.OfType<ToolStripMenuItem>())
        {yield return i;foreach(var child in Walk(i.DropDownItems))yield return child;}
    }
    static void Managed(bool installed)
    {
        var loader=new PackLoader();
        if(!installed)
        {
            ((List<PackInfo>)typeof(PackLoader).GetField("_packs",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(loader)!).Clear();
            typeof(PackLoader).GetMethod("Scan",BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(loader,new object?[]{Path.Combine(output,"prepared"),false});
            typeof(PackLoader).GetMethod("ValidateExtends",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(loader,null);
        }
        context=AgentContext.Resolve(loader,"kai");
        Check(context.Pack.Valid&&context.IsSimple&&context.IsImageSequence,"Native image candidate resolves");
        Check(context.Pack.Manifest!.Version=="1.1.0","Content revision is explicit");
        var frames=context.Frames!;
        Check(frames.Warnings.Count==0,"No optional action was silently dropped");
        Check(frames.Scene.DurationMs>=20000&&frames.Scene.Frames.Select(f=>f.Path).Distinct().Count()>=6,
              "Continuous respiration and blinks exist in the idle");
        Check(frames.Scene.AudioPath!=null&&File.Exists(frames.Scene.AudioPath),"Real separate ambient sound exists");
        Check(!Directory.GetFiles(context.IdentityRoot,"*.mp4",SearchOption.AllDirectories).Any(),"No video substitution");
        scheduler=new EventScheduler();
        scheduler.LoadManifests(context.EventManifestPaths,frames);scheduler.SetPhase("simple");
        var expected=new[]{"deep_breath","look_down","look_up","rest_eyes"};
        Check(scheduler.LoadError==null&&scheduler.Definitions.Select(e=>e.Id).Order().SequenceEqual(expected.Order()),
              "Four finite random image actions load");
        var sceneFiles=frames.Scene.Frames.Select(f=>f.Path).ToHashSet();
        foreach(var e in scheduler.Definitions)
        {
            var s=e.Clips.Single().ImageSequence!;
            Check(e.Kind=="periodic"&&e.Weight>0&&e.CooldownSeconds>=180&&
                  !e.Clips[0].Loop&&!e.Clips[0].EndHold,"Shared periodic event: "+e.Id);
            Check(s.Frames.First().Path==frames.Anchor&&s.Frames.Last().Path==frames.Anchor,
                  "Own entry and return anchor: "+e.Id);
            var shared=sceneFiles.Union(s.Frames.Select(f=>f.Path)).Count()*1672L*941*4;
            Check(shared<=FramePresentation.MaxDecodedBytes,"Combined scene/action preloads fit cache: "+e.Id);
        }
        int due=0;
        scheduler.EventDue+=(e,c)=>{due++;Check(expected.Contains(e.Id)&&c.ImageSequence!=null,"Normal random draw selects a real image action");};
        scheduler.SetFrequency(1);scheduler.IsBusy=()=>true;scheduler.Tick(DateTime.Now.AddMinutes(2));
        Check(due==0,"Busy voice/call owner excludes random actions");
        scheduler.IsBusy=()=>false;scheduler.Tick(DateTime.Now.AddMinutes(3));
        Check(due==1,"A real random opportunity selects from the content pool");
        var menus=new List<object>();
        foreach(var language in new[]{"zh","en","ja"})
        {
            Loc.Initialize(language);
            using var tray=new TrayIcon();var commands=new List<string>();tray.Command+=commands.Add;
            tray.Build(new TrayState{SimpleMode=true,CurrentPhase="simple",
                Events=scheduler.Definitions.Select(e=>new TrayEventItem{Id=e.Id,Label=e.DisplayLabel(),Kind=e.Kind,Phase=e.Phase}).ToList()});
            var menu=(ContextMenuStrip)typeof(TrayIcon).GetField("_menu",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(tray)!;
            var items=Walk(menu.Items).ToList();
            foreach(var id in expected)
            {
                var item=items.Single(i=>(string?)i.Tag=="event:"+id);
                Check(item.Text==scheduler.Find(id)!.DisplayLabel(),"Localized action: "+language+"/"+id);
                item.PerformClick();Check(commands.Last()=="event:"+id,"Native preview command: "+id);
            }
            Check(!items.Any(i=>((string?)i.Tag)?.StartsWith("preview-call:")==true),"No fictional video call");
            menus.Add(new{language,actions=items.Where(i=>((string?)i.Tag)?.StartsWith("event:")==true).Select(i=>new{i.Text,i.Tag}).ToList()});
        }
        File.WriteAllText(Path.Combine(output,"content_tests.json"),JsonSerializer.Serialize(new{passed=true,assertions=count,randomDraws=due,menus},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("Kai content, scheduler and menus: "+count+" checks passed.");
    }
    static async Task<JsonElement> State(WebView2 view)
    {
        var json=await view.CoreWebView2.ExecuteScriptAsync("hashiko.imageState()");
        return JsonDocument.Parse(json).RootElement.Clone();
    }
    static async Task Wait(Func<Task<bool>> condition,string message,double seconds=20)
    {
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed.TotalSeconds<seconds){if(await condition())return;await Task.Delay(40);}
        throw new Exception(message);
    }
    static async Task Native()
    {
        Loc.Initialize("zh");
        var engine=new PlaybackEngine("kai-lifelike-native-check");
        typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.Instance|BindingFlags.NonPublic)!
            .SetValue(engine,Path.Combine(output,"isolated-lifelike-webview"));
        var view=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(engine)!;
        var traces=new List<object>();var frameRecords=new List<(string Case,string Detail)>();
        var current="idle";var failures=new List<string>();var ended=new List<string>();var start=Stopwatch.StartNew();var handover=false;
        view.CoreWebView2InitializationCompleted+=(_,e)=>{
            if(!e.IsSuccess)return;
            view.CoreWebView2.WebMessageReceived+=(_,ev)=>{
                string raw;try{raw=ev.TryGetWebMessageAsString();}catch{raw=ev.WebMessageAsJson;}
                using var d=JsonDocument.Parse(raw);var j=d.RootElement;
                var type=j.GetProperty("type").GetString();
                if(type is "imagesequence" or "imageaudio" or "imageerror" or "boot")
                {
                    var detail=j.GetProperty("detail").GetString()??"";
                    if(type=="boot"&&detail.StartsWith("handover done"))handover=true;
                    traces.Add(new{case_id=current,type,detail,ms=start.Elapsed.TotalMilliseconds});
                    if(type=="imagesequence")frameRecords.Add((current,detail));
                    if(type=="imageerror")failures.Add(detail);
                }
            };
        };
        engine.EventClipEnded+=ended.Add;
        engine.EventClipFailed+=(token,why)=>failures.Add(token+":"+why);
        engine.SetAllowedRoots(context.AllowedRoots);
        var scenes=new PackSceneSource(context);
        engine.SetSceneClips(scenes);engine.SetBootMasters(scenes);
        engine.SetBootGreetings(null,null);engine.SetAgentIdentity(context.DisplayName,"Kai P1",context.Location);
        engine.PlayPhase(Phase.Simple);
        var window=new Window{Title="Kai P1 native content verification",Width=1100,Height=660,
            Left=160,Top=100,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,Content=engine.Host};
        var samples=new List<object>();var actions=new List<object>();
        try
        {
            window.Show();engine.OnHostLoaded();engine.SetVolume(0);
            await Wait(async()=>engine.Ready&&handover&&(await State(view)).GetProperty("base").GetProperty("ready").GetBoolean(),"Native idle handover not ready");
            var watch=Stopwatch.StartNew();
            while(watch.Elapsed.TotalMilliseconds<context.Frames!.Scene.DurationMs*2+1000)
            {
                var state=await State(view);
                Check(state.GetProperty("cache_bytes").GetInt64()<=FramePresentation.MaxDecodedBytes,"Native decoded cache stays bounded");
                samples.Add(new{ms=watch.Elapsed.TotalMilliseconds,state});
                if(watch.Elapsed.TotalSeconds<4&&state.GetProperty("base").GetProperty("index").GetInt32()==3)
                {
                    await using var f=File.Create(Path.Combine(output,"Kai_P1_native_inhale.png"));
                    await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
                }
                await Task.Delay(250);
            }
            var idleFrames=frameRecords.Where(t=>t.Case=="idle").Select(t=>JsonDocument.Parse(t.Detail).RootElement.Clone())
                .Where(j=>j.GetProperty("status").GetString()=="frame").ToList();
            Check(Enumerable.Range(0,context.Frames.Scene.Frames.Count).All(i=>idleFrames.Any(j=>j.GetProperty("frame").GetInt32()==i)),
                  "Every breathing and blink slot was displayed");
            Check(idleFrames.Max(j=>j.GetProperty("cycle").GetInt32())>=2,"Two real native idle loops completed");
            foreach(var definition in scheduler.Definitions)
            {
                current=definition.Id;var token="kai-content-"+definition.Id;
                var s=definition.Clips.Single().ImageSequence!;
                var clip=new Clip(definition.Id,ClipKind.Event,s.Anchor,Loop:false){ImageSequence=s};
                var actionWatch=Stopwatch.StartNew();
                Check(engine.PlayEvent(clip,token),"Native finite action accepted: "+definition.Id);
                await Task.Delay(Math.Min(1800,s.DurationMs/2));
                await using(var f=File.Create(Path.Combine(output,"Kai_P1_native_"+definition.Id+".png")))
                    await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
                var active=await State(view);
                Check(active.GetProperty("cache_bytes").GetInt64()<=FramePresentation.MaxDecodedBytes,"Event and idle share bounded cache");
                await Wait(()=>Task.FromResult(ended.Contains(token)),"Action did not return to idle: "+definition.Id,12);
                Check(ended.Count(x=>x==token)==1&&!engine.IsEventPlaying&&!engine.IsHolding,"One completion and released owner: "+definition.Id);
                Check(actionWatch.Elapsed.TotalMilliseconds>=s.DurationMs-150,"No early action completion: "+definition.Id);
                await Task.Delay(100);
                Check((await State(view)).GetProperty("base").GetProperty("ready").GetBoolean(),"Idle ready after action: "+definition.Id);
                actions.Add(new{id=definition.Id,duration_ms=s.DurationMs,elapsed_ms=actionWatch.Elapsed.TotalMilliseconds,active});
            }
            Check(failures.Count==0,"No image/audio decode failures");
            await using(var f=File.Create(Path.Combine(output,"Kai_P1_native_final.png")))
                await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
            File.WriteAllText(Path.Combine(output,"native_content_tests.json"),
                JsonSerializer.Serialize(new{passed=true,assertions=count,elapsed_seconds=start.Elapsed.TotalSeconds,
                    samples,actions,traces,failures,audio="Native source decoding; verification master gain zero. Physical listening is not asserted."},
                    new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine("Native Kai: two breathing/blink loops, four action completions and restoration passed.");
        }
        finally{engine.StopAll();engine.Dispose();window.Close();}
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Managed(args.Contains("--installed"));
            if(!args.Contains("--native"))return 0;
            var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Startup+=async(_,_)=>{try{await Native();app.Shutdown(0);}catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}};
            return app.Run();
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
