using System.Reflection;
using System.IO;
using System.Windows.Forms;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;

static class Program
{
    static int count;
    static void Check(bool ok, string message) { count++; if (!ok) throw new Exception(message); }
    static IEnumerable<ToolStripMenuItem> Walk(ToolStripItemCollection items)
    {
        foreach (var item in items.OfType<ToolStripMenuItem>())
        { yield return item; foreach (var child in Walk(item.DropDownItems)) yield return child; }
    }
    static ContextMenuStrip Menu(TrayIcon tray) => (ContextMenuStrip)typeof(TrayIcon)
        .GetField("_menu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tray)!;

    [STAThread]
    static void Main()
    {
        var phase = new PhaseEngine { SimpleMode = true };
        var day = TimeSpan.FromHours(6); var night = TimeSpan.FromHours(18);
        for (int h=0; h<48; h++)
        {
            var now = new DateTime(2026,10,23).AddHours(h);
            Check(phase.InitialFor(now,day,night)==Phase.Simple, "A simple pack never acquires day/night semantics");
            phase.Tick(now,day,night,out _);
            Check(phase.Effective==Phase.Simple, "Clock changes must preserve the fixed scene");
        }
        phase.BeginPreview(Phase.Simple);phase.EndPreview();
        Check(phase.Effective==Phase.Simple,"Ending a fixed-scene preview keeps simple mode");
        bool rejected=false;try { phase.BeginPreview(Phase.Night); }catch(InvalidOperationException){ rejected=true; }
        Check(rejected,"A day/night override is rejected in simple mode");
        phase.EndPreview();phase.SimpleMode=false;
        phase.Current=phase.InitialFor(new DateTime(2026,10,23,22,0,0),day,night);
        Check(phase.Effective==Phase.Night,"Switching back to a full pack restores its natural phase");

        var loader=new PackLoader();
        var lily=AgentContext.Resolve(loader,"lily");
        Check(lily.IsSimple && lily.Pack.Valid,"Lily resolves as an independent valid simple pack");
        Check(lily.BootGreetingSimple == "show_dress", "Lily enters with the supplied dress presentation");
        Check(lily.AllowedRoots.Count==1 && lily.AllowedRoots[0]==lily.IdentityRoot,"No Hashiko identity fallback in simple mode");
        Check(File.Exists(lily.SceneSimple)&&File.Exists(lily.StillSimple),"Own base loop and fallback image exist");
        Check(lily.SceneDay==""&&lily.SceneNight==""&&lily.SceneSunset==""&&lily.SceneSunrise=="","No fabricated day/night scene slots");
        Check(lily.SpeakForPhase("simple")!=null&&lily.SpeakForPhase("day")==null&&lily.SpeakForPhase("night")==null,"Speech uses the simple declaration only");
        var source=new PackSceneSource(lily);
        Check(source.GetScene(Phase.Simple)?.Exists==true&&source.GetStill(Phase.Simple)==lily.StillSimple,"Scene source resolves the simple slot");
        Check(source.GetScene(Phase.Day)?.Exists!=true,"Renderer slot reuse cannot expose a daytime identity");
        var assets=CallVideoAssets.Load(lily.IdentityRoot,"simple");
        var away=CallVideoAssets.Load(lily.IdentityRoot,"simple",away:true);
        Check(assets.Enter!=away.Enter&&assets.Idle!=away.Idle,"Video-camera and away-phone assets stay distinct");
        Check(assets.Reference.Length>0&&assets.Reference.Length<2*1024*1024,"AP supplies a bounded call reference");
        rejected=false;try { CallVideoAssets.Load(lily.IdentityRoot,"night"); }catch(KeyNotFoundException){rejected=true;}
        Check(rejected,"No silent day/night substitution in the call asset catalogue");

        var scheduler=new EventScheduler();
        scheduler.LoadManifests(lily.EventManifestPaths);scheduler.SetPhase("simple");
        var expectedPeriodic = new HashSet<string> { "smile", "show_dress", "drink_water", "stretch", "sigh",
            "drink_water_short", "adjust_hair", "check_phone", "take_notes" };
        Check(scheduler.LoadError==null&&scheduler.Definitions.Count==12,"All Lily event definitions load");
        Check(expectedPeriodic.SetEquals(scheduler.Definitions.Where(e=>e.Kind=="periodic").Select(e=>e.Id)),
            "All seven additions and the two original actions enter the random pool");
        Check(scheduler.Definitions.Count(e=>e.Kind=="conditional")==3,"Random and triggered events remain separate");

        var fired=new List<string>();scheduler.EventDue+=(e,c)=>fired.Add(e.Id);scheduler.SetFrequency(1);
        var origin=DateTime.Now; // SetFrequency schedules the first window from the current clock.
        for(int i=0;i<120;i++) scheduler.Tick(origin.AddMinutes(i));
        Check(fired.Count>0&&fired.All(id=>scheduler.Find(id)?.Kind=="periodic"),"Random windows never fire calls or input feedback");
        fired.Clear();Check(scheduler.Trigger("device.ptt_started")&&fired.Single()=="ptt_acknowledge","Recording starts the declared simple acknowledgement");
        scheduler.SetPhase("night");Check(!scheduler.Trigger("device.ptt_started"),"A simple event cannot bleed into a full-pack night phase");
        var hashiko=AgentContext.Resolve(loader,"hashiko");
        Check(!hashiko.IsSimple&&File.Exists(hashiko.SceneDay)&&File.Exists(hashiko.SceneNight),"Full pack assets remain available");
        Check(hashiko.BootGreetingDay == "smile_at_viewer" && hashiko.BootGreetingNight == "smile_at_viewer_night", "Hashiko keeps the existing phase-matched smile");
        var sunny = AgentContext.Resolve(loader, "sunny");
        Check(sunny.BootGreetingSimple == "blow_kiss", "Sunny enters with the supplied flying kiss");
        foreach (var fullPhase in new[] { "day", "night" })
        {
            var phone = CallVideoAssets.Load(hashiko.IdentityRoot, fullPhase, away: true);
            Check(File.Exists(phone.Enter) && File.Exists(phone.Idle) && File.Exists(phone.Exit), "Hashiko phone preview resolves all stages for " + fullPhase);
        }
        Check(lily.Location=="LILY_STUDY" && hashiko.Location=="SYD_HARBOUR_01","Character locations come from their own declarations");
        var legacyPack=new PackInfo{Id="legacy",Manifest=new PackManifest()};
        Check(legacyPack.ResolvedLocation=="PLANET_EARTH","Legacy packs have a neutral fallback");
        legacyPack.Manifest.Location="   ";
        Check(legacyPack.ResolvedLocation=="PLANET_EARTH","Blank location has a neutral fallback");
        legacyPack.Manifest.Location="  ROOM_A  ";
        Check(legacyPack.ResolvedLocation=="ROOM_A","Location whitespace is trimmed");
        var extension=new AgentContext{Pack=legacyPack,BasePack=hashiko.Pack};
        Check(extension.Location=="SYD_HARBOUR_01","An event extension keeps its base identity location");

        foreach(var lang in new[]{"zh","en","ja"})
        {
            Loc.Initialize(lang);Loc.MergePackStrings(null);
            var expectedLily=lang=="zh"?"小蕾":lang=="ja"?"つぼみ":"Lily";
            var expectedHashiko=lang=="zh"?"小能":lang=="ja"?"ハシコ":"Hashiko";
            Check(lily.DisplayName==expectedLily && hashiko.DisplayName==expectedHashiko,"Pack names follow the current UI language");
            Check(Loc.T("boot.agent_online",lily.DisplayName).Contains(expectedLily),"The boot label uses the same localized identity");
            using var tray=new TrayIcon();var commands=new List<string>();tray.Command+=commands.Add;
            var state=new TrayState { SimpleMode=true,CurrentPhase="simple",SpeakSimpleAvailable=true,
                CallSimpleAvailable=true,AwaySimpleAvailable=true,Events=scheduler.Definitions.Select(e=>
                new TrayEventItem{Id=e.Id,Label=e.DisplayLabel(),Kind=e.Kind,Phase=e.Phase,Condition=e.Condition}).ToList() };
            tray.Build(state);
            var all=Walk(Menu(tray).Items).ToArray();
            Check(!all.Any(x=>(string?)x.Tag is "preview-day" or "preview-night" or "preview-sunrise" or "preview-sunset"),"Simple menus contain no day/night controls");
            Check(all.Any(x=>(string?)x.Tag=="preview-simple-actions"),"Random events have their own category");
            Check(all.Single(x=>(string?)x.Tag=="preview-feedback").Text==Loc.T("menu.preview.category.feedback"),"Input feedback uses the shared category name");
            Check(all.Single(x=>(string?)x.Tag=="preview-base-loop").Enabled,"Base inspection does not select a sticky scene");
            var expected=new List<string>{"preview-speak:simple","event:ptt_acknowledge","preview-base-loop"};
            expected.AddRange(expectedPeriodic.Select(id=>"event:"+id));
            expected.AddRange(new[]{"full","enter","idle","exit"}.Select(part=>"preview-call:simple:"+part));
            expected.AddRange(new[]{"full","enter","idle","exit"}.Select(part=>"preview-away:simple:"+part));
            foreach(var tag in expected)
            {
                all.Single(x=>(string?)x.Tag==tag).PerformClick();
                Check(commands.Single()==tag,"A simple preview reaches its actual command owner: "+tag);commands.Clear();
            }
            Check(!all.Any(x=>(string?)x.Tag is "event:phone_leave" or "event:phone_return"),"Away preview cannot accidentally invoke a real call");
            state.CallVisualActive=true;state.CallPreviewActive=true;tray.Build(state);
            all=Walk(Menu(tray).Items).ToArray();
            Check(all.Single(x=>(string?)x.Tag=="preview-menu").Enabled,"The active preview keeps cancellation reachable");
            Check(!all.Single(x=>(string?)x.Tag=="preview-call").Enabled,"New previews cannot replace an active one");
            all.Single(x=>(string?)x.Tag=="preview-stop").PerformClick();
            Check(commands.Single()=="preview-stop","Cancellation is separate from hang-up");
        }
        Loc.Initialize("zh");
        Loc.MergePackStrings(new(){["zh"]=new(){["phase.day"]="temporary pack override"}});
        Check(Loc.T("phase.day")=="temporary pack override","A pack can supply its own strings");
        Loc.MergePackStrings(null);
        Check(Loc.T("phase.day")!="temporary pack override","Changing identities clears old strings");
        Check(Loc.RunKeyAudit()==0,"All UI languages have the same key set");
        Console.WriteLine($"Simple pack phase, identity, events, media and menus: {count} assertions passed.");
    }
}
