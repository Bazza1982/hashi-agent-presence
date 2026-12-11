using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Core;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

static partial class Program
{
    static bool genericOnly;
    static async Task<JsonElement> GenericState(PipHost host) => JsonDocument.Parse(
        await host.Engine.GenericPictureInPicture!.View.CoreWebView2.ExecuteScriptAsync("genericPip.state()")).RootElement.Clone();
    static async Task<JsonElement> GenericWidget(PipHost host)=>(await GenericState(host)).GetProperty("widget");
    static async Task GenericCapture(PipHost host,string path)
    {
        await Task.Delay(250);
        await Capture(host.Engine.GenericPictureInPicture!.View,path);
    }
    static void GenericClick(PipHost host,string tag)
    {
        var items=PipItem(host.Menu.Items,"pip-menu").DropDownItems;
        if(tag.StartsWith("pip-style:"))items=PipItem(items,"pip-background").DropDownItems;
        PipItem(items,tag).PerformClick();
    }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Drawing.Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    static async Task DragGeneric(PipHost host,int dx,int dy)
    {
        var popup=host.Engine.GenericPictureInPicture!;
        var before=popup.PhysicalBounds;
        var grip=(System.Windows.Controls.Border)typeof(GenericPictureInPictureWindow)
            .GetField("_grip",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(popup)!;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
        var point=grip.PointToScreen(new System.Windows.Point(grip.ActualWidth/2,grip.ActualHeight/2));
        var grab=new Drawing.Point((int)Math.Round(point.X),(int)Math.Round(point.Y));
        var old=Forms.Cursor.Position;
        var savedBeforeDrag=host.Saves;
        bool pressed=false;
        try
        {
            Forms.Cursor.Position=grab;
            await Task.Delay(150);
            var target=WindowFromPoint(Forms.Cursor.Position);
            observations.Add(new{type="drag-hit",expected=popup.Hwnd.ToInt64(),target=target.ToInt64(),root=GetAncestor(target,2).ToInt64(),before,grab,
                popup.Active,popup.IsVisible,popup.Opacity,popup.ActualWidth,popup.ActualHeight,
                dpi=System.Windows.Media.VisualTreeHelper.GetDpi(popup),native=Hashiko.Native.GetWindowRect(popup.Hwnd)});
            Check(target==popup.Hwnd||GetAncestor(target,2)==popup.Hwnd||
                (popup.IsDesktopLayered&&Hashiko.Native.GetWindowClassName(target)=="SysListView32"),
                "Actual drag starts on the generic desktop grip");
            Check(popup.IsDesktopLayered&&!Hashiko.Native.IsTopmost(popup.Hwnd),
                "The draggable generic window remains below desktop icons");
            mouse_event(2,0,0,0,UIntPtr.Zero);pressed=true;await Task.Delay(120);
            for(int i=1;i<=8;i++)
            {
                Forms.Cursor.Position=new Drawing.Point(grab.X+dx*i/8,grab.Y+dy*i/8);
                await Task.Delay(35);
            }
        }
        finally
        {
            mouse_event(4,0,0,0,UIntPtr.Zero);
            if(pressed)await Wait(()=>Task.FromResult(host.Saves>savedBeforeDrag),"desktop drag release saved",6);
            Forms.Cursor.Position=old;
        }
    }
    static async Task GenericActivate(PipHost host,AgentContext context,Phase phase)
    {
        var previous=(await Eval(host.View,"performance.timeOrigin")).GetDouble();
        host.Activate(context,phase);host.Engine.ReloadForPack();
        await Wait(async()=>{try{return host.Engine.Ready&&(await Eval(host.View,"performance.timeOrigin")).GetDouble()!=previous;}catch{return false;}},
            "identity reload "+context.Pack.Id,40);
    }
    static async Task GenericNative(string work)
    {
        var output=Path.Combine(work,"native");Directory.CreateDirectory(output);
        bool success=false;string? failure=null;
        try
        {
            Loc.Initialize("zh");Check(Loc.RunKeyAudit()==0,"Generic PiP labels exist in all languages");
            foreach(var language in Languages)
            {
                Loc.Initialize(language);
                using var controller=new WeatherLocationController(new AppSettings(),new FakeWindows(),new FakeIp(),_=>{},()=>{});
                using var dialog=new WeatherLocationDialog(controller,hasPackCity:false);
                Check(dialog.Controls.Find("pack-default",true).Single().Text==Loc.T("location.default_unconfigured")&&
                    dialog.Controls.Find("location-status",true).Single().Text==Loc.T("location.status.default_unconfigured"),
                    "Generic location dialog describes an unset city honestly "+language);
            }
            Loc.Initialize("zh");
            Check(GenericPictureInPictureWindow.Fit(new(-1850,-700,360,314),new(-1920,-782,1920,1032)).Location==new Drawing.Point(-1850,-700),
                "Negative virtual-desktop coordinates are valid saved positions");
            Check(GenericPictureInPictureWindow.Fit(new(10000,10000,360,314),new(0,0,1280,720))==new Drawing.Rectangle(920,406,360,314),
                "Off-screen positions clamp the complete panel to the work area");
            Check(GenericPictureInPictureWindow.Fit(new(0,0,630,550),new(0,0,400,300))==new Drawing.Rectangle(0,0,400,300),
                "Small work areas retain the whole panel");
            var loader=new PackLoader(PackLoader.FindPacksRoot(),null);
            var contexts=loader.Packs.Where(p=>p.Valid&&p.Visibility=="public").Select(p=>AgentContext.Resolve(loader,p.Id)).ToArray();
            var initial=contexts.First(c=>c.Pack.Id!="hashiko"&&c.Pack.Id!="lily"&&!c.IsImageSequence);
            var desktopStart=DesktopGripPosition();
            var settings=new AppSettings{PictureInPictureEnabled=true,PictureInPictureStream="system-resources",
                PictureInPicturePositioned=true,PictureInPictureX=desktopStart.X,PictureInPictureY=desktopStart.Y};

            int weatherRequests=0;
            Drawing.Rectangle moved=default;
            using(var host=new PipHost(settings,output))
            {
                host.Activate(initial,initial.IsSimple?Phase.Simple:Phase.Day);await host.Start();
                await Wait(()=>Task.FromResult(host.Engine.GenericPictureInPicture?.Ready==true&&host.Engine.GenericPictureInPicture.Active),
                    "generic composition window ready",40);
                var popup=host.Engine.GenericPictureInPicture!;
                await popup.View.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.enable","{}");
                popup.View.CoreWebView2.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent").DevToolsProtocolEventReceived+=(_,m)=>{
                    var p=JsonDocument.Parse(m.ParameterObjectAsJson).RootElement;
                    if(p.GetProperty("request").GetProperty("url").GetString()!.StartsWith("https://api.open-meteo.com/"))weatherRequests++;
                };
                await Wait(async()=>{var s=(await GenericWidget(host)).GetProperty("snapshot");
                    return s.ValueKind==JsonValueKind.Object&&s.GetProperty("cpu").ValueKind==JsonValueKind.Number;},"generic real CPU sample");
                Check(host.Engine.UsesGenericPictureInPicture&&host.Controller.AvailableStreams.Count==2,
                    "A pack without calibration automatically supports both shared streams");
                Check(host.Engine.SystemResourcesSampling&&host.Engine.LiveSurfaceWidgetVisible&&host.WeatherRequests==0&&weatherRequests==0,
                    "Generic resources use the native data owner with zero weather traffic");
                host.BuildMenu();
                Check(PipItem(PipItem(host.Menu.Items,"pip-menu").DropDownItems,"pip-background").Enabled,
                    "Generic role exposes background controls");
                await GenericCapture(host,Path.Combine(output,"resources_solid.png"));
                await Capture(host.View,Path.Combine(output,"role_background.png"));
                var document=JsonDocument.Parse(await popup.View.CoreWebView2.ExecuteScriptAsync("performance.timeOrigin")).RootElement.GetDouble();
                foreach(var language in Languages)
                {
                    Loc.Initialize(language);host.Engine.SetAgentIdentity("generic-test",Loc.T("boot.agent_online","generic-test"));host.BuildMenu();
                    await Wait(async()=>(await GenericWidget(host)).GetProperty("labels").GetProperty("disk").GetProperty("label").GetString()==Loc.T("widget.resources.disk"),"generic locale "+language);
                    var size=JsonDocument.Parse(await popup.View.CoreWebView2.ExecuteScriptAsync("""
                        [...document.querySelectorAll('.sr-heading,.sr-top,.sr-footer')].every(e=>e.scrollWidth<=e.clientWidth+1)
                        """)).RootElement.GetBoolean();
                    Check(size,"Generic resources fit in "+language);
                    Check(JsonDocument.Parse(await popup.View.CoreWebView2.ExecuteScriptAsync("performance.timeOrigin")).RootElement.GetDouble()==document,
                        "Generic language switches do not navigate "+language);
                    await GenericCapture(host,Path.Combine(output,"resources_"+language+".png"));
                }
                Loc.Initialize("zh");host.Engine.SetAgentIdentity("generic-test",Loc.T("boot.agent_online","generic-test"));host.BuildMenu();
                GenericClick(host,"pip-style:transparent");
                await Wait(async()=>(await GenericState(host)).GetProperty("style").GetString()=="transparent","transparent style");
                await GenericCapture(host,Path.Combine(output,"resources_transparent.png"));
                Check(settings.PictureInPictureStyle=="transparent","Background style persists in isolated settings");

                var before=popup.PhysicalBounds;var saves=host.Saves;
                await DragGeneric(host,160,80);
                moved=popup.PhysicalBounds;
                observations.Add(new{type="drag-result",before,moved,saves,afterSaves=host.Saves,settings.PictureInPicturePositioned});
                Check(moved.X==before.X+160&&moved.Y==before.Y+80&&host.Saves==saves+1&&settings.PictureInPicturePositioned,
                    "Real mouse drag moves the native window and saves once on release");
                Check(settings.PictureInPictureX==moved.X&&settings.PictureInPictureY==moved.Y,"Dragged position is saved in physical desktop pixels");
                var handle=popup.Hwnd;
                foreach(var ctx in contexts.Where(c=>c.Pack.Id!="hashiko"&&c.Pack.Id!="lily"))
                {
                    await GenericActivate(host,ctx,ctx.IsSimple?Phase.Simple:Phase.Day);
                    await Wait(()=>Task.FromResult(host.Engine.GenericPictureInPicture?.Active==true&&host.Engine.SystemResourcesSampling),"generic role "+ctx.Pack.Id,40);
                    Check(popup.Hwnd==handle&&popup.PhysicalBounds==moved&&settings.PictureInPictureStream=="system-resources",
                        "Generic display and position are reused for "+ctx.Pack.Id+(ctx.IsImageSequence?" (PNG)":" (video)"));
                }
                await GenericActivate(host,AgentContext.Resolve(loader,"hashiko"),Phase.Day);
                try { await Wait(async()=>Visible(await State(host.View)),"custom Hashiko window"); }
                catch {
                    observations.Add(new{type="custom-transition-failure",state=await State(host.View),images=await Eval(host.View,"hashiko.imageState()")});
                    throw;
                }
                Check(!popup.Active&&!popup.IsVisible&&!host.Engine.UsesGenericPictureInPicture,
                    "Hashiko uses its existing calibration and closes the generic display");
                host.BuildMenu();
                Check(!PipItem(host.Menu.Items,"pip-menu").DropDownItems.OfType<Forms.ToolStripMenuItem>().Any(x=>(string?)x.Tag=="pip-background"),
                    "Custom roles retain their existing menu without generic-only options");
                await GenericActivate(host,AgentContext.Resolve(loader,"lily"),Phase.Simple);
                await Wait(async()=>Visible(await State(host.View)),"custom Lily television");
                Check(!popup.Active&&(await State(host.View)).GetProperty("presentation").GetString()=="glass","Lily keeps its custom television");
                await GenericActivate(host,initial,initial.IsSimple?Phase.Simple:Phase.Day);
                await Wait(()=>Task.FromResult(popup.Active),"generic after custom role");
                Check(popup.PhysicalBounds==moved,"Returning to generic display restores the dragged position");

                host.Engine.PauseBase(true);await Task.Delay(250);
                Check(!popup.Active&&!popup.IsVisible&&!host.Engine.SystemResourcesSampling,"Pause hides generic window and stops resource sampling");
                host.Engine.PauseBase(false);await Wait(()=>Task.FromResult(popup.Active),"generic resume");
                host.Engine.SetPresentationVisible(false);await Task.Delay(150);
                Check(!popup.Active&&!host.Engine.SystemResourcesSampling,"Hiding the companion hides generic PiP and stops work");
                host.Engine.SetPresentationVisible(true);await Wait(()=>Task.FromResult(popup.Active),"generic show");

                host.Click("pip-stream:calendar-weather");
                await Wait(async()=>(await GenericState(host)).GetProperty("stream").GetString()=="calendar-weather","generic calendar");
                var unconfigured=await GenericWidget(host);
                Check(unconfigured.GetProperty("locationStatus").GetString()=="unconfigured"&&weatherRequests==0&&!host.Engine.SystemResourcesSampling,
                    "A generic calendar without a city uses local time and requests no example weather");
                host.Engine.SetWeatherLocation(new("windows","ready",ExampleFix(),"Europe/London"));
                await Wait(async()=>(await GenericWidget(host)).GetProperty("status").GetString()=="ready","public London fixture actual weather",40);
                var weather=await GenericWidget(host);
                Check(weatherRequests==1&&weather.GetProperty("timeZone").GetString()=="Europe/London",
                    "Generic weather reuses the approved location view and existing Open-Meteo component");
                foreach(var language in Languages)
                {
                    Loc.Initialize(language);host.Engine.SetAgentIdentity("generic-test",Loc.T("boot.agent_online","generic-test"));host.BuildMenu();
                    await Wait(async()=>(await GenericWidget(host)).GetProperty("language").GetString()==language,"generic calendar language");
                    var state=await GenericWidget(host);
                    Check((language=="zh")==(state.GetProperty("lunar").GetString()!=""),
                        "Generic lunar calendar remains Chinese-only "+language);
                    Check(weatherRequests==1&&state.GetProperty("receivedAt").GetDouble()==weather.GetProperty("receivedAt").GetDouble(),
                        "Generic locale preserves the weather observation "+language);
                    await GenericCapture(host,Path.Combine(output,"weather_"+language+".png"));
                }
                host.BuildMenu();GenericClick(host,"pip-style:solid");
                await Wait(async()=>(await GenericState(host)).GetProperty("style").GetString()=="solid","solid calendar style");
                Check(weatherRequests==1,"Changing backgrounds does not reconfigure or fetch weather");
                Loc.Initialize("zh");host.Engine.SetAgentIdentity("generic-test",Loc.T("boot.agent_online","generic-test"));
                await Wait(async()=>(await GenericWidget(host)).GetProperty("language").GetString()=="zh","solid weather Chinese");
                await GenericCapture(host,Path.Combine(output,"weather_solid.png"));
                host.Engine.SetWeatherLocation(new("windows","denied",null,"Europe/London"));
                await Wait(async()=>(await GenericWidget(host)).GetProperty("locationStatus").GetString()=="denied","generic permission revoked");
                Check((await GenericWidget(host)).GetProperty("temperature").GetString()=="—","Revoked location clears generic private weather");
                host.Click("pip-stream:system-resources");
                await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"resources return");
                host.Engine.ReloadForPack();
                await Wait(()=>Task.FromResult(!popup.Active),"reload hides generic");
                await Wait(()=>Task.FromResult(popup.Active&&host.Engine.Ready),"reload restores generic",40);
                Check(popup.Hwnd==handle&&popup.PhysicalBounds==moved,"Main renderer reload reuses the generic window and its saved position");
                host.Click("pip-toggle");await Task.Delay(150);
                Check(!popup.IsVisible&&!host.Engine.SystemResourcesSampling,"Off hides the generic window and cancels all sampling");
                host.Click("pip-stream:system-resources");await Wait(()=>Task.FromResult(popup.Active),"resource menu re-enable");
                observations.Add(new{type="generic-native",roles=contexts.Select(c=>new{c.Pack.Id,c.IsImageSequence}),settings.PictureInPictureStyle,
                    settings.PictureInPictureX,settings.PictureInPictureY,weatherRequests,state=await GenericState(host)});
            }
            var saved=JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(output,"user-settings.json")))!;
            using(var host=new PipHost(saved,output))
            {
                host.Activate(initial,initial.IsSimple?Phase.Simple:Phase.Day);await host.Start();
                await Wait(()=>Task.FromResult(host.Engine.GenericPictureInPicture?.Active==true),"restored generic window",40);
                Check(host.Engine.GenericPictureInPicture!.PhysicalBounds==moved&&saved.PictureInPictureStream=="system-resources",
                    "Fresh isolated renderer restores the saved stream and dragged position");
                host.BuildMenu();GenericClick(host,"pip-reset-position");
                Check(!saved.PictureInPicturePositioned&&host.Engine.GenericPictureInPicture.PhysicalBounds!=moved,
                    "Reset position returns the generic panel to its default visible location");
            }
            success=true;
        }
        catch(Exception ex){failure=ex.ToString();throw;}
        finally
        {
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
                passed=success,checks,assertions=passed,observations,traces,failure,
                isolated_settings=true,actual_windows_composition=true,public_location_fixture=true,formal_app_changed=false},
                new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
