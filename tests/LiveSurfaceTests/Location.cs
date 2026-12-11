using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Presence;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

static partial class Program
{
    static bool locationOnly;
    // Public test fixtures. These are never obtained from this computer.
    static readonly DateTimeOffset LocationNow=DateTimeOffset.UtcNow;
    static WeatherLocationFix ExampleFix(DateTimeOffset? at=null)=>new(51.5074,-.1278,35,
        at??DateTimeOffset.UtcNow,"Europe/London");
    const string ExampleIpJson="""{"success":true,"ip":"8.8.8.8","latitude":51.5074,"longitude":-0.1278,"city":"London","timezone":{"id":"Europe/London"}}""";

    sealed class FakeWindows : IWindowsWeatherLocation
    {
        public LocationPermission Permission=LocationPermission.Required;
        public int Checks,Prompts,Reads;
        public bool Disposed;
        public Func<CancellationToken,Task<WeatherLocationFix>> Read= _=>Task.FromResult(ExampleFix());
        public event Action? AccessChanged;
        public LocationPermission CheckAccess(){Checks++;return Permission;}
        public Task<LocationPermission> RequestAccessAsync(CancellationToken token){Prompts++;return Task.FromResult(Permission);}
        public Task<WeatherLocationFix> GetPositionAsync(CancellationToken token){Reads++;return Read(token);}
        public void Notify()=>AccessChanged?.Invoke();
        public void Dispose()=>Disposed=true;
    }
    sealed class FakeIp : IIpWeatherLocation
    {
        public int Reads;
        public Task<WeatherLocationFix> GetPositionAsync(CancellationToken token)
        {Reads++;return Task.FromResult(IpWeatherLocation.Parse(Encoding.UTF8.GetBytes(ExampleIpJson),DateTimeOffset.UtcNow));}
    }
    sealed class IpHandler(string body,HttpStatusCode status=HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls;
        public Uri? Url;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;Url=request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(body)});
        }
    }

    static async Task LocationLogic(string output)
    {
        var clock=LocationNow;var os=new FakeWindows();var ip=new FakeIp();int saves=0;
        var settings=new AppSettings();var views=new List<WeatherLocationView?>();
        using(var c=new WeatherLocationController(settings,os,ip,v=>views.Add(v),()=>saves++,now:()=>clock))
        {
            Check(settings.WeatherLocationSource=="pack"&&views.Last()==null,"Old settings keep explicit pack weather, without location access");
            c.Tick(true);c.Tick(false);
            Check(os.Checks==0&&os.Prompts==0&&ip.Reads==0,"Default source never checks permission, reads a fix or contacts IP provider");
            os.Permission=LocationPermission.Denied;
            await c.RefreshAsync("ip",true);
            Check(c.Status=="denied"&&os.Prompts==1&&os.Reads==0&&ip.Reads==0&&c.Fix==null,
                "Windows denial blocks both OS coordinates and the explicitly selected IP provider");
            clock=clock.AddMinutes(2);c.Tick(false);
            Check(os.Checks==0&&os.Prompts==1,"Hidden PiP does not poll location or prompt");
            c.Tick(true);
            Check(os.Checks==1&&os.Prompts==1&&ip.Reads==0,"Background retry checks access without opening consent or bypassing denial");
            os.Permission=LocationPermission.Required;await c.RefreshAsync("windows",false);
            Check(c.Status=="required"&&os.Reads==0,"Unanswered Windows permission never becomes a successful fix");
            os.Permission=LocationPermission.Unavailable;await c.RefreshAsync("windows",true);
            Check(c.Status=="unavailable"&&ip.Reads==0,"Unavailable Windows capability has no automatic IP fallback");
            os.Permission=LocationPermission.Allowed;os.Read=_=>Task.FromResult(ExampleFix(clock));
            await c.RefreshAsync("windows",true);
            Check(c.Status=="ready"&&c.Fix?.AccuracyMeters==35&&views.Last()?.Fix?.Latitude==51.5074,
                "Granted system location preserves actual reported accuracy and coordinates");
            var json=JsonSerializer.Serialize(settings);
            Check(json.Contains("\"WeatherLocationSource\":\"windows\"")&&!json.Contains("51.5074")&&
                !json.Contains("8.8.8.8")&&!json.Contains("AccuracyMeters"),"Saved settings contain source preference only, with no fix or IP");
            var reads=os.Reads;clock=clock.AddMinutes(14);c.Tick(true);
            Check(os.Reads==reads,"Visible location refresh observes the fifteen-minute interval");
            clock=clock.AddMinutes(2);c.Tick(false);
            Check(os.Reads==reads,"Overdue refresh remains stopped while PiP is hidden");
            c.Tick(true);
            Check(os.Reads==reads+1&&c.Status=="ready","Returning visible PiP refreshes an overdue location without prompting");
            os.Permission=LocationPermission.Denied;os.Notify();
            Check(c.Fix==null&&c.Status=="denied"&&views.Last()?.Fix==null,
                "Windows access revocation immediately clears the fix and compositor override");
            os.Permission=LocationPermission.Allowed;clock=DateTimeOffset.UtcNow;
            await c.RefreshAsync("ip",true);
            Check(ip.Reads==1&&c.Fix?.PublicIp=="8.8.8.8"&&c.Fix.IsIpBased&&c.Fix.AccuracyMeters==null,
                "Explicit IP source is approximate and never invents a metre accuracy");
            var late=new TaskCompletionSource<WeatherLocationFix>();CancellationToken running=default;
            os.Read=t=>{running=t;return late.Task;};
            var task=c.RefreshAsync("windows",false);c.UsePackDefault();
            late.SetResult(ExampleFix(clock));await task;
            Check(running.IsCancellationRequested&&c.Source=="pack"&&c.Fix==null&&views.Last()==null,
                "Reset cancels pending location and rejects a late completion");
            var slow=new TaskCompletionSource<WeatherLocationFix>();os.Read=t=>{running=t;return slow.Task;};
            task=c.RefreshAsync("windows",false);c.Tick(false);slow.SetResult(ExampleFix(clock));await task;
            Check(running.IsCancellationRequested&&c.Fix==null&&!c.Busy,"Hiding cancels an in-flight background location read");
            var revoked=new TaskCompletionSource<WeatherLocationFix>();os.Read=_=>revoked.Task;
            task=c.RefreshAsync("windows",true);os.Permission=LocationPermission.Denied;os.Notify();
            revoked.SetResult(ExampleFix(clock));await task;
            Check(c.Status=="denied"&&c.Fix==null,"Permission revoked during a read rejects late coordinates");
            os.Permission=LocationPermission.Allowed;os.Read=_=>Task.FromException<WeatherLocationFix>(new TimeoutException());
            await c.RefreshAsync("windows",true);
            Check(c.Status=="unavailable"&&c.Fix==null&&ip.Reads==1,"Location timeout does not substitute an IP or sample city");
            os.Read=_=>Task.FromResult(ExampleFix(clock) with{Latitude=91});
            await c.RefreshAsync("windows",true);
            Check(c.Status=="unavailable"&&c.Fix==null,"Out-of-range position cannot reach the renderer");
            c.UsePackDefault();
            Check(saves>0&&c.Source=="pack"&&views.Last()==null,"Default reset is explicit, persisted and removes the override");
        }
        Check(os.Disposed,"Controller disposal releases Windows access subscriptions");
        foreach(var fix in new[]{ExampleFix(LocationNow.AddMinutes(-11)),ExampleFix(LocationNow) with{AccuracyMeters=double.NaN},
            ExampleFix(LocationNow) with{Longitude=double.PositiveInfinity},ExampleFix(LocationNow) with{TimeZone="invalid/timezone"}})
        {
            bool rejected=false;try{fix.Validate(LocationNow);}catch{rejected=true;}
            Check(rejected,"Invalid, stale or unresolvable location fix rejected");
        }
        foreach(var body in new[]{"{\"success\":false}",ExampleIpJson.Replace("8.8.8.8","not-an-ip"),
            ExampleIpJson.Replace("51.5074","999"),ExampleIpJson.Replace("Europe/London","invalid/zone")})
        {
            bool rejected=false;try{IpWeatherLocation.Parse(Encoding.UTF8.GetBytes(body),LocationNow);}catch{rejected=true;}
            Check(rejected,"Malformed or unsuccessful IP provider result is rejected");
        }
        using(var handler=new IpHandler(ExampleIpJson))
        using(var http=new HttpClient(handler))
        {
            var fix=await new IpWeatherLocation(http).GetPositionAsync(default);
            Check(handler.Calls==1&&handler.Url!.Scheme=="https"&&handler.Url.Host=="ipwho.is"&&
                !handler.Url.Query.Contains("8.8.8.8")&&fix.IsIpBased,"IP lookup uses one bounded HTTPS request without putting an address in the URL");
        }
        foreach(var handler in new[]{new IpHandler(new string('x',17000)),new IpHandler("{}",HttpStatusCode.TooManyRequests)})
        using(handler)
        using(var http=new HttpClient(handler))
        {
            bool rejected=false;try{await new IpWeatherLocation(http).GetPositionAsync(default);}catch{rejected=true;}
            Check(rejected,"Oversized or unsuccessful IP HTTP response is rejected");
        }
        // No RequestAccessAsync or GetPositionAsync on the real provider.
        using(var real=new WindowsWeatherLocation())
            observations.Add(new{type="native-windows-check-only",result=real.CheckAccess().ToString(),requested_permission=false,read_position=false});
        File.WriteAllText(Path.Combine(output,"logic-complete.txt"),"No actual user IP or location was requested.");
    }

    static void LocationDialogSnapshot(WeatherLocationController controller,string language,string output)
    {
        Loc.Initialize(language);
        using var form=new WeatherLocationDialog(controller);
        form.Show();form.PerformLayout();
        foreach(var child in form.Controls.OfType<Forms.TableLayoutPanel>())
        {
            child.CreateControl();child.PerformLayout();
            foreach(var flow in child.Controls.OfType<Forms.FlowLayoutPanel>()){flow.CreateControl();flow.PerformLayout();}
        }
        foreach(var name in new[]{"windows-location","ip-location","pack-default","privacy-settings","close"})
        {
            var control=form.Controls.Find(name,true).Single();
            var bounds=form.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
            observations.Add(new{type="dialog-control",language,name,bounds,form.ClientSize,control.Width,preferred=control.PreferredSize});
            Check(bounds.Left>=0&&bounds.Right<=form.ClientSize.Width&&bounds.Bottom<=form.ClientSize.Height&&
                control.Width>=control.PreferredSize.Width-1,"Location dialog action stays visible: "+language+"/"+name);
        }
        using var bitmap=new Drawing.Bitmap(form.Width,form.Height);
        form.DrawToBitmap(bitmap,new Drawing.Rectangle(Drawing.Point.Empty,bitmap.Size));
        bitmap.Save(Path.Combine(output,"location-dialog-"+language+".png"));
    }

    static async Task LocationNative(string work)
    {
        var output=Path.Combine(work,"native");Directory.CreateDirectory(output);
        bool success=false;string? failure=null;
        try
        {
            await LocationLogic(output);
            Loc.Initialize("zh");Check(Loc.RunKeyAudit()==0,"Location and PiP labels are complete in Chinese, English and Japanese");
            var loader=new PackLoader(PackLoader.FindPacksRoot(),null);
            var lily=AgentContext.Resolve(loader,"lily");var hashiko=AgentContext.Resolve(loader,"hashiko");
            var settings=new AppSettings{WeatherLocationSource="windows"};
            using var host=new PipHost(settings,output);
            var os=new FakeWindows();var ip=new FakeIp();var clock=DateTimeOffset.UtcNow;
            using var controller=new WeatherLocationController(settings,os,ip,host.Engine.SetWeatherLocation,()=>
                File.WriteAllText(Path.Combine(output,"location-settings.json"),JsonSerializer.Serialize(settings)),now:()=>clock);
            host.Activate(lily,Phase.Simple);await host.Start();
            var weatherUrls=new List<Uri>();
            host.View.CoreWebView2.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent").DevToolsProtocolEventReceived+=(_,m)=>{
                var root=JsonDocument.Parse(m.ParameterObjectAsJson).RootElement;
                var url=root.GetProperty("request").GetProperty("url").GetString()!;
                if(url.StartsWith("https://api.open-meteo.com/"))weatherUrls.Add(new Uri(url));
            };
            await Wait(async()=>Visible(await State(host.View)),"location PiP visible");
            await Task.Delay(400);
            var missing=await WidgetState(host.View);
            Check(host.WeatherRequests==0&&missing.GetProperty("temperature").GetString()=="—"&&
                missing.GetProperty("locationStatus").GetString()=="required"&&!missing.GetProperty("city").GetString()!.Contains("悉尼"),
                "Fresh user-location mode shows permission required with zero weather requests or sample-city fallback");
            Check(host.Engine.LiveSurfaceWidgetVisible,"Native resumed event tracks the actually visible calibrated widget");
            host.Click("pip-location");
            Check(host.Commands.Last()=="pip-location","Native right-click location command reaches the common command route");
            os.Permission=LocationPermission.Denied;
            await controller.RefreshAsync("ip",true);
            await Wait(async()=>(await WidgetState(host.View)).GetProperty("locationStatus").GetString()=="denied","denied widget");
            Check(host.WeatherRequests==0&&ip.Reads==0,"Native denied mode cannot contact the IP provider or weather API");
            await Capture(host.View,Path.Combine(output,"location-denied-lily.png"));
            os.Permission=LocationPermission.Allowed;
            using(var dialog=new WeatherLocationDialog(controller))
            {
                dialog.Show();
                ((Forms.Button)dialog.Controls.Find("windows-location",true).Single()).PerformClick();
                await Wait(()=>Task.FromResult(!controller.Busy),"Native Windows location button");
                Check(os.Prompts==2&&os.Reads==1,"Foreground native button requests Windows access before reading a fix");
                dialog.Close();
            }
            await Wait(async()=>(await WidgetState(host.View)).GetProperty("status").GetString()=="ready","real weather for public London fixture",40);
            var weather=await WidgetState(host.View);
            Check(host.WeatherRequests==1&&weather.GetProperty("timeZone").GetString()=="Europe/London"&&
                weather.GetProperty("source").GetString()!.Contains("35"),"Public fixture gets real local weather, provider timezone and reported Windows accuracy");
            Check((await Eval(host.View,"Object.keys(localStorage).filter(k=>k.startsWith(CalendarWeather.cachePrefix)).length")).GetInt32()==0,
                "User-coordinate weather writes no persistent localStorage cache");
            Check(weatherUrls.Count==1&&weatherUrls[0].Query.Contains("latitude=51.5074")&&
                weatherUrls[0].Query.Contains("longitude=-0.1278")&&weatherUrls[0].Query.Contains("timezone=auto"),
                "Native weather request uses the granted coordinates and automatic timezone");
            var document=(await Eval(host.View,"performance.timeOrigin")).GetDouble();
            foreach(var lang in Languages)
            {
                Loc.Initialize(lang);host.Engine.SetAgentIdentity("location-fixture",Loc.T("boot.agent_online","location-fixture"));host.BuildMenu();
                await Wait(async()=>(await WidgetState(host.View)).GetProperty("language").GetString()==lang,"location widget language");
                await CheckLanguageLayout(host.View,"Windows location television "+lang);
                LocationDialogSnapshot(controller,lang,output);
            }
            Check(host.WeatherRequests==1&&(await Eval(host.View,"performance.timeOrigin")).GetDouble()==document,
                "Location language changes neither reload the renderer nor fetch weather again");
            Loc.Initialize("zh");host.Engine.SetAgentIdentity("location-fixture","location-fixture");host.BuildMenu();
            host.CaptureMenu(Path.Combine(output,"location-menu.png"));
            await Capture(host.View,Path.Combine(output,"location-windows-lily.png"));
            host.Activate(hashiko,Phase.Night);
            await Wait(async()=>Visible(await State(host.View))&&(await State(host.View)).GetProperty("theme").GetString()=="night","located night window");
            await Wait(async()=>(await WidgetState(host.View)).GetProperty("status").GetString()=="ready","shared private weather");
            Check(host.WeatherRequests==1&&(await WidgetState(host.View)).GetProperty("receivedAt").GetDouble()==weather.GetProperty("receivedAt").GetDouble(),
                "Television and window share the same in-memory location weather observation");
            await CheckLanguageLayout(host.View,"Windows location night window");
            await Capture(host.View,Path.Combine(output,"location-windows-hashiko.png"));
            var reads=os.Reads;clock=clock.AddMinutes(16);
            host.Engine.PauseBase(true);
            controller.Tick(host.Engine.LiveSurfaceWidgetVisible);
            Check(!host.Engine.LiveSurfaceWidgetVisible&&os.Reads==reads,"Native pause blocks location synchronously before renderer messages");
            await Task.Delay(150);host.Engine.PauseBase(false);
            await Wait(()=>Task.FromResult(host.Engine.LiveSurfaceWidgetVisible),"location PiP after pause");
            host.Engine.SetPresentationVisible(false);
            controller.Tick(host.Engine.LiveSurfaceWidgetVisible);
            Check(!host.Engine.LiveSurfaceWidgetVisible&&os.Reads==reads,"Native hide blocks location synchronously before renderer messages");
            await Task.Delay(150);host.Engine.SetPresentationVisible(true);
            await Wait(()=>Task.FromResult(host.Engine.LiveSurfaceWidgetVisible),"location PiP after hide");
            host.Controller.TryHandleCommand("pip-toggle");
            controller.Tick(host.Engine.LiveSurfaceWidgetVisible);await Task.Delay(250);
            Check(os.Reads==reads&&host.WeatherRequests==1&&!host.Engine.LiveSurfaceWidgetVisible,"Disabled PiP stops location refresh and weather work");
            host.Controller.TryHandleCommand("pip-toggle");
            await Wait(()=>Task.FromResult(host.Engine.LiveSurfaceWidgetVisible),"PiP resumes");
            os.Permission=LocationPermission.Denied;os.Notify();
            await Wait(async()=>(await WidgetState(host.View)).GetProperty("locationStatus").GetString()=="denied","revocation reaches native widget");
            Check((await WidgetState(host.View)).GetProperty("temperature").GetString()=="—"&&host.WeatherRequests==1,
                "Native revocation removes the old temperature without a fallback weather request");
            os.Permission=LocationPermission.Allowed;clock=DateTimeOffset.UtcNow;
            await controller.RefreshAsync("windows",true);
            await Wait(async()=>(await WidgetState(host.View)).GetProperty("status").GetString()=="ready","private cache cleared on revocation",40);
            Check(host.WeatherRequests==2,"Revocation purges the prior private cache before the next granted fix");
            await controller.RefreshAsync("ip",true);
            await Wait(async()=>(await WidgetState(host.View)).GetProperty("status").GetString()=="ready"&&
                (await WidgetState(host.View)).GetProperty("locationSource").GetString()=="ip","explicit approximate IP weather",40);
            Check(ip.Reads==1&&!(await Eval(host.View,"document.body.textContent")).GetString()!.Contains("8.8.8.8"),
                "Explicit approximate IP source reaches weather without exposing the address on the companion");
            foreach(var lang in Languages)
            {
                Loc.Initialize(lang);host.Engine.SetAgentIdentity("location-fixture","location-fixture");
                await Wait(async()=>(await WidgetState(host.View)).GetProperty("language").GetString()==lang,"IP label locale");
                Check((await WidgetState(host.View)).GetProperty("source").GetString()!.Contains(Loc.T("widget.location.ip")),
                    "Approximate IP weather is visibly labelled: "+lang);
                await CheckLanguageLayout(host.View,"Approximate IP night window "+lang);
            }
            Loc.Initialize("zh");host.Engine.SetAgentIdentity("location-fixture","location-fixture");
            await Capture(host.View,Path.Combine(output,"location-ip-fixture-hashiko.png"));
            var serialized=File.ReadAllText(Path.Combine(output,"location-settings.json"));
            Check(!serialized.Contains("8.8.8.8")&&!serialized.Contains("51.5074")&&!serialized.Contains("London"),
                "Native persisted source selection contains no IP, coordinates or detected city");
            controller.UsePackDefault();
            await Wait(async()=>(await WidgetState(host.View)).GetProperty("locationSource").GetString()=="pack","explicit pack default restored");
            Check(settings.WeatherLocationSource=="pack","User can return to the configured pack weather source");
            success=true;
        }
        catch(Exception e){failure=e.ToString();throw;}
        finally
        {
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
                passed=success,checks,assertions=passed,observations,traces,failure,
                actual_user_location_read=false,actual_public_ip_read=false,real_windows_consent_requested=false,
                test_location="public London fixture",real_weather_provider=true,formal_app_changed=false
            },new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
