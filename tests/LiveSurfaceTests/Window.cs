using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Wpf;

static partial class Program
{
    static bool windowOnly;
    static bool Theme(JsonElement s,string theme)=>Visible(s)&&s.GetProperty("theme").GetString()==theme;
    static JsonElement Weather(JsonElement s)=>s.GetProperty("widget").Clone();
    static bool SameWeather(JsonElement a,JsonElement b)=>
        new[]{"city","timeZone","temperature","condition","observation","receivedAt"}
            .All(k=>a.GetProperty(k).ToString()==b.GetProperty(k).ToString());

    static void WindowDefinitions(AgentContext ctx)
    {
        var original=JsonNode.Parse(File.ReadAllText(Path.Combine(ctx.IdentityRoot,"live-surface.json")))!;
        void Reject(Action<JsonNode> mutate,string label)
        {
            var copy=original.DeepClone();mutate(copy);
            var def=JsonSerializer.Deserialize<LiveSurfaceDefinition>(copy.ToJsonString(),
                new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
            var rejected=false;
            try{def.ValidateForScenes(ctx.IdentityRoot,new[]{ctx.SceneDay!,ctx.SceneNight!});}
            catch(InvalidDataException){rejected=true;}
            Check(rejected,label);
        }
        Reject(n=>n["scenes"]![1]!["sceneSha256"]=new string('0',64),"Reject changed night background calibration");
        Reject(n=>n["scenes"]![1]!["scene"]="../lily/scenes/simple.mp4","Reject a scene outside this identity");
        Reject(n=>n["scenes"]![1]!["scene"]="scenes/sunset.mp4","Reject projection calibration on transitional footage");
        Reject(n=>n["scenes"]![1]=n["scenes"]![0]!.DeepClone(),"Reject duplicate source scene entries");
        Reject(n=>n["scenes"]![0]!["corners"]![0]![0]=1.1,"Reject out-of-frame window corners");
        Reject(n=>n["scenes"]![1]!["theme"]="other","Reject an unknown day/night theme");
        Reject(n=>n["presentation"]="external-css","Reject unknown presentation names");
        Reject(n=>n["scenes"]=null,"Reject null scene collection");
        Reject(n=>n["widget"]!["longitude"]=200,"Reject invalid shared weather configuration");
    }

    static async Task WindowNative(string work)
    {
        var output=Path.Combine(work,"native");Directory.CreateDirectory(output);
        Loc.Initialize("zh");
        var loader=new PackLoader(PackLoader.FindPacksRoot(),null);
        var ctx=AgentContext.Resolve(loader,"hashiko");
        var source=new PackSceneSource(ctx);var def=source.LiveSurface!;
        var lily=AgentContext.Resolve(loader,"lily");var lilySource=new PackSceneSource(lily);
        Check(def!=null&&def.Schema=="ap-live-surface/2"&&def.Scenes.Length==2,
            "Installed full pack loads both window calibrations without manual injection");
        Check(def!.Widget==lilySource.LiveSurface!.Widget,"Television and window use identical configured city and timezone");
        Check(def.Presentation=="window"&&def.Scenes.All(c=>c.Corners.All(p=>p[0]<326.0/1280)),
            "Installed window plane remains entirely inside the left glass pane");
        WindowDefinitions(ctx);
        var engine=new PlaybackEngine("window-native-integration");
        typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(engine,Path.Combine(output,"isolated-webview-"+Guid.NewGuid().ToString("N")));
        var view=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(engine)!;
        var errors=new List<string>();var callStages=new List<string>();var transitions=new List<string>();
        view.CoreWebView2InitializationCompleted+=(_,e)=>{
            if(!e.IsSuccess)return;
            view.CoreWebView2.WebMessageReceived+=(_,m)=>{
                var j=JsonDocument.Parse(m.TryGetWebMessageAsString()).RootElement;
                var type=j.GetProperty("type").GetString();
                if(type=="livesurface"){
                    var d=JsonDocument.Parse(j.GetProperty("detail").GetString()!).RootElement.Clone();
                    traces.Add(d);
                    if(d.GetProperty("event").GetString()=="failed")errors.Add(d.GetRawText());
                }
                if(type=="callvideo"){
                    var d=JsonDocument.Parse(j.GetProperty("detail").GetString()!).RootElement;
                    if(d.TryGetProperty("stage",out var s))callStages.Add(s.GetString()!);
                }
            };
        };
        engine.EventClipFailed+=(a,b)=>errors.Add(a+":"+b);
        engine.SpeakFailed+=(a,b)=>errors.Add(a+":"+b);
        var win=new Window{Width=1280,Height=720,Left=80,Top=50,WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,
            Title="Hashiko window integration verification",Content=engine.Host};
        var success=false;string? failure=null;
        async Task WaitTheme(string theme)=>await Wait(async()=>Theme(await State(view),theme),theme+" auto calibration",40);
        async Task CheckSuspended(string reason,int milliseconds=650)
        {
            await Wait(async()=>{var s=await State(view);return !Visible(s)&&s.GetProperty("reason").GetString()==reason;},reason+" gate");
            var a=Weather(await State(view));await Task.Delay(milliseconds);var b=Weather(await State(view));
            Check(!b.GetProperty("active").GetBoolean()&&a.GetProperty("time").GetString()==b.GetProperty("time").GetString(),
                reason+" hides the widget and stops its clock work");
            Check(a.GetProperty("requests").GetInt32()==b.GetProperty("requests").GetInt32(),
                reason+" starts no new weather request");
        }
        void Activate(AgentContext identity,Phase phase)
        {
            engine.SetAllowedRoots(identity.AllowedRoots.Append(work));
            var scenes=new PackSceneSource(identity);
            engine.SetSceneClips(scenes);engine.SetBootMasters(scenes);engine.PlayPhase(phase);
        }
        try
        {
            engine.SetAllowedRoots(ctx.AllowedRoots.Append(work));engine.SetSceneClips(source);
            engine.SetBootMasters(source);engine.SetBootGreetings(null,null);engine.SetVolume(0);engine.PlayPhase(Phase.Day);
            win.Loaded+=(_,_)=>engine.OnHostLoaded();win.Show();
            await Wait(()=>Task.FromResult(engine.Ready),"renderer ready");
            await WaitTheme("day");
            await Wait(async()=>Weather(await State(view)).GetProperty("status").GetString()=="ready","real weather",30);
            var day=await State(view);var dayWeather=Weather(day);
            Check(dayWeather.GetProperty("requests").GetInt32()>0,"Real shared Open-Meteo request reaches the window");
            Check(dayWeather.GetProperty("lunar").GetString()!.StartsWith("农历"),"Window uses the shared local lunar calendar");
            Check((await Eval(view,"getComputedStyle(document.getElementById('pw-time')).fontWeight")).GetString()=="600",
                "Installed window theme retains the approved semibold clock");
            Check((await Eval(view,"getComputedStyle(document.getElementById('pw-time')).color")).GetString()=="rgb(11, 41, 62)",
                "Day scene automatically selects high contrast dark text");
            await VerifyMapping(view,def.Scenes[0],"full");
            await Capture(view,Path.Combine(output,"window_01_day.png"));
            await Eval(view,"window.originalCalendarWidget=document.getElementById('live-surface-widget')");
            engine.PlayPhase(Phase.Night);await WaitTheme("night");
            var night=await State(view);var nightWeather=Weather(night);
            Check(SameWeather(dayWeather,nightWeather),"Day and night show the same weather observation and data timestamp");
            Check(dayWeather.GetProperty("requests").GetInt32()==nightWeather.GetProperty("requests").GetInt32(),
                "Changing day/night style does not trigger another weather request");
            Check((await Eval(view,"originalCalendarWidget===document.getElementById('live-surface-widget')")).GetBoolean(),
                "Day/night changes reuse the same calendar widget instance");
            Check((await Eval(view,"getComputedStyle(document.getElementById('pw-time')).color")).GetString()=="rgb(229, 251, 255)",
                "Night scene automatically selects clear ice blue text");
            await VerifyMapping(view,def.Scenes[1],"full");
            await Capture(view,Path.Combine(output,"window_02_night.png"));
            observations.Add(new{type="day-night-shared-data",day,night});

            engine.PlayPhase(Phase.Sunset,()=>{transitions.Add("sunset");engine.PlayPhase(Phase.Night);});
            await CheckSuspended("uncalibrated-scene",1100);
            await Capture(view,Path.Combine(output,"window_03_transition_hidden.png"));
            await Wait(()=>Task.FromResult(transitions.Contains("sunset")),"sunset natural completion",35);await WaitTheme("night");
            Check(true,"Natural sunset completion restores the calibrated night window");
            engine.PlayPhase(Phase.Sunrise,()=>{transitions.Add("sunrise");engine.PlayPhase(Phase.Day);});
            await CheckSuspended("uncalibrated-scene",1100);
            await Wait(()=>Task.FromResult(transitions.Contains("sunrise")),"sunrise natural completion",35);await WaitTheme("day");
            Check(true,"Natural sunrise completion restores the calibrated day window");

            var evt=Path.Combine(ctx.IdentityRoot,"events/hashiko_event_smile_at_viewer.mp4");
            Check(engine.PlayEvent(new Clip("window-smile",ClipKind.Event,evt,Loop:false),"window-event"),"Real Hashiko random action starts");
            await CheckSuspended("event");
            await WaitTheme("day");
            Check(SameWeather(dayWeather,Weather(await State(view))),"Random action preserves shared weather data");
            var speech=ctx.SpeakForPhase("day")!.Value;
            Check(engine.BeginSpeakPreview(speech.Intro,speech.Loop,speech.Outro,5,"window-speech"),"Real Hashiko speech animation starts");
            await CheckSuspended("speech");engine.StopSpeak();await WaitTheme("day");

            var call=CallVideoAssets.Load(ctx.IdentityRoot,"day");
            engine.BeginCallVideo("window-call",call.Enter,call.Idle,call.Exit);
            await CheckSuspended("call");
            await Wait(()=>Task.FromResult(callStages.Contains("idle")),"call reaches idle",25);
            Check(!Visible(await State(view)),"Call closeup never inherits a window overlay");
            engine.EndCallVideo("window-call");await WaitTheme("day");
            Check(callStages.Contains("exiting"),"Normal call exit returns to the window scene");

            engine.SetPresentationVisible(false);await CheckSuspended("hidden",1100);
            engine.PlayPhase(Phase.Night);await Task.Delay(150);
            Check(!Visible(await State(view)),"Hidden day/night switching keeps projection hidden");
            engine.SetPresentationVisible(true);await WaitTheme("night");
            engine.PauseBase(true);await CheckSuspended("paused");engine.PauseBase(false);await WaitTheme("night");

            win.Width=640;engine.SetViewport("half");
            await CheckSuspended("cropped-surface",1100);
            Check(!Visible(await State(view)),"Half view hides the left window when that glass is outside the viewport");
            win.Width=1440;engine.SetViewport("full");await WaitTheme("night");
            await VerifyMapping(view,def.Scenes[1],"full");
            await Capture(view,Path.Combine(output,"window_04_wide.png"));
            win.Width=1280;await Task.Delay(300);
            Activate(lily,Phase.Simple);
            await Wait(async()=>{var s=await State(view);return Visible(s)&&s.GetProperty("presentation").GetString()=="glass";},"Lily television");
            var television=await State(view);
            Check(SameWeather(dayWeather,Weather(television)),"Lily television and Hashiko window reuse the same weather cache");
            Check(Weather(television).GetProperty("requests").GetInt32()==0,"Switching to the television uses cached weather without a request");
            Check((await Eval(view,"getComputedStyle(document.getElementById('pw-time')).fontWeight")).GetString()=="300",
                "Projection styling does not leak into Lily television");
            await Capture(view,Path.Combine(output,"window_05_lily_same_data.png"));
            Activate(AgentContext.Resolve(loader,"apty"),Phase.Simple);
            await Wait(async()=>!(await State(view)).GetProperty("configured").GetBoolean(),"Uncalibrated identity");
            Check(!Visible(await State(view)),"Other identities never inherit window calibration");
            Activate(ctx,Phase.Day);await WaitTheme("day");
            var returned=await State(view);
            Check(SameWeather(dayWeather,Weather(returned)),"Returning to Hashiko keeps the same observation");
            Check(Weather(returned).GetProperty("requests").GetInt32()==0,"Returning identity also reads the shared weather cache");
            observations.Add(new{type="television-window-shared-cache",dayWeather,television,returned});

            var document=(await Eval(view,"performance.timeOrigin")).GetDouble();
            engine.ReloadForPack();
            await Wait(async()=>{try{return engine.Ready&&(await Eval(view,"performance.timeOrigin")).GetDouble()!=document;}catch{return false;}},
                "actual renderer reload",25);
            await WaitTheme("day");
            Check(Weather(await State(view)).GetProperty("requests").GetInt32()==0,"Shared weather cache survives renderer navigation");
            Check(errors.Count==0,"No renderer failures during full-pack window lifecycle");
            await Capture(view,Path.Combine(output,"window_06_final.png"));
            success=true;
        }
        catch(Exception e){failure=e.ToString();if(engine.Ready)await Capture(view,Path.Combine(output,"failure.png"));throw;}
        finally
        {
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
                passed=success,checks,assertions=passed,observations,traces,errors,failure,
                real_weather_provider=true,physical_audio_acceptance=false,formal_app_changed=false},
                new JsonSerializerOptions{WriteIndented=true}));
            engine.StopAll();engine.Dispose();win.Close();
        }
    }
}
