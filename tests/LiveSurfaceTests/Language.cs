using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Wpf;

static partial class Program
{
    static bool languageOnly;
    static readonly string[] Languages = { "zh", "en", "ja" };

    static async Task CheckLanguageLayout(WebView2 view,string label)
    {
        var layout=await Eval(view,"""
          (() => {
            const ids=['pw-date','pw-weekday','pw-time','pw-lunar','pw-city',
              'pw-temperature','pw-condition','pw-updated','pw-source'];
            const plane=document.getElementById('live-surface-plane').getBoundingClientRect();
            const rects={},bad=[];
            for(const id of ids){
              const e=document.getElementById(id),range=document.createRange();
              range.selectNodeContents(e);const r=range.getBoundingClientRect();rects[id]=r.toJSON();
              if(e.getClientRects().length&&(e.scrollWidth>e.clientWidth+1||r.left<plane.left-1||r.right>plane.right+1||
                 r.top<plane.top-1||r.bottom>plane.bottom+1))bad.push(id);
            }
            const overlap=[];
            for(const [a,b] of [['pw-date','pw-weekday'],['pw-time','pw-weather'],
                ['pw-city','pw-temperature'],['pw-temperature','pw-condition'],
                ['pw-condition','pw-updated'],['pw-lunar','pw-weather']]){
              const p=rects[a],e=document.getElementById(b),q=rects[b]||e.getBoundingClientRect();
              if(Math.min(p.right,q.right)-Math.max(p.left,q.left)>1&&
                 Math.min(p.bottom,q.bottom)-Math.max(p.top,q.top)>1)overlap.push([a,b]);
            }
            return {bad,overlap,rects};
          })()
          """);
        observations.Add(new{type="language-layout",label,layout});
        Check(layout.GetProperty("bad").GetArrayLength()==0&&layout.GetProperty("overlap").GetArrayLength()==0,
            "Translated text stays inside glass without overlap: "+label);
    }

    static async Task LanguageNative(string work)
    {
        var output=Path.Combine(work,"native");Directory.CreateDirectory(output);
        Loc.Initialize("en");
        Check(Loc.RunKeyAudit()==0,"All UI translation tables have identical keys");
        Check(Loc.WithPrefix("widget.").ContainsKey("location.denied"),"All widget strings come from the shared UI resources");
        var loader=new PackLoader(PackLoader.FindPacksRoot(),null);
        var hashiko=AgentContext.Resolve(loader,"hashiko");var lily=AgentContext.Resolve(loader,"lily");
        var engine=new PlaybackEngine("widget-language-verification");
        typeof(PlaybackEngine).GetField("_userDataDir",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(engine,Path.Combine(output,"isolated-webview-"+Guid.NewGuid().ToString("N")));
        var view=(WebView2)typeof(PlaybackEngine).GetField("_view",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(engine)!;
        var win=new Window{Width=1280,Height=720,Left=80,Top=50,WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,
            Title="Calendar weather language verification",Content=engine.Host};
        bool success=false;string? failure=null;
        void Activate(AgentContext ctx,Phase phase)
        {
            engine.SetAllowedRoots(ctx.AllowedRoots.Append(work));var source=new PackSceneSource(ctx);
            engine.SetSceneClips(source);engine.SetBootMasters(source);engine.PlayPhase(phase);
        }
        // This is the existing CompanionCore.SetLanguage renderer path, without
        // constructing the formal app or modifying the user's saved settings.
        void Language(string code)
        {
            Loc.Initialize(code);
            engine.SetAgentIdentity("language-test",Loc.T("boot.agent_online","language-test"));
        }
        async Task Ready(string theme)=>await Wait(async()=>{
            var s=await State(view);return Visible(s)&&s.GetProperty("theme").GetString()==theme;
        },"calibrated widget "+theme,40);
        async Task AssertLocale(string lang,string label)
        {
            await Wait(async()=>(await WidgetState(view)).GetProperty("language").GetString()==lang,label+" language");
            var s=await WidgetState(view);
            Check(s.GetProperty("source").GetString()==Loc.T("widget.source")&&
                s.GetProperty("city").GetString()==(lang=="zh"?"悉尼":lang=="ja"?"シドニー":"Sydney"),
                "Source and city follow the user language: "+label);
            var lunar=await Eval(view,"(() => {const e=document.getElementById('pw-lunar');return {text:e.textContent,shown:getComputedStyle(e).display!=='none'&&e.getClientRects().length>0};})()");
            Check(lang=="zh"
                ?s.GetProperty("lunar").GetString()!.StartsWith("农历")&&lunar.GetProperty("shown").GetBoolean()
                :s.GetProperty("lunar").GetString()==""&&lunar.GetProperty("text").GetString()==""&&!lunar.GetProperty("shown").GetBoolean(),
                "Only Chinese shows the lunar calendar; English/Japanese hide it: "+label);
            await CheckLanguageLayout(view,label);
        }
        try
        {
            Activate(hashiko,Phase.Day);engine.SetBootGreetings(null,null);engine.SetVolume(0);
            win.Loaded+=(_,_)=>engine.OnHostLoaded();win.Show();
            await Wait(()=>Task.FromResult(engine.Ready),"renderer ready");
            await Ready("day");
            await Wait(async()=>(await WidgetState(view)).GetProperty("status").GetString()=="ready","real weather",30);
            await AssertLocale("en","startup-English");
            var actual=await WidgetState(view);
            Check(actual.GetProperty("requests").GetInt32()==1,"Startup language uses one actual weather request");

            foreach(var (ctx,phase,id,theme) in new[]{
                (hashiko,Phase.Day,"window-day","day"),(hashiko,Phase.Night,"window-night","night"),
                (lily,Phase.Simple,"television","")})
            {
                Activate(ctx,phase);await Ready(theme);
                var before=await WidgetState(view);var baseBefore=(await State(view)).GetProperty("base").GetProperty("time").GetDouble();
                await Eval(view,"window.languageWidget=document.getElementById('live-surface-widget');window.languageDocument=performance.timeOrigin");
                foreach(var lang in Languages)
                {
                    Language(lang);await AssertLocale(lang,id+"-"+lang);
                    var current=await WidgetState(view);
                    Check(new[]{"temperature","observation","receivedAt","timeZone","requests"}.All(k=>
                        before.GetProperty(k).ToString()==current.GetProperty(k).ToString()),
                        "Language change preserves weather/cache and request count: "+id+"-"+lang);
                    Check((await Eval(view,"languageWidget===document.getElementById('live-surface-widget')&&languageDocument===performance.timeOrigin")).GetBoolean(),
                        "Language switches in place without reloading: "+id+"-"+lang);
                    await Capture(view,Path.Combine(output,id+"-"+lang+".png"));
                    observations.Add(new{type="native-language",id,lang,state=current});
                }
                await Task.Delay(300);
                Check((await State(view)).GetProperty("base").GetProperty("time").GetDouble()!=baseBefore,
                    "Background video keeps playing through language switches: "+id);
            }

            Language("auto");
            await AssertLocale(Loc.Code(Loc.Detected),"follow-system");
            Check(Loc.Setting==UiLanguage.Auto,"Auto retains follow-system setting and resolves the OS language");

            // Use an explicitly marked cached fixture for the longest weather
            // labels; screenshots delivered to the user above contain real data.
            await Eval(view,"""
              (()=>{const k=Object.keys(localStorage).find(k=>k.startsWith(CalendarWeather.cachePrefix));
                window.languageCacheKey=k;window.languageActualCache=localStorage.getItem(k);
                const item=JSON.parse(languageActualCache);item.data.code=99;item.data.temperature=-10.8;
                localStorage.setItem(k,JSON.stringify(item));})()
              """);
            foreach(var (ctx,phase,id,theme) in new[]{
                (hashiko,Phase.Day,"stress-window-day","day"),(hashiko,Phase.Night,"stress-window-night","night"),
                (lily,Phase.Simple,"stress-television","")})
            {
                Activate(ctx,phase);await Ready(theme);
                foreach(var lang in Languages)
                {
                    Language(lang);await AssertLocale(lang,id+"-"+lang);
                    var s=await WidgetState(view);
                    Check(s.GetProperty("condition").GetString()==Loc.T("widget.condition.99")&&s.GetProperty("temperature").GetString()=="-11°C",
                        "Longest weather label and signed temperature fit: "+id+"-"+lang);
                }
            }
            await Eval(view,"localStorage.setItem(languageCacheKey,languageActualCache)");
            Activate(hashiko,Phase.Night);await Ready("night");
            await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.enable","{}");
            await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.setBlockedURLs","{\"urls\":[\"*api.open-meteo.com*\"]}");
            await Eval(view,"hashiko.liveSurface.refreshWidgetWeather()");
            await Wait(async()=>(await WidgetState(view)).GetProperty("status").GetString()=="stale","offline cached weather",15);
            var cached=await WidgetState(view);
            foreach(var lang in Languages)
            {
                Language(lang);await AssertLocale(lang,"offline-cached-"+lang);
                var s=await WidgetState(view);
                Check(s.GetProperty("updated").GetString()!.StartsWith(Loc.T("widget.stale",""))&&
                    s.GetProperty("requests").GetInt32()==cached.GetProperty("requests").GetInt32(),
                    "Stale weather timestamp translates without fetching: "+lang);
            }

            engine.SetPresentationVisible(false);
            await Wait(async()=>!Visible(await State(view)),"hidden");
            await Eval(view,"localStorage.removeItem(languageCacheKey)");
            engine.SetLiveSurface(new PackSceneSource(hashiko).LiveSurface);
            foreach(var lang in Languages)
            {
                Language(lang);
                await Wait(async()=>(await WidgetState(view)).GetProperty("language").GetString()==lang,"hidden language");
                var s=await WidgetState(view);
                Check(!s.GetProperty("active").GetBoolean()&&s.GetProperty("requests").GetInt32()==0&&
                    s.GetProperty("condition").GetString()==Loc.T("widget.loading"),
                    "Hidden language change translates loading state without network work: "+lang);
            }
            var hidden=await WidgetState(view);await Task.Delay(1150);
            Check((await WidgetState(view)).GetProperty("time").GetString()==hidden.GetProperty("time").GetString(),
                "Language switching while hidden does not start the clock timer");
            engine.SetPresentationVisible(true);await Ready("night");
            await Wait(async()=>(await WidgetState(view)).GetProperty("status").GetString()=="unavailable","offline without cache",15);
            foreach(var lang in Languages)
            {
                Language(lang);await AssertLocale(lang,"offline-empty-"+lang);
                var s=await WidgetState(view);
                Check(s.GetProperty("condition").GetString()==Loc.T("widget.unavailable")&&
                    s.GetProperty("updated").GetString()==Loc.T("widget.retry")&&s.GetProperty("temperature").GetString()=="—",
                    "Unavailable weather and retry text translate without invented values: "+lang);
            }
            await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.setBlockedURLs","{\"urls\":[]}");
            await Eval(view,"hashiko.liveSurface.refreshWidgetWeather()");
            await Wait(async()=>(await WidgetState(view)).GetProperty("status").GetString()=="ready","online recovery",30);
            Language("en");await AssertLocale("en","recovered-English");
            var recovered=await WidgetState(view);var document=(await Eval(view,"performance.timeOrigin")).GetDouble();
            engine.ReloadForPack();
            await Wait(async()=>{try{return engine.Ready&&(await Eval(view,"performance.timeOrigin")).GetDouble()!=document;}catch{return false;}},
                "real renderer navigation",25);await Ready("night");
            await AssertLocale("en","reload-English");
            var reloaded=await WidgetState(view);
            Check(reloaded.GetProperty("requests").GetInt32()==0&&new[]{"observation","receivedAt","temperature"}.All(k=>
                recovered.GetProperty(k).ToString()==reloaded.GetProperty(k).ToString()),
                "Page reload restores user language and the same raw weather cache");
            observations.Add(new{type="navigation-language",recovered,reloaded});
            engine.PauseBase(true);await Wait(async()=>!Visible(await State(view)),"paused");
            Language("ja");var paused=await WidgetState(view);await Task.Delay(1100);
            var held=await WidgetState(view);
            Check(!held.GetProperty("active").GetBoolean()&&held.GetProperty("requests").GetInt32()==paused.GetProperty("requests").GetInt32()&&
                held.GetProperty("time").GetString()==paused.GetProperty("time").GetString(),
                "Language changes while paused keep clock/network suspended");
            engine.PauseBase(false);await Ready("night");await AssertLocale("ja","resumed-Japanese");
            success=true;
        }
        catch(Exception e){failure=e.ToString();if(engine.Ready)await Capture(view,Path.Combine(output,"failure.png"));throw;}
        finally
        {
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
                passed=success,checks,assertions=passed,observations,traces,failure,
                real_weather_provider=true,stress_weather_explicit_fixture=true,
                formal_app_changed=false,isolated_webview=true},new JsonSerializerOptions{WriteIndented=true}));
            engine.StopAll();engine.Dispose();win.Close();
        }
    }
}
