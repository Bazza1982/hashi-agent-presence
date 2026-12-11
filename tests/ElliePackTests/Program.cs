using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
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
    static readonly string Output=Path.GetFullPath("tmp/verification_20261026/ellie_pack");
    static readonly string[] RandomIds={"coffee","reading","stretch","window","hair","notes","thinking","greet"};
    static AgentContext Context=null!;
    static EventScheduler Scheduler=null!;
    static void Check(bool ok,string why){count++;if(!ok)throw new Exception(why);}
    static IEnumerable<ToolStripMenuItem> Walk(ToolStripItemCollection items)
    {
        foreach(var i in items.OfType<ToolStripMenuItem>())
        {yield return i;foreach(var c in Walk(i.DropDownItems))yield return c;}
    }
    static void Managed(bool installed)
    {
        var loader=new PackLoader();
        if(!installed)
        {
            ((List<PackInfo>)typeof(PackLoader).GetField("_packs",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(loader)!).Clear();
            typeof(PackLoader).GetMethod("Scan",BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(loader,new object?[]{Path.Combine(Output,"prepared"),false});
            typeof(PackLoader).GetMethod("ValidateExtends",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(loader,null);
        }
        Context=AgentContext.Resolve(loader,"ellie");
        Check(Context.Pack.Valid&&Context.IsSimple&&Context.IsImageSequence,"Standalone native Ellie loads");
        Check(Context.Pack.Manifest!.Version=="1.0.0"&&Context.Location=="TOKYO_STUDY","Own identity and revision");
        Check(Context.AllowedRoots.SequenceEqual(new[]{Context.IdentityRoot}),"Own visuals only");
        var frames=Context.Frames!;
        Check(frames.Warnings.Count==0&&frames.Width==1672&&frames.Height==941,"All declared PNG sets decode");
        Check(frames.Scene.DurationMs==24460&&frames.Scene.Frames.Count==44,"Retimed breathing/gaze idle resolves");
        Check(frames.Scene.AudioPath!=null&&frames.Speech?.Id=="reply_speech"&&frames.Speech.AudioPath==null,"Independent ambience and real-audio speech loop");
        Check(Context.BootGreetingSimple=="greet","Startup selects the supplied wave");
        Check(!Directory.GetFiles(Context.IdentityRoot,"*.mp4",SearchOption.AllDirectories).Any(),"Native pack uses no video placeholders");
        Scheduler=new EventScheduler();Scheduler.LoadManifests(Context.EventManifestPaths,frames);Scheduler.SetPhase("simple");
        Check(Scheduler.LoadError==null&&Scheduler.Definitions.Count==12,"Eight periodic and four conditional events");
        Check(Scheduler.Definitions.Where(e=>e.Kind=="periodic").Select(e=>e.Id).Order().SequenceEqual(RandomIds.Order()),"Only eight authored random action groups");
        var sceneFiles=frames.Scene.Frames.Select(f=>f.Path).ToHashSet();
        foreach(var e in Scheduler.Definitions)
        {
            var clip=e.Clips.Single();var s=clip.ImageSequence!;
            Check(s.Exists&&s.Frames.All(f=>f.Path.StartsWith(Context.IdentityRoot,StringComparison.OrdinalIgnoreCase)),"Own existing event frames: "+e.Id);
            Check(sceneFiles.Union(s.Frames.Select(f=>f.Path)).Count()*1672L*941*4<=FramePresentation.MaxDecodedBytes,"Combined preloads fit cache: "+e.Id);
            if(e.Kind=="periodic")
            {
                Check(!clip.Loop&&!clip.EndHold&&s.Frames.First().Path==frames.Anchor&&s.Frames.Last().Path==frames.Anchor,"Finite entry/return: "+e.Id);
                Check(e.MinIntervalSeconds==e.CooldownSeconds&&e.CooldownSeconds>=150,"Authored cooldown is not overridden by the legacy 600s default");
            }
        }
        var phone=Scheduler.Find("phone_listen")!;var returning=Scheduler.Find("phone_return")!;
        Check(phone.Condition=="call.video_incoming"&&phone.Clips.Single().EndHold,"Phone owns a true hold");
        Check(returning.Condition=="call.hold_released"&&!returning.Clips.Single().EndHold,"Hangup has a finite return");
        Check(phone.Clips[0].ImageSequence!.Frames.Last().Path==returning.Clips[0].ImageSequence!.Frames.First().Path,"No anchor flash between held listen and return");
        int due=0;var conditions=new List<string>();
        Scheduler.EventDue+=(e,c)=>{due++;if(e.Kind=="conditional")conditions.Add(e.Condition);else Check(RandomIds.Contains(e.Id),"Periodic draw stays in the authored pool");};
        Scheduler.SetFrequency(1);Scheduler.IsBusy=()=>true;Scheduler.Tick(DateTime.Now.AddMinutes(2));
        Check(due==0&&!Scheduler.Trigger("device.text_submitted")&&!Scheduler.Trigger("device.ptt_started"),"Busy calls/voice exclude random and input gestures");
        Scheduler.IsBusy=()=>false;Scheduler.Tick(DateTime.Now.AddMinutes(3));Check(due==1,"Existing random opportunity selects a real action");
        Check(Scheduler.Trigger("device.text_submitted")&&Scheduler.Trigger("device.ptt_started"),"Real device conditions are mapped");
        Check(conditions.SequenceEqual(new[]{"device.text_submitted","device.ptt_started"}),"No placeholder or incoming-message fiction");
        var menus=new List<object>();
        foreach(var lang in new[]{"zh","en","ja"})
        {
            Loc.Initialize(lang);var name=lang=="zh"?"艾莉":lang=="ja"?"エリー":"Ellie";
            Check(Context.DisplayName==name,"Card identity: "+lang);
            using var tray=new TrayIcon();var commands=new List<string>();tray.Command+=commands.Add;
            tray.Build(new TrayState{SimpleMode=true,CurrentPhase="simple",
                Events=Scheduler.Definitions.Select(e=>new TrayEventItem{Id=e.Id,Label=e.DisplayLabel(),Kind=e.Kind,Phase=e.Phase,Condition=e.Condition}).ToList()});
            var menu=(ContextMenuStrip)typeof(TrayIcon).GetField("_menu",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(tray)!;
            var items=Walk(menu.Items).ToList();
            foreach(var id in RandomIds.Concat(new[]{"text_feedback","ptt_feedback"}))
            {
                var item=items.Single(i=>(string?)i.Tag=="event:"+id);
                var expectedLabel=id=="text_feedback"?Loc.T("menu.preview.feedback.text"):
                    id=="ptt_feedback"?Loc.T("menu.preview.feedback.record"):Scheduler.Find(id)!.DisplayLabel();
                Check(item.Text==expectedLabel,"Localized menu: "+lang+"/"+id);
                item.PerformClick();Check(commands.Last()=="event:"+id,"Native preview command: "+id);
            }
            Check(!items.Any(i=>((string?)i.Tag)?.StartsWith("preview-call:")==true),"No unsupported image video-call menu");
            menus.Add(new{language=lang,name,actions=items.Where(i=>((string?)i.Tag)?.StartsWith("event:")==true).Select(i=>new{i.Text,i.Tag}).ToList()});
        }
        var old=new PackLoader();
        foreach(var id in new[]{"hashiko","kasumi","lily","sunny","pudding","apty","kai"})
            Check(old.Find(id)?.Valid==true,"Existing role still valid: "+id);
        File.WriteAllText(Path.Combine(Output,"managed_tests.json"),JsonSerializer.Serialize(new{passed=true,assertions=count,menus},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("Ellie parser, ownership, scheduler and menus: "+count+" checks passed.");
    }
    record Trace(string Case,string Type,string Detail,double Ms);
    static async Task<JsonElement> Script(WebView2 view,string js)
    {
        var raw=await view.CoreWebView2.ExecuteScriptAsync(js);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }
    static Task<JsonElement> State(WebView2 view)=>Script(view,"hashiko.imageState()");
    static async Task Wait(Func<Task<bool>> test,string why,double seconds=25)
    {
        var w=Stopwatch.StartNew();
        while(w.Elapsed.TotalSeconds<seconds){if(await test())return;await Task.Delay(40);}
        throw new Exception(why);
    }
    static async Task Capture(WebView2 view,string name)
    {
        await using var f=File.Create(Path.Combine(Output,name+".png"));
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
    }
    static void Wave(string path,double seconds)
    {
        const int sr=44100;int samples=(int)(seconds*sr);
        using var w=new BinaryWriter(File.Create(path));
        void Tag(string v)=>w.Write(Encoding.ASCII.GetBytes(v));
        Tag("RIFF");w.Write(36+samples*2);Tag("WAVE");Tag("fmt ");w.Write(16);
        w.Write((short)1);w.Write((short)1);w.Write(sr);w.Write(sr*2);w.Write((short)2);w.Write((short)16);
        Tag("data");w.Write(samples*2);
        for(int i=0;i<samples;i++)w.Write((short)(180*Math.Sin(2*Math.PI*220*i/sr)*Math.Min(1,Math.Min(i/(sr*.02),(samples-i)/(sr*.02)))));
    }
    static async Task Native()
    {
        Loc.Initialize("zh");var frames=Context.Frames!;
        var engine=new PlaybackEngine("ellie-native-assets");
        typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(engine,Path.Combine(Output,"isolated-ellie-webview"));
        var view=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(engine)!;
        var traces=new List<Trace>();var failures=new List<string>();var ended=new List<string>();var held=new List<string>();
        var voiceEnds=new List<(string Token,string Reason)>();var current="startup";var clock=Stopwatch.StartNew();bool handover=false,passed=false;
        var samples=new List<object>();var results=new List<object>();
        view.CoreWebView2InitializationCompleted+=(_,e)=>{
            if(!e.IsSuccess)return;
            view.CoreWebView2.WebMessageReceived+=(_,ev)=>{
                string raw;try{raw=ev.TryGetWebMessageAsString();}catch{raw=ev.WebMessageAsJson;}
                using var d=JsonDocument.Parse(raw);var j=d.RootElement;var type=j.GetProperty("type").GetString()??"";
                if(type is "imagesequence" or "imageaudio" or "imageerror" or "boot" or "bootgreeting" or "voiceended")
                {
                    var detail=j.GetProperty("detail").GetString()??"";
                    traces.Add(new(current,type,detail,clock.Elapsed.TotalMilliseconds));
                    if(type=="boot"&&detail.StartsWith("handover done"))handover=true;
                    if(type=="imageerror")failures.Add(detail);
                }
            };
        };
        engine.EventClipEnded+=ended.Add;engine.EventHoldStarted+=held.Add;
        engine.EventClipFailed+=(token,why)=>failures.Add(token+":"+why);
        engine.SpeakEnded+=(token,why)=>voiceEnds.Add((token,why));engine.SpeakFailed+=(token,why)=>failures.Add(token+":"+why);
        void Configure(AgentContext ctx,bool reload,bool greeting)
        {
            if(reload)engine.StopAll();handover=false;
            engine.SetAllowedRoots(ctx.AllowedRoots.Append(Output));
            var scenes=new PackSceneSource(ctx);engine.SetSceneClips(scenes);engine.SetBootMasters(scenes);
            engine.SetBootGreetings(greeting?Scheduler.Find("greet")!.Clips.Single():null,null);
            engine.SetAgentIdentity(ctx.DisplayName,"Ellie image pack verification",ctx.Location);
            if(reload)engine.ReloadForPack();
            engine.PlayPhase(Phase.Simple);
        }
        async Task Boot()=>await Wait(()=>Task.FromResult(engine.Ready&&handover&&!engine.BootGreetingActive),"Native handover/greeting did not finish");
        Clip Action(string id)=>new(id,ClipKind.Event,frames.ManifestPath,Loop:false){ImageSequence=frames.Sequences[id],HoldOnEnd=frames.Sequences[id].Playback=="hold",DuckBase=false};
        var window=new Window{Title="Ellie native image pack verification",Width=1100,Height=660,
            Left=180,Top=100,WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false,Content=engine.Host};
        try
        {
            Configure(Context,false,true);window.Show();engine.OnHostLoaded();engine.SetVolume(0);await Boot();
            Check(traces.Count(t=>t.Case=="startup"&&t.Type=="bootgreeting"&&t.Detail.StartsWith("started"))==1,"The actual authored wave is first, once");
            Check((await State(view)).GetProperty("base").GetProperty("ready").GetBoolean(),"Own idle ready after greeting");
            var idle=Stopwatch.StartNew();bool captured=false;
            while(idle.Elapsed.TotalMilliseconds<frames.Scene.DurationMs*2+1000)
            {
                var s=await State(view);
                Check(s.GetProperty("cache_bytes").GetInt64()==8L*1672*941*4,"Eight idle images remain bounded with no cache growth");
                samples.Add(new{ms=idle.Elapsed.TotalMilliseconds,state=s});
                if(!captured&&s.GetProperty("base").GetProperty("index").GetInt32()==3){await Capture(view,"Ellie_native_idle_inhale");captured=true;}
                await Task.Delay(400);
            }
            var presented=traces.Where(t=>t.Type=="imagesequence"&&t.Case=="startup")
                .Select(t=>JsonDocument.Parse(t.Detail).RootElement.Clone()).Where(j=>j.GetProperty("status").GetString()=="frame").ToList();
            Check(Enumerable.Range(0,44).All(i=>presented.Any(j=>j.GetProperty("frame").GetInt32()==i)),"Every breathing, blink and gaze slot displayed");
            Check(presented.Max(j=>j.GetProperty("cycle").GetInt32())>=2,"Two native idle loops completed");
            Check(traces.Count(t=>t.Case=="startup"&&t.Type=="imageaudio"&&t.Detail=="ambient started")==1,"Ambience is not restarted by frame changes");
            foreach(int round in new[]{0,1})
            foreach(string id in RandomIds.Concat(round==0?new[]{"text_feedback","ptt_feedback"}:Array.Empty<string>()))
            {
                current=id+"-"+round;var token="ellie-"+current;var s=frames.Sequences[id];var w=Stopwatch.StartNew();
                Check(engine.PlayEvent(Action(id),token),"Native one-shot accepted: "+current);
                await Task.Delay(Math.Min(2000,s.DurationMs/2));
                if(round==0)await Capture(view,"Ellie_native_"+id);
                Check((await State(view)).GetProperty("cache_bytes").GetInt64()<=FramePresentation.MaxDecodedBytes,"Scene and action share the cache budget");
                await Wait(()=>Task.FromResult(ended.Contains(token)),"Action did not complete: "+current,12);
                Check(ended.Count(t=>t==token)==1&&!engine.IsEventPlaying&&!engine.IsHolding,"One completion with idle restoration: "+current);
                Check(w.Elapsed.TotalMilliseconds>=s.DurationMs-150,"Action was not cut short: "+current);
                results.Add(new{id,round,elapsed_ms=w.Elapsed.TotalMilliseconds});
            }
            current="phone-hold";engine.PauseBase(true);
            Check(engine.PlayEvent(Action("phone_listen"),"ellie-phone"),"Native phone listen accepted");
            await Wait(()=>Task.FromResult(engine.IsHolding),"Phone did not reach held listening",6);
            await Task.Delay(700);
            Check(held.Count(t=>t=="ellie-phone")==1&&!ended.Contains("ellie-phone")&&engine.IsHolding,"Phone does not invent a call end");
            await Capture(view,"Ellie_native_phone_hold");
            engine.SetPresentationVisible(false);await Task.Delay(200);engine.SetPresentationVisible(true);await Task.Delay(150);
            Check(engine.IsHolding,"Hidden restore preserves the phone owner");
            engine.ReleaseHold();engine.PlayEvent(Action("phone_return"),"ellie-phone-return");
            await Wait(()=>Task.FromResult(ended.Contains("ellie-phone-return")),"Hangup did not return",5);
            engine.PauseBase(false);Check(!engine.IsHolding&&!engine.IsEventPlaying,"Phone return releases owner");
            current="speech";var audio=Path.Combine(Output,"reply_test.wav");Wave(audio,4.1);
            var voiceTime=Stopwatch.StartNew();Check(engine.BeginAudioOnly(audio,"ellie-voice"),"Visible frame-mode real audio accepted");
            await Wait(async()=>{var s=await State(view);return s.GetProperty("speech").GetProperty("ready").GetBoolean()&&s.GetProperty("voice").GetBoolean();},"Speech images did not start");
            await Task.Delay(600);var talking=await State(view);
            Check(talking.GetProperty("speech").GetProperty("id").GetString()=="reply_speech","Actual supplied speech loop is used");
            Check(talking.GetProperty("audio").GetProperty("ambient_gain").GetDouble()<.12,"Real voice ducks room air");
            await Capture(view,"Ellie_native_speech");
            await Wait(()=>Task.FromResult(voiceEnds.Any(v=>v.Token=="ellie-voice")),"Speech outlived actual audio",7);
            Check(voiceEnds.Single(v=>v.Token=="ellie-voice").Reason=="completed"&&voiceTime.Elapsed.TotalSeconds>3.9,"Audio source owns speech completion");
            await Task.Delay(500);var after=await State(view);
            Check(!after.GetProperty("voice").GetBoolean()&&after.GetProperty("audio").GetProperty("ambient_gain").GetDouble()>.9,"Own idle and ambience restored after audio");
            current="video-switch";Configure(AgentContext.Resolve(new PackLoader(),"sunny"),true,false);await Boot();await Task.Delay(700);
            Check((await State(view)).GetProperty("cache_bytes").GetInt64()==0,"Leaving frame mode releases its images");
            current="image-return";Configure(Context,true,true);await Boot();
            Check(traces.Count(t=>t.Case=="image-return"&&t.Type=="bootgreeting"&&t.Detail.StartsWith("started"))==1,"Hot return also greets exactly once");
            Check(failures.Count==0,"No image/audio decode failures");
            await Capture(view,"Ellie_native_final");passed=true;
            Console.WriteLine("Native Ellie: real greetings, two idle loops, 18 finite actions, held phone/return, speech/ducking and video switch passed.");
        }
        finally
        {
            File.WriteAllText(Path.Combine(Output,"native_tests.json"),JsonSerializer.Serialize(new{passed,assertions=count,
                elapsed_seconds=clock.Elapsed.TotalSeconds,samples,results,traces,failures,
                audio="Actual PCM decoding and source lifetime tested; master volume zero. No physical listening claim."},
                new JsonSerializerOptions{WriteIndented=true}));
            engine.StopAll();engine.Dispose();window.Close();
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Managed(args.Contains("--installed"));if(!args.Contains("--native"))return 0;
            var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Startup+=async(_,_)=>{try{await Native();app.Shutdown(0);}catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}};
            return app.Run();
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
