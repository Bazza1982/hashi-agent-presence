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
    static void Check(bool ok, string why) { count++; if (!ok) throw new Exception(why); }
    static IEnumerable<ToolStripMenuItem> Walk(ToolStripItemCollection items)
    {
        foreach (var item in items.OfType<ToolStripMenuItem>())
        { yield return item; foreach (var child in Walk(item.DropDownItems)) yield return child; }
    }
    [STAThread]
    static void Main(string[] args)
    {
        var loader = new PackLoader();
        var ctx = AgentContext.Resolve(loader, "pudding");
        Check(ctx.Pack.Valid && ctx.IsSimple && ctx.BasePack == null, "Standalone simple pack loads");
        Check(!ctx.VideoTtsSupported,
            "A non-human character explicitly disables human-face VideoTTS");
        Check(new PackManifest().VideoTtsSupported,
            "Existing packs remain VideoTTS-capable when the declaration is absent");
        Check(AgentContext.Resolve(loader, "hashiko").VideoTtsSupported,
            "An existing human pack keeps VideoTTS without a new declaration");
        if (args.Contains("--video-tts-capability"))
        { Console.WriteLine($"Pudding VideoTTS capability: {count} assertions passed."); return; }
        Check(ctx.AllowedRoots.Count == 1 && ctx.AllowedRoots[0] == ctx.IdentityRoot,
            "No cross-character visual fallback");
        Check(ctx.Location == "PLANET_EARTH", "No invented character location");
        Check(File.Exists(ctx.SceneSimple) && File.Exists(ctx.StillSimple), "Own loop and fallback");
        Check(new[] {ctx.SceneDay,ctx.SceneNight,ctx.SceneSunrise,ctx.SceneSunset,
                     ctx.SpeakDay,ctx.SpeakNight,ctx.SpeakSimple,
                     ctx.BootGreetingDay,ctx.BootGreetingNight}.All(string.IsNullOrEmpty),
              "No invented time-dependent scene or reply animation");
        Check(ctx.BootGreetingSimple=="greet", "Startup and pack switching select the supplied greeting");
        var scenes = new PackSceneSource(ctx);
        Check(scenes.GetScene(Phase.Simple)?.Exists == true, "Simple renderer source resolves");
        Check(scenes.GetScene(Phase.Day)?.Exists != true &&
              scenes.GetScene(Phase.Night)?.Exists != true, "No day/night aliases");
        var scheduler = new EventScheduler();
        scheduler.LoadManifests(ctx.EventManifestPaths);
        scheduler.SetPhase("simple");
        Check(scheduler.LoadError == null && scheduler.Definitions.Count == 1, "Only one supplied periodic action");
        var greeting=scheduler.Definitions.Single();
        Check(greeting.Id=="greet" && greeting.Kind=="periodic" && greeting.Phase=="simple",
              "The greeting belongs to the actual simple random pool");
        Check(greeting.Clips.Count==1 && !greeting.Clips[0].Loop && !greeting.Clips[0].EndHold &&
              File.Exists(greeting.Clips[0].Path), "The shared boot clip is a valid complete one-shot");
        var randomDraws=0;
        scheduler.EventDue+=(definition,clip)=>{
            randomDraws++;Check(definition.Id=="greet"&&clip.Path==greeting.Clips[0].Path,
                                "The random scheduler chooses the actual greeting clip");
        };
        scheduler.SetFrequency(1);
        var opportunity=DateTime.Now.AddMinutes(2);
        scheduler.IsBusy=()=>true;scheduler.Tick(opportunity);
        Check(randomDraws==0,"An active entry action blocks random interruption");
        scheduler.IsBusy=()=>false;scheduler.Tick(opportunity.AddSeconds(61));
        Check(randomDraws==1,"The greeting can fire through normal random scheduling");
        scheduler.Tick(opportunity.AddSeconds(122));
        Check(randomDraws==1,"Greeting cooldown prevents an immediate random repeat");
        scheduler.Tick(opportunity.AddMinutes(32));
        Check(randomDraws==2,"The greeting re-enters the random pool after cooldown");
        var call = CallVideoAssets.Load(ctx.IdentityRoot,"simple");
        Check(File.Exists(call.Enter) && File.Exists(call.Idle) && File.Exists(call.Exit),
              "Actual enter, idle and return assets load through runtime hash verification");
        Check(call.Reference.Length > 0 && call.Reference.Length < 2*1024*1024, "Bounded own camera reference");
        bool rejected=false;
        try { CallVideoAssets.Load(ctx.IdentityRoot,"simple",away:true); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { rejected=true; }
        Check(rejected, "Unsupported phone has no fallback assets");
        rejected=false;
        try { CallVideoAssets.Load(ctx.IdentityRoot,"night"); }
        catch (KeyNotFoundException) { rejected=true; }
        Check(rejected, "Camera catalogue cannot silently select a night variant");
        var phases=new PhaseEngine { SimpleMode=true };
        for(int h=0;h<24;h++)
            Check(phases.InitialFor(new DateTime(2026,10,25,h,0,0),TimeSpan.FromHours(6),
                  TimeSpan.FromHours(18)) == Phase.Simple, "Clock cannot change the cat's scene");
        var evidence=new List<object>();
        foreach(var lang in new[]{"zh","en","ja"})
        {
            Loc.Initialize(lang);
            Loc.MergePackStrings(ctx.I18n);
            var expected=lang=="zh"?"布丁":lang=="ja"?"プリン":"Pudding";
            Check(ctx.DisplayName==expected, "Localized identity: "+lang);
            using var tray=new TrayIcon();
            var commands=new List<string>();tray.Command+=commands.Add;
            tray.Build(new TrayState {
                SimpleMode=true, CurrentPhase="simple",CallSimpleAvailable=true,
                Events=scheduler.Definitions.Select(e=>new TrayEventItem {
                    Id=e.Id,Label=e.DisplayLabel(),Kind=e.Kind,Phase=e.Phase,Condition=e.Condition}).ToList(),
                Packs=loader.Packs.Select(x=>new PackMenuItem {
                    Id=x.Id,Name=x.DisplayName(),Active=x.Id=="pudding"}).ToList()
            });
            var menu=(ContextMenuStrip)typeof(TrayIcon).GetField("_menu",
                      BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(tray)!;
            var items=Walk(menu.Items).ToArray();
            foreach(var tag in new[]{"preview-away","preview-feedback",
                                     "preview-voice","preview-day","preview-night",
                                     "preview-sunrise","preview-sunset"})
                Check(!items.Any(x=>(string?)x.Tag==tag), "Absent capability stays out of menu: "+tag);
            var preview=items.Single(x=>(string?)x.Tag=="preview-menu");
            Check(preview.DropDownItems.OfType<ToolStripMenuItem>().Count()==3,
                  "Preview contains base loop, greeting actions and camera call");
            var label=lang=="zh"?"打招呼":lang=="ja"?"ごあいさつ":"Greeting";
            Check(items.Single(x=>(string?)x.Tag=="event:greet").Text==label,
                  "The supplied greeting is selectable in the current UI language");
            Check(items.Any(x=>x.Text==expected && x.Checked),"Active localized pack is visible");
            foreach(var tag in new[]{"event:greet","preview-base-loop","preview-call:simple:full",
                                      "preview-call:simple:enter","preview-call:simple:idle",
                                      "preview-call:simple:exit"})
            {
                items.Single(x=>(string?)x.Tag==tag).PerformClick();
                Check(commands.Count==1 && commands[0]==tag, "Real preview command owner: "+tag);
                commands.Clear();
            }
            evidence.Add(new {language=lang, name=ctx.DisplayName,
                preview=Walk(preview.DropDownItems).Select(x=>new{x.Text,x.Tag}).ToArray()});
        }
        // Identity transitions use the shared resolver without leaking former events or visuals.
        foreach(var id in new[]{"pudding","hashiko","sunny","pudding"})
        {
            var next=AgentContext.Resolve(loader,id);
            scheduler.LoadManifests(next.EventManifestPaths);
            Check(next.Pack.Id==id && scheduler.LoadError==null, "Role transition: "+id);
            if(id=="pudding") Check(scheduler.Definitions.Count==1 &&
                                   scheduler.Definitions.Single().Id=="greet" && next.SpeakForPhase("simple")==null,
                                   "Old events and speech visuals cannot leak into Pudding");
        }
        Loc.MergePackStrings(null);
        Loc.Initialize("zh");
        var outPath=Path.Combine(Environment.CurrentDirectory,
                       "tmp/verification_20261025/pudding_greeting/pack_tests.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath,JsonSerializer.Serialize(new{passed=true,assertions=count,randomDraws,menus=evidence},
                           new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Pudding runtime resolution, capabilities and localized menus: {count} assertions passed.");
        if (args.Contains("--native"))
            Environment.ExitCode=NativePlayback.Run(ctx.IdentityRoot,Path.GetDirectoryName(outPath)!);
        if (args.Contains("--greeting-native"))
            Environment.ExitCode=GreetingPlayback.Run(Path.GetDirectoryName(outPath)!);
    }
}
