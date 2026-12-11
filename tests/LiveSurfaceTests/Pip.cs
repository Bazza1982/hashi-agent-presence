using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

static partial class Program
{
    static bool pipOnly;
    static Forms.ToolStripMenuItem PipItem(Forms.ToolStripItemCollection items,string tag) =>
        items.OfType<Forms.ToolStripMenuItem>().Single(i=>(string?)i.Tag==tag);

    sealed class PipHost : IDisposable
    {
        public readonly PlaybackEngine Engine = new("pip-menu-native");
        public readonly WebView2 View;
        public readonly Window Window;
        public readonly TrayIcon Tray = new();
        public readonly PictureInPictureController Controller;
        public readonly AppSettings Settings;
        public int Saves,WeatherRequests,Resumes;
        public readonly List<string> Commands = new();
        AgentContext? identity;
        Phase phase;
        public Forms.ContextMenuStrip Menu => (Forms.ContextMenuStrip)typeof(TrayIcon)
            .GetField("_menu",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(Tray)!;

        public PipHost(AppSettings settings,string output)
        {
            Settings=settings;
            typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.NonPublic|BindingFlags.Instance)!
                .SetValue(Engine,Path.Combine(output,"isolated-webview-"+Guid.NewGuid().ToString("N")));
            View=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(Engine)!;
            View.CoreWebView2InitializationCompleted+=async(_,e)=>{
                if(!e.IsSuccess)return;
                View.CoreWebView2.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent").DevToolsProtocolEventReceived+=(_,m)=>{
                    var p=JsonDocument.Parse(m.ParameterObjectAsJson).RootElement;
                    var url=p.GetProperty("request").GetProperty("url").GetString()!;
                    if(url.StartsWith("https://api.open-meteo.com/"))WeatherRequests++;
                };
                View.CoreWebView2.WebMessageReceived+=(_,m)=>{
                    var p=JsonDocument.Parse(m.TryGetWebMessageAsString()).RootElement;
                    var type=p.GetProperty("type").GetString();
                    if(type=="generic-pip-stage"){traces.Add(new{type,detail=p.GetProperty("detail").GetString()});return;}
                    if(type!="livesurface")return;
                    var detail=JsonDocument.Parse(p.GetProperty("detail").GetString()!).RootElement;
                    traces.Add(detail.Clone());
                    if(detail.GetProperty("event").GetString()=="resumed")Resumes++;
                };
                await View.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.enable","{}");
            };
            Controller=new(settings,Engine,()=>{
                File.WriteAllText(Path.Combine(output,"user-settings.json"),
                    JsonSerializer.Serialize(Settings,new JsonSerializerOptions{WriteIndented=true}));
                Saves++;
            });
            Tray.Command+=cmd=>{Commands.Add(cmd);Controller.TryHandleCommand(cmd);BuildMenu();};
            Window=new Window{Width=1280,Height=720,Left=80,Top=50,WindowStyle=WindowStyle.None,
                ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,
                Title="PiP controls native verification",Content=Engine.Host};
            Window.Loaded+=(_,_)=>Engine.OnHostLoaded();
            Engine.SetBootGreetings(null,null);Engine.SetVolume(0);
        }

        public void Activate(AgentContext ctx,Phase p)
        {
            identity=ctx;phase=p;
            Engine.SetAllowedRoots(ctx.AllowedRoots);
            var source=new PackSceneSource(ctx);
            Engine.SetSceneClips(source);Controller.Apply();
            Engine.SetBootMasters(source);Engine.PlayPhase(p);BuildMenu();
        }
        public void BuildMenu()=>Tray.Build(new TrayState{
            SimpleMode=identity?.IsSimple==true,CurrentPhase=phase==Phase.Simple?"simple":phase==Phase.Night?"night":"day",
            PhaseText=Loc.T(phase==Phase.Simple?"phase.simple":phase==Phase.Night?"phase.night":"phase.day"),
            PictureInPictureEnabled=Controller.Enabled,PictureInPictureStream=Controller.SelectedStream,
            PictureInPictureGeneric=Engine.UsesGenericPictureInPicture,PictureInPictureStyle=Settings.PictureInPictureStyle,
            PictureInPictureStreams=Controller.AvailableStreams,AudioEnabled=true,AudioDeviceName="test-output",
            Packs=new(){new(){Id=identity?.Pack.Id??"",Name=identity?.DisplayName??"",Active=true}}});
        public void Click(string command)=>PipItem(PipItem(Menu.Items,"pip-menu").DropDownItems,command).PerformClick();

        public void CaptureMenu(string path)
        {
            Menu.CreateControl();Menu.PerformLayout();Menu.Size=Menu.GetPreferredSize(Drawing.Size.Empty);
            var root=PipItem(Menu.Items,"pip-menu");var child=root.DropDown;
            child.CreateControl();child.PerformLayout();child.Size=child.GetPreferredSize(Drawing.Size.Empty);
            using var main=new Drawing.Bitmap(Menu.Width,Menu.Height);
            using var sub=new Drawing.Bitmap(child.Width,child.Height);
            Menu.DrawToBitmap(main,new Drawing.Rectangle(Drawing.Point.Empty,main.Size));
            child.DrawToBitmap(sub,new Drawing.Rectangle(Drawing.Point.Empty,sub.Size));
            using var result=new Drawing.Bitmap(main.Width+sub.Width+24,Math.Max(main.Height,root.Bounds.Top+sub.Height)+16);
            using var g=Drawing.Graphics.FromImage(result);g.Clear(Drawing.Color.White);
            g.DrawImageUnscaled(main,8,8);g.DrawImageUnscaled(sub,main.Width+12,root.Bounds.Top+8);
            result.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        }
        public async Task Start()
        {
            Window.Show();await Wait(()=>Task.FromResult(Engine.Ready),"PiP renderer ready");
            await Wait(async()=>{
                var s=await State(View);var b=s.GetProperty("base");
                return b.ValueKind==JsonValueKind.Object&&b.GetProperty("time").GetDouble()>0;
            },"base scene playing",40);
        }
        public void Dispose(){Tray.Dispose();Engine.StopAll();Engine.Dispose();Window.Close();}
    }

    static async Task PipNative(string work)
    {
        var output=Path.Combine(work,"native");Directory.CreateDirectory(output);
        Loc.Initialize("zh");
        var loader=new PackLoader(PackLoader.FindPacksRoot(),null);
        var lily=AgentContext.Resolve(loader,"lily");var hashiko=AgentContext.Resolve(loader,"hashiko");
        var apty=AgentContext.Resolve(loader,"apty");
        bool success=false;string? failure=null;
        try
        {
            Check(Loc.RunKeyAudit()==0,"PiP labels exist in all UI languages");
            var settings=JsonSerializer.Deserialize<AppSettings>("{}")!;
            Check(settings.PictureInPictureEnabled&&settings.PictureInPictureStream==PictureInPictureController.CalendarWeatherStream,
                "Existing settings without PiP fields retain the current time/weather default");
            using(var host=new PipHost(settings,output))
            {
                host.Activate(lily,Phase.Simple);await host.Start();
                await Wait(async()=>Visible(await State(host.View)),"default PiP visible");
                await Wait(async()=>(await WidgetState(host.View)).GetProperty("status").GetString()=="ready","actual weather",30);
                var original=await WidgetState(host.View);
                Check(host.WeatherRequests==1,"Default PiP obtains actual weather once");
                host.CaptureMenu(Path.Combine(output,"menu_zh_on.png"));
                await Capture(host.View,Path.Combine(output,"pip_on_lily.png"));
                foreach(var language in Languages)
                {
                    Loc.Initialize(language);host.Engine.SetAgentIdentity("pip-test",Loc.T("boot.agent_online","pip-test"));host.BuildMenu();
                    Check(PipItem(host.Menu.Items,"pip-menu").Text==Loc.T("menu.pip"),"PiP menu follows UI language: "+language);
                    host.CaptureMenu(Path.Combine(output,"menu_"+language+"_on.png"));
                }
                Loc.Initialize("zh");host.BuildMenu();
                host.Click("pip-toggle");
                await Wait(async()=>!Visible(await State(host.View)),"menu turns PiP off");
                var off=await WidgetState(host.View);var b=(await State(host.View)).GetProperty("base").GetProperty("time").GetDouble();
                await Task.Delay(1150);var held=await WidgetState(host.View);
                Check(!host.Controller.Enabled&&!held.GetProperty("active").GetBoolean()&&
                    held.GetProperty("time").GetString()==off.GetProperty("time").GetString(),
                    "Real menu switch hides PiP and suspends its clock");
                Check(host.WeatherRequests==1&&(await State(host.View)).GetProperty("base").GetProperty("time").GetDouble()!=b,
                    "Turning PiP off stops weather work while background video continues");
                Check(host.Saves==1&&!JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(output,"user-settings.json")))!.PictureInPictureEnabled,
                    "Menu off preference is written to isolated user settings");
                host.CaptureMenu(Path.Combine(output,"menu_zh_off.png"));
                await Capture(host.View,Path.Combine(output,"pip_off_lily.png"));

                var resumes=host.Resumes;
                host.Activate(hashiko,Phase.Day);
                await Wait(async()=>(await Eval(host.View,"[...document.querySelectorAll('video.base')].some(v=>v.style.display==='block'&&new URL(v.dataset.src).pathname.endsWith('/day.mp4')&&v.readyState>=2)")).GetBoolean(),"Hashiko day binding");
                host.Activate(hashiko,Phase.Night);
                await Wait(async()=>(await Eval(host.View,"[...document.querySelectorAll('video.base')].some(v=>v.style.display==='block'&&new URL(v.dataset.src).pathname.endsWith('/night.mp4')&&v.readyState>=2)")).GetBoolean(),"Hashiko night binding");
                Check(!Visible(await State(host.View))&&host.WeatherRequests==1&&host.Resumes==resumes,
                    "Disabled PiP never flashes or fetches during day/night and identity changes");
                var document=(await Eval(host.View,"performance.timeOrigin")).GetDouble();
                host.Engine.ReloadForPack();
                await Wait(async()=>{try{return host.Engine.Ready&&(await Eval(host.View,"performance.timeOrigin")).GetDouble()!=document;}catch{return false;}},
                    "off PiP renderer reload");
                await Task.Delay(1200);
                Check(!Visible(await State(host.View))&&host.Resumes==resumes&&host.WeatherRequests==1,
                    "Renderer navigation preserves off without any transient PiP or weather request");
                Check(!host.Controller.TryHandleCommand("pause"),"PiP controller leaves other commands with their existing owner");
                var saved=host.Saves;host.Controller.TryHandleCommand("pip-stream:not-enabled");
                Check(!host.Controller.Enabled&&host.Saves==saved,"Unknown/unimplemented stream cannot change the selection or enable PiP");

                host.Activate(apty,Phase.Simple);await Task.Delay(250);
                Check(host.Controller.AvailableStreams.Count==2&&PipItem(PipItem(host.Menu.Items,"pip-menu").DropDownItems,"pip-toggle").Enabled,
                    "Uncalibrated character exposes the generic PiP fallback");
                Check(host.Saves==saved&&!host.Controller.Enabled&&host.Engine.GenericPictureInPicture==null,
                    "Generic fallback preserves off without creating a renderer or changing saved settings");
            }

            // A fresh native renderer and browser profile load the actual saved
            // preference. No cache can mask a stray weather request on restart.
            var restored=JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(output,"user-settings.json")))!;
            using(var host=new PipHost(restored,output))
            {
                host.Activate(hashiko,Phase.Day);await host.Start();await Task.Delay(1200);
                Check(!host.Controller.Enabled&&!Visible(await State(host.View))&&host.WeatherRequests==0&&host.Resumes==0,
                    "Fresh process-equivalent native host starts off from saved settings without a weather request");
                host.Engine.PauseBase(true);
                host.Click("pip-stream:calendar-weather");
                await Task.Delay(500);
                Check(host.Controller.Enabled&&!Visible(await State(host.View))&&host.WeatherRequests==0,
                    "Selecting time/weather enables the saved choice while respecting pause");
                host.Engine.PauseBase(false);
                await Wait(async()=>Visible(await State(host.View)),"PiP appears when pause ends");
                await Wait(async()=>(await WidgetState(host.View)).GetProperty("status").GetString()=="ready","weather after enabling",30);
                Check(host.WeatherRequests==1&&host.Settings.PictureInPictureStream==PictureInPictureController.CalendarWeatherStream,
                    "Actual menu stream selection activates the shared widget and normal weather fetch");
                await Capture(host.View,Path.Combine(output,"pip_on_hashiko.png"));
                var saved=host.Saves;var requests=host.WeatherRequests;var live=await WidgetState(host.View);
                host.Click("pip-stream:calendar-weather");await Task.Delay(200);
                Check(host.Saves==saved&&host.WeatherRequests==requests&&
                    (await WidgetState(host.View)).GetProperty("receivedAt").GetDouble()==live.GetProperty("receivedAt").GetDouble(),
                    "Re-selecting current stream is idempotent and keeps the same weather observation");
                host.Engine.SetPresentationVisible(false);
                await Wait(async()=>!Visible(await State(host.View)),"hidden PiP");
                host.Click("pip-toggle");host.Click("pip-toggle");await Task.Delay(500);
                Check(!Visible(await State(host.View))&&host.WeatherRequests==requests,
                    "PiP menu changes while the companion is hidden never reveal it or fetch weather");
                host.Engine.SetPresentationVisible(true);await Wait(async()=>Visible(await State(host.View)),"visible PiP returns");
                Check(host.WeatherRequests==requests,"Returning visible PiP reuses weather data");
                host.Activate(lily,Phase.Simple);await Wait(async()=>Visible(await State(host.View)),"television after window");
                Check((await State(host.View)).GetProperty("presentation").GetString()=="glass"&&host.WeatherRequests==requests,
                    "Enabled preference follows identities while each keeps its own calibration and shared cache");
                host.Click("pip-toggle");await Wait(async()=>!Visible(await State(host.View)),"final saved off");
                var final=JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(output,"user-settings.json")))!;
                Check(!final.PictureInPictureEnabled&&final.PictureInPictureStream==PictureInPictureController.CalendarWeatherStream,
                    "Final off retains the chosen stream for a later enable");
                observations.Add(new{type="native-pip-menu",host.Saves,host.WeatherRequests,host.Resumes,host.Commands,final.PictureInPictureEnabled,final.PictureInPictureStream});
            }
            success=true;
        }
        catch(Exception e){failure=e.ToString();throw;}
        finally
        {
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
                passed=success,checks,assertions=passed,observations,traces,failure,real_weather_provider=true,
                isolated_settings=true,formal_app_changed=false},new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
