using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

static partial class Program
{
    static int checks;
    static readonly List<string> passed = new();
    static readonly List<object> observations = new();
    static readonly List<object> traces = new();
    static void Check(bool value, string name)
    {
        if (!value) throw new Exception(name);
        checks++; passed.Add(name); Console.WriteLine("PASS " + name);
    }
    static async Task Wait(Func<Task<bool>> predicate, string why, double seconds = 25)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (await predicate()) return;
            await Task.Delay(35);
        }
        throw new Exception("Timeout: " + why);
    }
    static async Task<JsonElement> Eval(WebView2 view, string expression) =>
        JsonDocument.Parse(await view.CoreWebView2.ExecuteScriptAsync(expression)).RootElement.Clone();
    static Task<JsonElement> State(WebView2 view) => Eval(view, """
      (() => {
        const s=hashiko.liveSurface.state(),b=[...document.querySelectorAll('video.base')]
          .find(v=>v.style.display==='block');
        return {...s,base:b?{time:b.currentTime,frames:b.getVideoPlaybackQuality().totalVideoFrames,
          paused:b.paused,width:b.videoWidth,height:b.videoHeight,
          rect:{x:b.getBoundingClientRect().x,y:b.getBoundingClientRect().y,
            width:b.getBoundingClientRect().width,height:b.getBoundingClientRect().height}}:null,
          viewport:{width:innerWidth,height:innerHeight,dpr:devicePixelRatio}};
      })()
      """);
    static bool Visible(JsonElement s) => s.GetProperty("visible").GetBoolean();
    static double Time(JsonElement s) => s.GetProperty("time").GetDouble();
    static async Task Capture(WebView2 view, string path)
    {
        await using var file = File.Create(path);
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
    }
    static async Task Recording(WebView2 view, string folder, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        var clock = Stopwatch.StartNew(); var frames = new List<object>(); int i=0;
        while (!token.IsCancellationRequested)
        {
            var name = $"frame_{i++:D5}.png"; var start = clock.Elapsed.TotalSeconds;
            await Capture(view, Path.Combine(folder,name));
            frames.Add(new { file=name, seconds=start });
            await Task.Delay(100);
        }
        File.WriteAllText(Path.Combine(folder,"frames.json"),JsonSerializer.Serialize(frames));
    }
    static async Task VerifyMapping(WebView2 view, LiveSurfaceCalibration def, string viewport)
    {
        var native = await Eval(view, """
          (() => { const p=document.getElementById('live-surface-plane');
           return [[0,0],[parseFloat(p.style.width),0],
             [parseFloat(p.style.width),parseFloat(p.style.height)],[0,parseFloat(p.style.height)]]
             .map(a=>{const n=document.createElement('i');
               n.style.cssText='position:absolute;width:0;height:0;left:'+a[0]+'px;top:'+a[1]+'px';
               p.appendChild(n);const q=n.getBoundingClientRect();n.remove();return [q.x,q.y];}); })()
          """);
        var s=await State(view);var b=s.GetProperty("base").GetProperty("rect");
        var w=b.GetProperty("width").GetDouble();var h=b.GetProperty("height").GetDouble();
        var scale=Math.Max(w/def.SourceWidth,h/def.SourceHeight);
        var ox=b.GetProperty("x").GetDouble()+(w-def.SourceWidth*scale)*(viewport=="half"?1:.5);
        var oy=b.GetProperty("y").GetDouble()+(h-def.SourceHeight*scale)*.5;
        double error=0;
        for(int i=0;i<4;i++)
        {
            error=Math.Max(error,Math.Abs(native[i][0].GetDouble()-(ox+def.Corners[i][0]*def.SourceWidth*scale)));
            error=Math.Max(error,Math.Abs(native[i][1].GetDouble()-(oy+def.Corners[i][1]*def.SourceHeight*scale)));
        }
        observations.Add(new { type="mapping", viewport, error, state=s, transformed=native });
        // CSS matrices and layout coordinates are quantized in Chromium.
        // Require less than one tenth of a CSS pixel at every actual rendered corner.
        Check(error < .1, "Native transformed corners match source crop within 0.1px: " + viewport);
    }
    static void DefinitionChecks(string root, string scene)
    {
        var path=Path.Combine(root,"live-surface.json");
        var original=JsonNode.Parse(File.ReadAllText(path))!;
        void Reject(Action<JsonNode> edit,string reason)
        {
            var n=original.DeepClone();edit(n);
            var d=JsonSerializer.Deserialize<LiveSurfaceDefinition>(n.ToJsonString(),
                new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
            bool rejected=false;
            try{d.Validate(root,scene);}catch(InvalidDataException){rejected=true;}
            Check(rejected,reason);
        }
        Reject(n=>n["sceneSha256"]=new string('0',64),"Reject stale scene calibration");
        Reject(n=>n["scene"]="../sunny/scenes/simple.mp4","Reject scene outside identity pack");
        Reject(n=>n["corners"]![0]![0]=1.1,"Reject out-of-frame corners");
        Reject(n=>n["corners"]![1]=n["corners"]![3]!.DeepClone(),"Reject degenerate plane");
        Reject(n=>n["corners"]![2]=new JsonArray(.2,.12),"Reject folded plane");
        Reject(n=>n["card"]=null,"Reject null initial card");
        Reject(n=>n["contentHeight"]=0,"Reject invalid content dimensions");
    }
    static async Task Native(string work)
    {
        Directory.CreateDirectory(work); var output=Path.Combine(work,"native");
        Directory.CreateDirectory(output);
        Loc.Initialize("zh");
        var ctx=AgentContext.Resolve(new PackLoader(PackLoader.FindPacksRoot(),null),"lily");
        var source=new PackSceneSource(ctx);
        var def=source.LiveSurface!;
        Check(def!=null,"Lily calibration loads against exact installed background");
        DefinitionChecks(ctx.IdentityRoot,ctx.SceneSimple!);
        var engine=new PlaybackEngine("live-surface-native-prototype");
        typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(engine,Path.Combine(output,"isolated-webview"));
        var view=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.NonPublic|BindingFlags.Instance)!
            .GetValue(engine)!;
        var errors=new List<string>(); var ended=new List<string>();var callStages=new List<string>();
        view.CoreWebView2InitializationCompleted+=(_,e)=>{
            if(!e.IsSuccess)return;
            view.CoreWebView2.WebMessageReceived+=(_,m)=>{
                var j=JsonDocument.Parse(m.TryGetWebMessageAsString()).RootElement;
                var type=j.GetProperty("type").GetString()!;
                if(type=="livesurface"){
                    var raw=j.GetProperty("detail").GetString()!;
                    traces.Add(JsonDocument.Parse(raw).RootElement.Clone());
                    if(raw.Contains("\"failed\""))errors.Add(raw);
                }
                if(type=="callvideo"){
                    var d=JsonDocument.Parse(j.GetProperty("detail").GetString()!).RootElement;
                    if(d.TryGetProperty("stage",out var stage))callStages.Add(stage.GetString()!);
                }
            };
        };
        engine.EventClipEnded+=ended.Add;
        engine.EventClipFailed+=(a,b)=>errors.Add(a+":"+b);
        engine.SpeakFailed+=(a,b)=>errors.Add(a+":"+b);
        var win=new Window{Width=1280,Height=720,Left=80,Top=50,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            ShowInTaskbar=false,ShowActivated=false,Title="Lily television native prototype",Content=engine.Host};
        bool success=false; string? failure=null;
        CancellationTokenSource? recorder=null;Task? recording=null;
        try
        {
            engine.SetAllowedRoots(ctx.AllowedRoots.Append(work));
            engine.SetSceneClips(source);engine.SetBootMasters(source);engine.SetBootGreetings(null,null);
            engine.SetVolume(0);engine.PlayPhase(Phase.Simple);
            win.Loaded+=(_,_)=>engine.OnHostLoaded();win.Show();
            await Wait(()=>Task.FromResult(engine.Ready),"Renderer ready");
            await Wait(async()=>Visible(await State(view)),"Live surface after normal boot",40);
            Check(Visible(await State(view)),"Opt-in television appears after actual boot");
            await WidgetChecks(engine,view,def!,ctx.IdentityRoot,output);
            if(glassOnly)await GlassChecks(engine,view,def!,win,work,output);
            if(widgetOnly||glassOnly){success=true;return;}
            engine.SetLiveSurfaceCard("今天学一点新知识","把复杂的问题，一步一步讲清楚。","准备就绪");
            await Wait(async()=>{var s=await State(view);return Visible(s)&&s.GetProperty("kind").GetString()=="card";},"Legacy card mode visible");
            await VerifyMapping(view,def!,"full");
            await Capture(view,Path.Combine(output,"01_clock_card.png"));
            var before=await State(view);
            Check(engine.SetLiveSurfaceCard("二次函数","y = ax² + bx + c","本地演示"),"Update card through engine without navigation");
            await Wait(async()=>(await State(view)).GetProperty("title").GetString()=="二次函数","Card update rendered");
            await Task.Delay(1150);var after=await State(view);
            Check(after.GetProperty("base").GetProperty("frames").GetInt32() >
                before.GetProperty("base").GetProperty("frames").GetInt32(),"Background continues while card updates");
            Check(after.GetProperty("clock").GetString()!=before.GetProperty("clock").GetString(),"Clock advances independently");
            engine.SetLiveSurfaceCard("<img src=x onerror=alert(1)>","文字作为数据显示","本地演示");
            await Wait(async()=>(await State(view)).GetProperty("title").GetString()!.StartsWith("<img"),"Literal text rendered");
            Check((await Eval(view,"document.getElementById('live-surface-title').querySelectorAll('img').length")).GetInt32()==0,
                "Card text does not create HTML");
            engine.SetLiveSurfaceCard("今天学一点新知识","把复杂的问题，一步一步讲清楚。","准备就绪");
            await Task.Delay(200);

            win.Width=640;win.Height=720;engine.SetViewport("half");
            await Task.Delay(450);await VerifyMapping(view,def!,"half");
            await Capture(view,Path.Combine(output,"02_half_crop.png"));
            win.Width=1440;win.Height=720;engine.SetViewport("full");
            await Task.Delay(450);await VerifyMapping(view,def!,"full");
            await Capture(view,Path.Combine(output,"03_wide_crop.png"));
            win.Width=1280;win.Height=720;await Task.Delay(400);
            await VerifyMapping(view,def!,"full");

            Check(engine.SetLiveSurfaceMedia(Path.Combine(work,"lesson.png"),false),"Local lesson image accepted");
            await Wait(async()=>(await Eval(view,"document.getElementById('live-surface-image').naturalWidth")).GetInt32()>0,
                "Image actually decoded");
            Check(Visible(await State(view)),"Lesson image visible in calibrated plane");
            await Capture(view,Path.Combine(output,"04_lesson_image.png"));
            bool denied=false;
            try{engine.SetLiveSurfaceMedia(Path.Combine(work,"..","outside.mp4"),true);}catch(ArgumentException){denied=true;}
            Check(denied,"Unsupported media outside allowed roots rejected");

            Check(engine.SetLiveSurfaceMedia(Path.Combine(work,"surface_demo.mp4"),true,true),"Local mathematical video accepted");
            await Wait(async()=>{var s=await State(view);return Visible(s)&&!s.GetProperty("paused").GetBoolean()&&
                s.GetProperty("frames").GetInt32()>10;},"Media playback actually advances");
            var mediaBefore=await State(view);await Task.Delay(550);var mediaAfter=await State(view);
            Check(Time(mediaAfter)>Time(mediaBefore)+.35,"Native television media timeline advances");
            Check(mediaAfter.GetProperty("audioRouted").GetBoolean(),"Television audio uses existing master output chain");
            await Capture(view,Path.Combine(output,"05_mathematical_video.png"));
            recorder=new CancellationTokenSource();
            recording=Recording(view,Path.Combine(output,"recording"),recorder.Token);
            await Task.Delay(650);
            var eventPath=Path.Combine(ctx.IdentityRoot,"events","lily_smile.mp4");
            Check(engine.PlayEvent(new Clip("smile",ClipKind.Event,eventPath,Loop:false),"surface-event"),
                "Existing real event enters through normal playback engine");
            await Wait(async()=>{var s=await State(view);return !Visible(s)&&s.GetProperty("reason").GetString()=="event";},
                "Event suspends surface");
            var suspended=await State(view);await Task.Delay(850);var held=await State(view);
            Check(held.GetProperty("paused").GetBoolean()&&Math.Abs(Time(held)-Time(suspended))<.055,
                "Hidden media is paused and retains exact playback position");
            Check(held.GetProperty("base").GetProperty("frames").GetInt32() >
                suspended.GetProperty("base").GetProperty("frames").GetInt32(),"Background remains independent during event");
            observations.Add(new{type="event-suspension",suspended,held});
            await Capture(view,Path.Combine(output,"06_event_surface_hidden.png"));
            await Wait(()=>Task.FromResult(ended.Contains("surface-event")),"Real event naturally completes",25);
            await Wait(async()=>Visible(await State(view)),"Surface returns after event");
            var restored=await State(view);
            Check(Time(restored)>=Time(held)-.03&&Time(restored)<Time(held)+.45,"Surface resumes from preserved position");
            await Task.Delay(550);var resumed=await State(view);
            Check(Time(resumed)>Time(restored)+.35,"Returned video continues advancing");
            observations.Add(new{type="event-restoration",restored,resumed});
            await Capture(view,Path.Combine(output,"07_event_resumed.png"));
            recorder.Cancel();await recording;recording=null;recorder=null;

            engine.SetPresentationVisible(false);
            await Wait(async()=>(await State(view)).GetProperty("reason").GetString()=="hidden","Whole presence hidden");
            var hidden=await State(view);await Task.Delay(500);var stillHidden=await State(view);
            Check(stillHidden.GetProperty("paused").GetBoolean()&&Math.Abs(Time(stillHidden)-Time(hidden))<.055,
                "Companion visibility also pauses television media");
            engine.SetLiveSurfaceCard("回来后看最新信息","卡片内容在隐藏期间更新。","本地演示");
            await Task.Delay(1150);engine.SetPresentationVisible(true);
            await Wait(async()=>Visible(await State(view)),"Whole presence restored");
            var fresh=await State(view);
            Check(fresh.GetProperty("title").GetString()=="回来后看最新信息","Hidden card update appears on return");
            var clockText=fresh.GetProperty("clock").GetString();
            Check(clockText==DateTime.Now.ToString("HH:mm:ss")||clockText==DateTime.Now.AddSeconds(-1).ToString("HH:mm:ss"),
                "Restored clock uses latest wall time");

            engine.PauseBase(true);
            await Wait(async()=>(await State(view)).GetProperty("reason").GetString()=="paused","Pause gates surface");
            Check(!Visible(await State(view)),"Paused presence has no moving surface");
            engine.PauseBase(false);await Wait(async()=>Visible(await State(view)),"Unpause returns surface");
            engine.SetLiveSurfaceEnabled(false);
            await Wait(async()=>(await State(view)).GetProperty("reason").GetString()=="disabled","Manual surface hide");
            Check(!Visible(await State(view)),"Surface can be independently hidden");
            engine.SetLiveSurfaceEnabled(true);await Wait(async()=>Visible(await State(view)),"Independent show");

            engine.SetLiveSurfaceMedia(Path.Combine(work,"surface_demo.mp4"),true,true);
            engine.SetLiveSurfaceCard("切换测试","快速替换内容","本地演示");
            engine.SetLiveSurfaceMedia(Path.Combine(work,"surface_demo.mp4"),true,true);
            await Wait(async()=>{var s=await State(view);return Visible(s)&&Time(s)>.35&&!s.GetProperty("paused").GetBoolean();},
                "Rapid content replacement leaves current media playing");
            Check((await State(view)).GetProperty("error").GetString()=="","Stale content callbacks do not stop replacement media");

            var speech=ctx.SpeakForPhase("simple")!.Value;
            Check(engine.BeginSpeakPreview(speech.Intro,speech.Loop,speech.Outro,5,"surface-speech"),"Existing speech preview starts");
            await Wait(async()=>(await State(view)).GetProperty("reason").GetString()=="speech","Speech scene gates surface");
            Check(!Visible(await State(view)),"Speech camera does not show stale television overlay");
            var speechPause=await State(view);await Task.Delay(450);var speechHeld=await State(view);
            Check(speechHeld.GetProperty("paused").GetBoolean()&&Math.Abs(Time(speechHeld)-Time(speechPause))<.055,
                "Speech scene pauses actual media timeline");
            observations.Add(new{type="speech-suspension",speechPause,speechHeld});
            engine.StopSpeak();await Wait(async()=>Visible(await State(view)),"Speech returns");

            var call=CallVideoAssets.Load(ctx.IdentityRoot,"simple");
            engine.BeginCallVideo("surface-call",call.Enter,call.Idle,call.Exit);
            await Wait(async()=>(await State(view)).GetProperty("reason").GetString()=="call","Call scene gates surface");
            await Wait(()=>Task.FromResult(callStages.Contains("idle")),"Real call reaches idle",25);
            Check(!Visible(await State(view)),"Call camera does not show stale television overlay");
            var callPause=await State(view);await Task.Delay(450);var callHeld=await State(view);
            Check(callHeld.GetProperty("paused").GetBoolean()&&Math.Abs(Time(callHeld)-Time(callPause))<.055,
                "Call scene pauses actual media timeline");
            observations.Add(new{type="call-suspension",callPause,callHeld});
            await Capture(view,Path.Combine(output,"08_call_surface_hidden.png"));
            engine.EndCallVideo("surface-call");await Wait(async()=>Visible(await State(view)),"Call exit restores surface",25);
            Check(callStages.Contains("exiting"),"Call exit passed through existing transition");

            var other=AgentContext.Resolve(new PackLoader(PackLoader.FindPacksRoot(),null),"apty");
            engine.SetAllowedRoots(other.AllowedRoots.Append(work));
            engine.SetSceneClips(new PackSceneSource(other));engine.PlayPhase(Phase.Simple);
            await Wait(async()=>!(await State(view)).GetProperty("configured").GetBoolean(),"Other pack clears calibration");
            Check(!Visible(await State(view)),"Uncalibrated identity never inherits Lily plane");
            engine.SetAllowedRoots(ctx.AllowedRoots.Append(work));
            engine.SetSceneClips(source);engine.PlayPhase(Phase.Simple);
            await Wait(async()=>Visible(await State(view)),"Lily calibration returns");
            Check((await State(view)).GetProperty("kind").GetString()=="widget","Pack switch restores its own calendar widget");

            engine.SetLiveSurfaceCard("今天学一点新知识","把复杂的问题，一步一步讲清楚。","准备就绪");
            var previousDocument=(await Eval(view,"performance.timeOrigin")).GetDouble();
            engine.ReloadForPack();
            await Wait(async()=>{try{return (await Eval(view,"performance.timeOrigin")).GetDouble()!=previousDocument;}catch{return false;}},
                "Actual renderer navigation occurs",15);
            Check((await Eval(view,"performance.timeOrigin")).GetDouble()!=previousDocument,"Pack reload creates a new player document");
            await Wait(async()=>{try{return engine.Ready&&Visible(await State(view));}catch{return false;}},
                "Renderer reload restores configured surface",40);
            await Task.Delay(450);
            Check(Visible(await State(view)),"Surface configuration survives normal renderer reload");
            Check(errors.Count==0,"No renderer or live surface failures");
            engine.SetLiveSurfaceWidget();
            await Wait(async()=>{var s=await State(view);return Visible(s)&&s.GetProperty("widget").GetProperty("status").GetString()=="ready";},
                "Default widget restored after regression cases");
            await Capture(view,Path.Combine(output,"09_final_restored.png"));
            observations.Add(new{type="final",state=await State(view)});
            success=true;
        }
        catch(Exception e)
        {
            failure=e.ToString();
            if(engine.Ready)await Capture(view,Path.Combine(output,"failure.png"));
            throw;
        }
        finally
        {
            if(recorder!=null)recorder.Cancel();
            if(recording!=null)await recording;
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(
                new{passed=success,checks,assertions=passed,observations,traces,errors,failure,
                    physical_audio_acceptance=false,isolated_native_webview=true},
                new JsonSerializerOptions{WriteIndented=true}));
            engine.StopAll();engine.Dispose();win.Close();
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        var work=Path.GetFullPath(args.Length>0?args[0]:"tmp/verification_20261027/live_surface");
        widgetOnly=args.Skip(1).Contains("--widget-only");
        glassOnly=args.Skip(1).Contains("--glass-only");
        windowOnly=args.Skip(1).Contains("--window-only");
        languageOnly=args.Skip(1).Contains("--language-only");
        genericOnly=args.Skip(1).Contains("--generic-only");
        genericDragOnly=args.Skip(1).Contains("--generic-drag-only");
        genericLayerOnly=args.Skip(1).Contains("--generic-layer-only");
        pipOnly=args.Skip(1).Contains("--pip-only");
        resourcesOnly=args.Skip(1).Contains("--resources-only");
        locationOnly=args.Skip(1).Contains("--location-only");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async(_,_)=>{
            try{if(genericLayerOnly)await GenericLayerNative(work);else if(genericDragOnly)await GenericDragNative(work);else if(genericOnly)await GenericNative(work);else if(resourcesOnly)await ResourcesNative(work);else if(locationOnly)await LocationNative(work);else if(pipOnly)await PipNative(work);else if(languageOnly)await LanguageNative(work);else if(windowOnly)await WindowNative(work);else await Native(work);app.Shutdown(0);}
            catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        return app.Run();
    }
}
