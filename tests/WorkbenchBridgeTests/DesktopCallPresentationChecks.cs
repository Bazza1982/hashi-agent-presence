using Hashiko.Presence;

internal static class DesktopCallPresentationChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool value, string why) { checks++; if (!value) throw new Exception(why); }
        var target = new DesktopTarget("TEST", "agent", "ses_primary", 2, 3);
        var phone = new DesktopMedia("TEST", "agent", "ses_primary", 2, "failed-phone", "phone", "connecting", true, false);
        var events = new List<string>();
        bool ready = true, assets = true;
        var presentation = new DesktopCallPresentation(
            media =>
            {
                events.Add("try:" + media.CallId);
                if (!ready) return DesktopVisualStart.Deferred;
                if (!assets) return DesktopVisualStart.Unavailable;
                events.Add("start:" + media.CallId);
                return DesktopVisualStart.Started;
            },
            (media, forced) => events.Add("stop:" + media.CallId + ":" + forced));
        var clock = DateTimeOffset.UtcNow;
        using var bridge = new WorkbenchBridge(() => clock);
        var view = new DesktopMediaView { NavigationTarget = target };
        void Project()
        {
            view.Update(bridge.MediaSnapshots(), bridge.UniqueBridge);
            presentation.Update(view.Call, bridge.Available("TEST"));
        }
        _ = bridge.PollAsync(new("owner", ["TEST"], phone));
        Project();
        Check(events.Count == 0, "provider authentication/connecting must not animate a connected Phone");
        bridge.Update(new("owner", ["TEST"], phone with { Active = false, Phase = "failed" }));
        Project();
        Check(events.Count == 0, "a rejected Phone never enters or returns");
        phone = phone with { CallId = "phone1", Phase = "active" };
        bridge.Update(new("owner", ["TEST"], phone));
        Project();
        Check(events.SequenceEqual(new[] { "try:phone1", "start:phone1" }),
            "a canonical Workbench-started Phone must animate without an AP dial receipt");
        bridge.Update(new("owner", ["TEST"], phone with { Muted = true }));
        Project(); Project();
        Check(events.Count == 2, "duplicate heartbeats and mute must not restart the departure");
        clock = clock.AddSeconds(26);
        Project();
        Check(events.Count == 2 && view.Call != null, "lease expiry is not call termination");
        _ = bridge.PollAsync(new("replacement", ["TEST"], phone with { AgentId = "foreign", Active = false }));
        Project();
        Check(events.Count == 2, "a foreign Agent cannot return another call's visual");
        bridge.Update(new("replacement", ["TEST"], phone with { SessionId = "other", Active = false }));
        Project();
        Check(events.Count == 2, "a stale Session cannot terminate an animation");
        bridge.Update(new("replacement", ["TEST"], phone with { Active = false, Phase = "ended" }));
        Project();
        Check(events.Last() == "stop:phone1:False", "exact confirmed release drives one normal return");
        Project();
        Check(events.Count == 3, "terminal retries do not repeat the return");

        events.Clear();
        var call = phone with { CallId = "call1", Transport = "call", Phase = "paused" };
        ready = false;
        presentation.Update(call, fresh: true);
        Check(events.SequenceEqual(new[] { "try:call1" }), "renderer startup may defer an already admitted Call");
        ready = true;
        presentation.Update(call, fresh: false);
        Check(events.Count == 1, "a deferred start still needs a fresh matching bridge");
        presentation.Update(call, fresh: true);
        Check(events.Last() == "start:call1", "the first ready tick starts the admitted Call");
        presentation.Update(call with { Phase = "speaking", Muted = true }, fresh: true);
        Check(events.Count == 3, "stage changes preserve one enter/idle sequence");
        presentation.Update(call with { Phase = "ending" }, fresh: true);
        Check(events.Count == 3, "an unconfirmed hangup keeps the current visual");
        presentation.Update(call, fresh: true, enabled: false);
        Check(events.Last() == "stop:call1:True", "pausing aborts only local visuals");
        presentation.Update(call, fresh: true);
        Check(events.Last() == "start:call1", "resume reprojects the same still-owned Call");
        presentation.Update(call with { Active = false, Phase = "ended" }, fresh: true);
        Check(events.Last() == "stop:call1:False", "an explicit terminal projection exits local visuals");

        foreach (var transport in new[] { "phone", "call" })
        {
            events.Clear();
            var active = phone with { Transport = transport };
            presentation.Update(active, true);
            presentation.Update(active, true, enabled: false);
            Check(events.Last() == "stop:phone1:True", "pause clears local presentation for " + transport);
            presentation.Update(active, true);
            Check(events.Count(x => x == "start:phone1") == 2, "resume must not lose " + transport + " visuals");
            presentation.Clear(true);
        }
        foreach (var changed in new[]
        {
            call with { CallId = "call2" }, call with { InstanceId = "OTHER" },
            call with { AgentId = "other" }, call with { SessionId = "other" },
            call with { ContextGeneration = 3 }, call with { Transport = "phone", Phase = "active" }
        })
        {
            events.Clear();
            presentation.Update(call, true);
            presentation.Update(changed, true);
            Check(events.IndexOf("stop:call1:False") < events.LastIndexOf("try:" + changed.CallId),
                "a changed call scope releases old presentation before the next start");
            presentation.Clear(true);
        }
        events.Clear(); assets = false;
        presentation.Update(call, true);
        presentation.Update(call, true);
        Check(events.SequenceEqual(new[] { "try:call1" }), "missing assets do not spin a failing renderer every heartbeat");
        presentation.Clear();
        Check(events.Count == 1, "a borrowed/unavailable visual is never ended by this projection");
        events.Clear(); assets = true;
        presentation.Update(call with { Phase = "connecting" }, true);
        presentation.Update(call with { Transport = "unknown" }, true);
        Check(events.Count == 0, "unknown or pre-admission phases cannot become connected visuals");
        return checks;
    }
}
