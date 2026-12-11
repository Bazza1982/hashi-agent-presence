using System.IO;
using System.Text.Json;
using Hashiko.Pipeline;
using Microsoft.Web.WebView2.Wpf;

static partial class Program
{
    static bool widgetOnly;
    static async Task<JsonElement> WidgetState(WebView2 view) => (await State(view)).GetProperty("widget").Clone();
    static async Task WidgetChecks(PlaybackEngine engine,WebView2 view,LiveSurfaceDefinition def,string identityRoot,string output)
    {
        Check(def.Widget!=null,"Installed Lily configuration selects calendar/weather widget");
        await Eval(view,"Object.keys(localStorage).filter(k=>k.startsWith(CalendarWeather.cachePrefix)).forEach(k=>localStorage.removeItem(k))");
        engine.SetLiveSurface(def);
        await Wait(async()=>{var s=await State(view);return Visible(s)&&s.GetProperty("kind").GetString()=="widget";},
            "Default widget displayed");
        await Wait(async()=>{var w=await WidgetState(view);return w.GetProperty("status").GetString()=="ready"&&
            w.GetProperty("requests").GetInt32()>0;},"Native weather API request succeeds",25);
        var live=await WidgetState(view);
        Check(live.GetProperty("city").GetString()==def.Widget!.City,"Configured weather city is labelled");
        Check(live.GetProperty("observation").ValueKind==JsonValueKind.String&&
            live.GetProperty("temperature").GetString()!.Contains("°C"),"Real provider weather reaches native UI");
        Check(live.GetProperty("lunar").GetString()!.StartsWith("农历"),"Native ICU lunar date appears");
        var expected=TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById(def.Widget.TimeZone));
        var text=live.GetProperty("time").GetString();
        Check(text==expected.ToString("HH:mm:ss")||text==expected.AddSeconds(-1).ToString("HH:mm:ss"),
            "Widget time uses configured city timezone");
        await Task.Delay(1200);var advanced=await WidgetState(view);
        Check(advanced.GetProperty("time").GetString()!=text,"Widget clock advances in native renderer");
        Check(advanced.GetProperty("requests").GetInt32()==live.GetProperty("requests").GetInt32(),
            "Weather is cached instead of requested every clock tick");
        var overflow=await Eval(view,"""
          ['pw-date','pw-time','pw-lunar','pw-city','pw-temperature','pw-condition']
            .filter(id=>{const e=document.getElementById(id);return e.scrollWidth>e.clientWidth+1;})
          """);
        Check(overflow.GetArrayLength()==0,"Calendar and weather text fit inside television plane");
        await Capture(view,Path.Combine(output,"widget_01_online.png"));
        observations.Add(new{type="widget-live-weather",live,advanced});

        // Use the installed identity's normal event clip.
        var eventPath=Path.Combine(identityRoot,"events","lily_smile.mp4");
        Check(engine.PlayEvent(new Clip("widget-smile",ClipKind.Event,eventPath,Loop:false),"widget-event"),
            "Normal random event starts during widget");
        await Wait(async()=>!Visible(await State(view)),"Widget hides during event");
        var hidden=await WidgetState(view);await Task.Delay(1100);var held=await WidgetState(view);
        Check(!held.GetProperty("active").GetBoolean()&&held.GetProperty("time").GetString()==hidden.GetProperty("time").GetString(),
            "Hidden widget stops clock work");
        Check(held.GetProperty("requests").GetInt32()==hidden.GetProperty("requests").GetInt32(),
            "Hidden widget performs no new weather requests");
        await Wait(async()=>Visible(await State(view)),"Widget resumes after normal event",25);
        Check((await WidgetState(view)).GetProperty("time").GetString()!=held.GetProperty("time").GetString(),
            "Widget resumes at latest wall time");

        await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.enable","{}");
        await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.setBlockedURLs","{\"urls\":[\"*api.open-meteo.com*\"]}");
        await Eval(view,"hashiko.liveSurface.refreshWidgetWeather()");
        await Wait(async()=>(await WidgetState(view)).GetProperty("status").GetString()=="stale","Offline cached weather status",15);
        var cached=await WidgetState(view);
        Check(cached.GetProperty("temperature").GetString()==live.GetProperty("temperature").GetString()&&
            cached.GetProperty("updated").GetString()!.StartsWith("上次天气"),"Offline cached weather is visibly marked with timestamp");
        await Capture(view,Path.Combine(output,"widget_02_offline_cached.png"));
        await Eval(view,"Object.keys(localStorage).filter(k=>k.startsWith(CalendarWeather.cachePrefix)).forEach(k=>localStorage.removeItem(k))");
        engine.SetLiveSurface(def);
        await Wait(async()=>{var w=await WidgetState(view);return w.GetProperty("status").GetString()=="unavailable";},
            "Offline without cache",15);
        var empty=await WidgetState(view);await Task.Delay(1100);var ticking=await WidgetState(view);
        Check(empty.GetProperty("temperature").GetString()=="—"&&empty.GetProperty("condition").GetString()=="天气暂不可用",
            "Missing weather never becomes fabricated sunny or zero degrees");
        Check(ticking.GetProperty("time").GetString()!=empty.GetProperty("time").GetString()&&
            ticking.GetProperty("lunar").GetString()!.StartsWith("农历"),"Local calendar keeps working offline");
        await Capture(view,Path.Combine(output,"widget_03_offline_empty.png"));
        await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.setBlockedURLs","{\"urls\":[]}");
        await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.disable","{}");
        await Eval(view,"hashiko.liveSurface.refreshWidgetWeather()");
        await Wait(async()=>(await WidgetState(view)).GetProperty("status").GetString()=="ready","Weather recovers online",25);
        var recovered=await WidgetState(view);
        Check(recovered.GetProperty("updated").GetString()!.StartsWith("更新于"),"Successful recovery clears stale label");
        await Capture(view,Path.Combine(output,"widget_04_recovered.png"));
        observations.Add(new{type="widget-offline-recovery",hidden,held,cached,empty,ticking,recovered});
    }
}
