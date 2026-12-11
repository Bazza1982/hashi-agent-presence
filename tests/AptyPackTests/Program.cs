using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;

static class Program
{
    static int count;
    static void Check(bool ok,string why){count++;if(!ok)throw new Exception(why);}
    static IEnumerable<ToolStripMenuItem> Walk(ToolStripItemCollection items)
    {
        foreach(var item in items.OfType<ToolStripMenuItem>())
        {yield return item;foreach(var child in Walk(item.DropDownItems))yield return child;}
    }
    [STAThread]
    static int Main(string[] args)
    {
        var output=Path.GetFullPath("tmp/verification_20261025/apty_pack");
        Directory.CreateDirectory(output);
        var loader=new PackLoader();var ctx=AgentContext.Resolve(loader,"apty");
        Check(ctx.Pack.Valid&&ctx.IsSimple&&ctx.BasePack==null,"Standalone Apty loads");
        Check(ctx.AllowedRoots.Count==1&&ctx.AllowedRoots[0]==ctx.IdentityRoot,"Own character visuals");
        Check(ctx.Location=="APTY_LAB","Own depicted laboratory identity");
        Check(File.Exists(ctx.SceneSimple)&&File.Exists(ctx.StillSimple),"Own standby and fallback");
        Check(new[]{ctx.SceneDay,ctx.SceneNight,ctx.SceneSunrise,ctx.SceneSunset,
            ctx.SpeakDay,ctx.SpeakNight,ctx.SpeakSimple,ctx.BootGreetingDay,ctx.BootGreetingNight}
            .All(string.IsNullOrEmpty),"No fabricated reply or time-dependent scenes");
        Check(ctx.BootGreetingSimple=="greet","Entry selects the actual supplied greeting");
        var scenes=new PackSceneSource(ctx);
        Check(scenes.GetScene(Phase.Simple)?.Exists==true&&scenes.GetScene(Phase.Day)?.Exists!=true,
              "Fixed-scene source resolves without a daylight fallback");
        var scheduler=new EventScheduler();scheduler.LoadManifests(ctx.EventManifestPaths);scheduler.SetPhase("simple");
        Check(scheduler.LoadError==null&&scheduler.Definitions.Count==2,"Only supplied actions load");
        Check(scheduler.Definitions.Select(e=>e.Id).Order().SequenceEqual(new[]{"greet","jet_boost"}),"No other character actions");
        foreach(var e in scheduler.Definitions)
            Check(e.Kind=="periodic"&&e.Phase=="simple"&&e.Clips.Count==1&&!e.Clips[0].Loop&&
                  !e.Clips[0].EndHold&&File.Exists(e.Clips[0].Path),"Playable own one-shot: "+e.Id);
        int draws=0;
        scheduler.EventDue+=(e,c)=>{draws++;Check(e.Id is "greet" or "jet_boost","Normal scheduler uses Apty's pool");};
        scheduler.SetFrequency(1);
        var opportunity=DateTime.Now.AddMinutes(2);
        scheduler.IsBusy=()=>true;scheduler.Tick(opportunity);
        Check(draws==0,"Entry and busy playback block random interruption");
        scheduler.IsBusy=()=>false;scheduler.Tick(opportunity.AddSeconds(61));
        Check(draws==1,"A normal random opportunity can choose a supplied action");
        foreach(var away in new[]{false,true})
        {
            bool rejected=false;
            try{CallVideoAssets.Load(ctx.IdentityRoot,"simple",away:away);}
            catch(IOException){rejected=true;}
            Check(rejected,"Missing camera/phone has no borrowed visual assets");
        }
        var phases=new PhaseEngine{SimpleMode=true};
        Check(Enumerable.Range(0,24).All(h=>phases.InitialFor(new DateTime(2026,10,25,h,0,0),
              TimeSpan.FromHours(6),TimeSpan.FromHours(18))==Phase.Simple),"The clock keeps the fixed laboratory");
        var menus=new List<object>();
        foreach(var lang in new[]{"zh","en","ja"})
        {
            Loc.Initialize(lang);Loc.MergePackStrings(ctx.I18n);
            var name=lang=="zh"?"能仔":lang=="ja"?"アプティ":"Apty";
            Check(ctx.DisplayName==name,"Card identity: "+lang);
            using var tray=new TrayIcon();var commands=new List<string>();tray.Command+=commands.Add;
            tray.Build(new TrayState{SimpleMode=true,CurrentPhase="simple",
                Events=scheduler.Definitions.Select(e=>new TrayEventItem{
                    Id=e.Id,Label=e.DisplayLabel(),Kind=e.Kind,Phase=e.Phase,Condition=e.Condition}).ToList(),
                Packs=loader.Packs.Select(p=>new PackMenuItem{Id=p.Id,Name=p.DisplayName(),Active=p.Id=="apty"}).ToList()});
            var menu=(ContextMenuStrip)typeof(TrayIcon).GetField("_menu",BindingFlags.Instance|BindingFlags.NonPublic)!
                     .GetValue(tray)!;
            var items=Walk(menu.Items).ToArray();
            Check(items.Any(x=>x.Text==name&&x.Checked),"Localized active role is shown");
            Check(!items.Any(x=>((string?)x.Tag)?.StartsWith("preview-call:")==true||
                  ((string?)x.Tag)?.StartsWith("preview-away:")==true||
                  ((string?)x.Tag)?.StartsWith("preview-speak:")==true),"Unsupported capability entries absent");
            foreach(var tag in new[]{"preview-feedback","preview-voice","preview-day","preview-night","preview-sunrise","preview-sunset"})
                Check(!items.Any(x=>(string?)x.Tag==tag),"Absent material has no menu command: "+tag);
            var greet=lang=="zh"?"打招呼":lang=="ja"?"ごあいさつ":"Greeting";
            var jets=lang=="zh"?"加速喷气":lang=="ja"?"ジェット噴射":"Jet boost";
            Check(items.Single(x=>(string?)x.Tag=="event:greet").Text==greet&&
                  items.Single(x=>(string?)x.Tag=="event:jet_boost").Text==jets,"Both localized actions are selectable");
            foreach(var tag in new[]{"event:greet","event:jet_boost","preview-base-loop"})
            {
                items.Single(x=>(string?)x.Tag==tag).PerformClick();
                Check(commands.Count==1&&commands[0]==tag,"Existing command owner: "+tag);
                commands.Clear();
            }
            var preview=items.Single(x=>(string?)x.Tag=="preview-menu");
            Check(preview.DropDownItems.OfType<ToolStripMenuItem>().Count()==2,"Only standby and supplied-action categories");
            menus.Add(new{language=lang,name=ctx.DisplayName,
                      preview=Walk(preview.DropDownItems).Select(x=>new{x.Text,x.Tag}).ToArray()});
        }
        foreach(var id in new[]{"apty","hashiko","pudding","apty"})
        {
            var next=AgentContext.Resolve(loader,id);scheduler.LoadManifests(next.EventManifestPaths);
            Check(next.Pack.Id==id&&scheduler.LoadError==null,"Hot identity resolver: "+id);
            if(id=="apty")Check(scheduler.Definitions.Count==2&&next.BootGreetingSimple=="greet"&&
                               next.SpeakForPhase("simple")==null,"Old events and reply visuals cannot leak into Apty");
        }
        Loc.MergePackStrings(null);Loc.Initialize("zh");
        File.WriteAllText(Path.Combine(output,"pack_tests.json"),JsonSerializer.Serialize(
            new{passed=true,assertions=count,randomDraws=draws,menus},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Apty runtime, scheduler and three-language menus: {count} assertions passed.");
        return args.Contains("--native")?GreetingPlayback.Run(output):0;
    }
}
