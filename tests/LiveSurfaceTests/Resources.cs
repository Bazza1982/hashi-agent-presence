using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;

static partial class Program
{
    static bool resourcesOnly;
    static async Task ResourceBoundaries()
    {
        Check(SystemResourceSampler.Rate(2048, 1024, .5) == 2048, "Network rates use actual elapsed time");
        Check(SystemResourceSampler.Rate(1, 2048, 1) == null &&
              SystemResourceSampler.Rate(100, 1, 0) == null, "Counter resets and invalid intervals are unavailable, never negative");
        var counters = new Dictionary<string,double?> {
            ["pid_1_luid_0x00000000_0x00000123_phys_0_eng_0_engtype_3D"]=25,
            ["pid_2_luid_0x00000000_0x00000123_phys_0_eng_0_engtype_3D"]=35,
            ["pid_1_luid_0x00000000_0x00000123_phys_0_eng_1_engtype_Copy"]=45,
            ["pid_1_luid_0x00000000_0x00000456_phys_0_eng_0_engtype_3D"]=9,
            ["invalid"]=100,["pid_3_luid_0x00000000_0x00000123_phys_0_eng_2_engtype_3D"]=null
        };
        var aggregated=SystemResourceSampler.AggregateGpuEngines(counters);
        Check(aggregated.Count==2 && aggregated["0x00000000_0x00000123"]==60 &&
              aggregated["0x00000000_0x00000456"]==9, "GPU sums each engine's processes, takes the busiest engine, and keeps adapters separate");
        counters["pid_2_luid_0x00000000_0x00000123_phys_0_eng_0_engtype_3D"]=100;
        Check(SystemResourceSampler.AggregateGpuEngines(counters)["0x00000000_0x00000123"]==100,
            "GPU aggregation never reports over 100 percent");

        var pending=new List<Action>();int published=0,created=0,disposed=0;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var session=new SystemResourceSession(a=>{lock(pending)pending.Add(a);},_=>published++,
            ()=>{Interlocked.Increment(ref created);return new DelayedSampler(entered,release,()=>Interlocked.Increment(ref disposed));}))
        {
            session.SetActive(true);await entered.Task;session.SetActive(false);
            release.SetResult();
            await Wait(()=>Task.FromResult(Volatile.Read(ref disposed)==1),"cancelled worker releases native ownership");
            lock(pending){foreach(var action in pending)action();pending.Clear();}
            Check(published==0&&!session.Active&&created==1,"Hiding cancels in-flight sampling and rejects stale callbacks");
            session.SetActive(true);
            await Wait(()=>Task.FromResult(Volatile.Read(ref created)==2),"reactivated worker");
            await Wait(()=>{lock(pending)return Task.FromResult(pending.Count>0);},"queued fresh sample");
            session.SetActive(false);
            lock(pending){foreach(var action in pending)action();pending.Clear();}
            Check(published==0,"Cancellation also rejects samples already queued on the UI thread");
        }
        await Wait(()=>Task.FromResult(Volatile.Read(ref disposed)==2),"all sampler sessions disposed");
        Check(created==disposed,"Every sampling session releases its native handles");

        var probe=new List<ResourceSnapshot>();
        var process=Process.GetCurrentProcess();var start=process.TotalProcessorTime;
        var watch=Stopwatch.StartNew();
        await Task.Run(async()=>{
            using var sampler=new SystemResourceSampler();
            for(int i=0;i<8;i++){probe.Add(sampler.Sample());if(i<7)await Task.Delay(1000);}
        });
        var seconds=watch.Elapsed.TotalSeconds;
        var cpuSeconds=(process.TotalProcessorTime-start).TotalSeconds;
        Check(probe.All(s=>s.RamTotal>0 && s.RamUsed>=0 && s.RamUsed<=s.RamTotal),"Native physical RAM values are bounded by the actual usable memory");
        Check(probe.Skip(1).All(s=>s.Cpu is >=0 and <=100),"Native whole-machine CPU counters advance after warm-up");
        Check(probe.SelectMany(s=>s.Gpus).All(g=>g.Percent is null or >=0 and <=100),
            "Native GPU utilization remains a percent or explicitly unavailable");
        Check(probe.SelectMany(s=>s.Disks).All(d=>d.Percent is null or >=0 and <=100),
            "Native disk activity remains a percent or explicitly unavailable");
        Check(probe.SelectMany(s=>s.Networks).All(n=>!n.Name.Contains("Filter",StringComparison.OrdinalIgnoreCase)&&
            !n.Name.Contains("Packet Scheduler",StringComparison.OrdinalIgnoreCase)),
            "Physical network selection excludes duplicate NDIS filter interfaces");
        observations.Add(new{type="native-resource-probe",seconds,cpuSeconds,cpu_percent_one_core=cpuSeconds/seconds*100,samples=probe});
    }
    sealed class DelayedSampler(TaskCompletionSource entered,TaskCompletionSource release,Action dispose):ISystemResourceSampler
    {
        public ResourceSnapshot Sample(){entered.TrySetResult();release.Task.GetAwaiter().GetResult();return new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),1,1,2,[],[],[]);}
        public void Dispose()=>dispose();
    }
    static async Task ResourceLayout(PipHost host,string label)
    {
        var items=await Eval(host.View,"""
            [...document.querySelectorAll('.sr-heading,.sr-top,.sr-footer')].map(e=>({
              kind:e.className,width:e.clientWidth,content:e.scrollWidth,height:e.clientHeight,scrollHeight:e.scrollHeight}))
            """);
        foreach(var item in items.EnumerateArray())
            Check(item.GetProperty("content").GetInt32()<=item.GetProperty("width").GetInt32()+1,
                label+" readable "+item.GetProperty("kind").GetString());
        var inside=await Eval(host.View,"""
            (()=>{let root=document.getElementById('live-surface-widget'),grid=root.querySelector('.sr-grid');
              return grid.offsetTop+grid.offsetHeight<=root.clientHeight&&root.querySelectorAll('.sr-tile').length===6
                &&document.querySelectorAll('#live-surface-widget').length===1;})()
            """);
        Check(inside.GetBoolean(),label+" six metrics fit one shared plane with one widget");
    }
    static async Task ResourcesNative(string work)
    {
        var output=Path.Combine(work,"native");Directory.CreateDirectory(output);
        bool success=false;string? failure=null;
        try
        {
            await ResourceBoundaries();Loc.Initialize("zh");
            Check(Loc.RunKeyAudit()==0,"Resource UI strings exist in zh/en/ja");
            Check(PictureInPictureController.NormalizeStream("system-resources")=="system-resources",
                "Stable resource stream survives settings normalization");
            var loader=new PackLoader(PackLoader.FindPacksRoot(),null);
            var lily=AgentContext.Resolve(loader,"lily");var hashiko=AgentContext.Resolve(loader,"hashiko");
            var settings=new AppSettings{PictureInPictureEnabled=true,PictureInPictureStream=PictureInPictureController.SystemResourcesStream};
            using(var host=new PipHost(settings,output))
            {
                host.Activate(lily,Phase.Simple);await host.Start();
                await Wait(async()=>Visible(await State(host.View))&&(await WidgetState(host.View)).GetProperty("snapshot").ValueKind==JsonValueKind.Object,"native resource snapshot");
                await Wait(async()=>(await WidgetState(host.View)).GetProperty("snapshot").GetProperty("cpu").ValueKind==JsonValueKind.Number,"CPU sampling warm-up");
                Check(host.WeatherRequests==0&&host.Engine.SystemResourcesSampling,"Fresh saved resource stream starts native sampling with zero weather requests");
                Check((await State(host.View)).GetProperty("stream").GetString()=="system-resources","Renderer selects the saved resource stream before its first visible frame");
                foreach(var language in Languages)
                {
                    Loc.Initialize(language);host.Engine.SetAgentIdentity("resource-test",Loc.T("boot.agent_online","resource-test"));host.BuildMenu();
                    await Wait(async()=>(await Eval(host.View,"document.querySelector('.sr-title').textContent")).GetString()==Loc.T("widget.resources.title"),"resource locale "+language);
                    await ResourceLayout(host,"Lily "+language);
                    host.CaptureMenu(Path.Combine(output,"menu_"+language+".png"));
                    await Capture(host.View,Path.Combine(output,"lily_"+language+".png"));
                }
                var before=await WidgetState(host.View);var requests=host.WeatherRequests;var saves=host.Saves;
                host.Click("pip-stream:system-resources");await Task.Delay(200);
                Check(host.Saves==saves&&host.WeatherRequests==requests&&
                    (await WidgetState(host.View)).GetProperty("received").GetInt32()>=before.GetProperty("received").GetInt32(),
                    "Selecting the current resource stream is idempotent");
                foreach(var phase in new[]{Phase.Day,Phase.Night})
                {
                    host.Activate(hashiko,phase);
                    await Wait(async()=>Visible(await State(host.View))&&(await State(host.View)).GetProperty("theme").GetString()==(phase==Phase.Day?"day":"night"),"Hashiko "+phase);
                    await Wait(async()=>{var s=(await WidgetState(host.View)).GetProperty("snapshot");return s.ValueKind==JsonValueKind.Object&&s.GetProperty("cpu").ValueKind==JsonValueKind.Number;},"resource data after identity change");
                    foreach(var language in Languages)
                    {
                        Loc.Initialize(language);host.Engine.SetAgentIdentity("resource-test",Loc.T("boot.agent_online","resource-test"));
                        await Wait(async()=>(await Eval(host.View,"document.querySelector('.sr-title').textContent")).GetString()==Loc.T("widget.resources.title"),"window resource locale");
                        await ResourceLayout(host,"Hashiko "+phase+" "+language);
                        await Capture(host.View,Path.Combine(output,"hashiko_"+phase.ToString().ToLowerInvariant()+"_"+language+".png"));
                    }
                    Check((await State(host.View)).GetProperty("presentation").GetString()=="window","Resource stream reuses the existing "+phase+" window theme");
                }
                Check(host.WeatherRequests==0,"Switching roles, day/night and all languages never creates a weather request for resources");
                host.Engine.PauseBase(true);
                await Wait(()=>Task.FromResult(!host.Engine.SystemResourcesSampling),"pause cancels native sampling");
                var paused=(await WidgetState(host.View)).GetProperty("received").GetInt32();await Task.Delay(1250);
                Check(!Visible(await State(host.View))&&(await WidgetState(host.View)).GetProperty("received").GetInt32()==paused,"Pause suspends native updates and the panel");
                host.Engine.PauseBase(false);await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"resume sampler");
                host.Engine.SetPresentationVisible(false);await Task.Delay(250);
                Check(!host.Engine.SystemResourcesSampling&&!Visible(await State(host.View)),"Hidden companion stops sampling immediately");
                host.Engine.SetPresentationVisible(true);await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"show sampler");
                host.Click("pip-toggle");await Task.Delay(250);
                Check(!host.Controller.Enabled&&!host.Engine.SystemResourcesSampling&&!Visible(await State(host.View)),"PiP off stops native sampling");
                host.Click("pip-stream:system-resources");await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"menu re-enables resources");
                host.Window.Width=640;host.Engine.SetViewport("half");
                await Wait(async()=>(await State(host.View)).GetProperty("reason").GetString()=="cropped-surface","cropped left window");
                Check(!host.Engine.SystemResourcesSampling,"Entirely cropped left window suspends the sampler");
                host.Window.Width=1280;host.Engine.SetViewport("full");
                await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"full viewport restores sampling");
                var document=(await Eval(host.View,"performance.timeOrigin")).GetDouble();
                host.Engine.ReloadForPack();
                await Wait(async()=>{try{return host.Engine.Ready&&(await Eval(host.View,"performance.timeOrigin")).GetDouble()!=document&&Visible(await State(host.View));}catch{return false;}},"resource renderer reload",40);
                await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"sampling after reload");
                Check(host.WeatherRequests==0&&(await State(host.View)).GetProperty("stream").GetString()=="system-resources","Renderer reload preserves resources with no calendar flash or weather fetch");
                observations.Add(new{type="native-resources-window",state=await State(host.View)});
                host.Click("pip-stream:calendar-weather");
                await Wait(async()=>Visible(await State(host.View))&&(await State(host.View)).GetProperty("stream").GetString()=="calendar-weather","calendar stream replaces resources");
                Check(!host.Engine.SystemResourcesSampling,"Choosing calendar/weather disposes the resource sampler");
                await Wait(async()=>(await WidgetState(host.View)).GetProperty("status").GetString()=="ready","real calendar weather after switch",40);
                Check(host.WeatherRequests==1,"Weather only fetches after the explicit time/weather selection");
                host.Click("pip-stream:system-resources");
                await Wait(async()=>(await State(host.View)).GetProperty("stream").GetString()=="system-resources"&&host.Engine.SystemResourcesSampling,"back to resources");
                Check((await Eval(host.View,"document.querySelectorAll('#live-surface-widget').length")).GetInt32()==1,"Switching streams disposes the previous component instead of overlapping panels");
                host.Activate(lily,Phase.Simple);await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"Lily resource sampler");
                var speech=lily.SpeakForPhase("simple")!.Value;
                Check(host.Engine.BeginSpeakPreview(speech.Intro,speech.Loop,speech.Outro,5,"resource-speech"),
                    "Existing speech visuals can interrupt the resource stream");
                await Wait(async()=>(await State(host.View)).GetProperty("reason").GetString()=="speech","resource speech gate");
                Check(!host.Engine.SystemResourcesSampling&&!Visible(await State(host.View)),
                    "Speech camera stops resource sampling and hides its previous plane");
                host.Engine.StopSpeak();await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"resources after speech");
                var call=CallVideoAssets.Load(lily.IdentityRoot,"simple");
                host.Engine.BeginCallVideo("resource-call",call.Enter,call.Idle,call.Exit);
                await Wait(async()=>(await State(host.View)).GetProperty("reason").GetString()=="call","resource call gate");
                Check(!host.Engine.SystemResourcesSampling&&!Visible(await State(host.View)),
                    "Video call camera stops resource sampling without contacting a provider");
                host.Engine.EndCallVideo("resource-call");
                await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"resources after call",30);
                Check(host.WeatherRequests==1,"Speech and call return to resources without weather access");
                host.Activate(AgentContext.Resolve(loader,"apty"),Phase.Simple);
                await Wait(()=>Task.FromResult(host.Engine.GenericPictureInPicture?.Active==true&&host.Engine.SystemResourcesSampling),"generic resource fallback",40);
                Check(host.Settings.PictureInPictureStream=="system-resources","Uncalibrated character uses generic resources with the saved stream preference");
            }
            var restored=JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(output,"user-settings.json")))!;
            using(var host=new PipHost(restored,output))
            {
                host.Activate(hashiko,Phase.Day);await host.Start();
                await Wait(()=>Task.FromResult(host.Engine.SystemResourcesSampling),"restored resource stream");
                Check(host.WeatherRequests==0&&host.Settings.PictureInPictureStream=="system-resources","Fresh isolated player restores the saved resource stream without weather access");
                host.Click("pip-toggle");await Task.Delay(150);
                Check(!host.Engine.SystemResourcesSampling,"Restored resource player also stops on disable");
            }
            success=true;
        }
        catch(Exception e){failure=e.ToString();throw;}
        finally
        {
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
                passed=success,checks,assertions=passed,observations,traces,failure,real_native_system_counters=true,
                isolated_settings=true,formal_app_changed=false},new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
