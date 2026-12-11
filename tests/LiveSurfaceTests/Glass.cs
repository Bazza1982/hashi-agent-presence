using System.IO;
using System.Text.Json;
using System.Reflection;
using Hashiko.Pipeline;
using Microsoft.Web.WebView2.Wpf;

static partial class Program
{
    static bool glassOnly;
    static async Task GlassChecks(PlaybackEngine engine,WebView2 view,LiveSurfaceDefinition def,
        System.Windows.Window win,string work,string output)
    {
        // Hold an actual decoded background frame for the three native captures.
        // playbackRate zero leaves paused=false, so production scene gating stays in effect.
        await Eval(view,"window.glassBase=[...document.querySelectorAll('video.base')].find(v=>v.style.display==='block');glassBase.playbackRate=0");
        await Task.Delay(150);
        var held=await State(view);
        await Eval(view,"document.getElementById('live-surface').style.visibility='hidden'");
        await Capture(view,Path.Combine(output,"glass_00_original.png"));
        await Eval(view,"document.getElementById('live-surface').style.visibility='visible'");
        await Capture(view,Path.Combine(output,"glass_02_refined.png"));
        var unmoved=await State(view);
        Check(held.GetProperty("base").GetProperty("time").GetDouble()==
            unmoved.GetProperty("base").GetProperty("time").GetDouble(),
            "Pixel comparison captures use the same decoded background frame");
        var pixels=await Eval(view,"""
          (()=>{const fields=['pw-date','pw-weekday','pw-time','pw-lunar','pw-city',
              'pw-temperature','pw-condition','pw-updated','pw-source'];
            const rects=fields.map(id=>{const range=document.createRange();
              range.selectNodeContents(document.getElementById(id));const r=range.getBoundingClientRect();
              return {id,x:r.x,y:r.y,width:r.width,height:r.height};});
            const weather=document.getElementById('pw-weather').getBoundingClientRect();
            rects.push({id:'divider',x:weather.x,y:weather.y,width:1,height:weather.height});
            return {rects,plane:getComputedStyle(document.getElementById('live-surface-plane')).backgroundColor,
              widget:getComputedStyle(document.getElementById('live-surface-widget')).backgroundColor};
          })()
          """);
        File.WriteAllText(Path.Combine(output,"glass_regions.json"),pixels.GetRawText());
        observations.Add(new{type="glass-same-frame",held,unmoved,pixels});
        // Reproduce the exact earlier widget style in the same renderer and scene.
        var assembly=Assembly.GetExecutingAssembly();
        using var fixture=assembly.GetManifestResourceStream(
            assembly.GetManifestResourceNames().Single(n=>n.EndsWith(".Fixtures.widget-before.css")))!;
        using var reader=new StreamReader(fixture);
        var oldCss=await reader.ReadToEndAsync();
        Check(oldCss.Length>1000,"Before view uses the embedded earlier widget CSS fixture");
        await Eval(view,"window.glassBefore=document.createElement('style');glassBefore.textContent="+
            JsonSerializer.Serialize(oldCss+"\n#live-surface-widget{opacity:1}\n#live-surface[data-kind='widget'] #live-surface-plane{background:#101d26}")+
            ";document.head.appendChild(glassBefore)");
        await Capture(view,Path.Combine(output,"glass_01_before.png"));
        await Eval(view,"glassBefore.remove();glassBase.playbackRate=1");
        await VerifyMapping(view,def,"full");
        for(int i=0;i<8;i++)
        {
            if(i>0)await Task.Delay(2250);
            Check(Visible(await State(view)),"Widget stays visible through base loop sample "+i);
            await Capture(view,Path.Combine(output,$"glass_loop_{i:D2}.png"));
            observations.Add(new{type="glass-loop-sample",index=i,state=await State(view)});
        }
        win.Width=640;win.Height=720;engine.SetViewport("half");await Task.Delay(350);
        await VerifyMapping(view,def,"half");
        await Capture(view,Path.Combine(output,"glass_03_half.png"));
        win.Width=1440;win.Height=720;engine.SetViewport("full");await Task.Delay(350);
        await VerifyMapping(view,def,"full");
        await Capture(view,Path.Combine(output,"glass_04_wide.png"));
        win.Width=1280;win.Height=720;await Task.Delay(300);
        engine.SetLiveSurfaceCard("模式切换验证","文字卡仍保留自己的底色","本地验收");
        await Wait(async()=>{var s=await State(view);return Visible(s)&&s.GetProperty("kind").GetString()=="card";},"Card mode");
        Check((await Eval(view,"getComputedStyle(document.getElementById('live-surface-plane')).backgroundColor")).GetString()=="rgb(16, 29, 38)",
            "Opaque card retains its original backing after glass widget");
        engine.SetLiveSurfaceWidget();
        await Wait(async()=>{var s=await State(view);return Visible(s)&&s.GetProperty("kind").GetString()=="widget";},"Glass widget restored");
        await Capture(view,Path.Combine(output,"glass_05_final.png"));
        Check((await Eval(view,"getComputedStyle(document.getElementById('live-surface-plane')).backgroundColor")).GetString()=="rgba(0, 0, 0, 0)",
            "Returning widget restores glass transparency");
    }
}
