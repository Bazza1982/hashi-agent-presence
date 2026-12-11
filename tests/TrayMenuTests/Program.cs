using System.Reflection;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;
using Hashiko;
using Hashiko.Presence;

internal static class Program
{
    private static int assertions;
    private static void Check(bool value, string message)
    {
        assertions++;
        if (!value) throw new InvalidOperationException(message);
    }
    private static ToolStripMenuItem Item(ToolStripItemCollection items, string tag) =>
        items.OfType<ToolStripMenuItem>().SingleOrDefault(x => (string?)x.Tag == tag)
        ?? throw new InvalidOperationException("Missing menu item: " + tag);
    private static IEnumerable<ToolStripMenuItem> Walk(ToolStripItemCollection items)
    {
        foreach (var item in items.OfType<ToolStripMenuItem>())
        {
            yield return item;
            foreach (var child in Walk(item.DropDownItems)) yield return child;
        }
    }
    private static TrayState State(string phase) => new()
    {
        CurrentPhase = phase, PhaseText = phase, AudioEnabled = true,
        AudioDeviceName = "test-output", SpeakDayAvailable = true, SpeakNightAvailable = true,
        CallDayAvailable = true, CallNightAvailable = true,
        Events = new()
        {
            new() { Id = "day-action", Label = "day", Phase = "day", Kind = "periodic" },
            new() { Id = "night-action", Label = "night", Phase = "night", Kind = "periodic" },
            new() { Id = "night-ptt", Label = "ptt", Phase = "night", Kind = "conditional", Condition = "device.ptt_started" },
            new() { Id = "call-day", Label = "call day", Phase = "day", Kind = "conditional", Condition = "call.video_incoming" },
            new() { Id = "call-night", Label = "call night", Phase = "night", Kind = "conditional", Condition = "call.video_incoming" },
            new() { Id = "return", Label = "return", Phase = "day", Kind = "conditional", Condition = "call.hold_released" },
            new() { Id = "future", Label = "future action", Phase = "day", Kind = "conditional", Condition = "desktop.unlocked" },
            new() { Id = "invalid", Label = "invalid", Phase = "day", Kind = "conditional", Condition = "" }
        }
    };
    private static ContextMenuStrip Menu(TrayIcon tray) =>
        (ContextMenuStrip)typeof(TrayIcon).GetField("_menu", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(tray)!;

    [STAThread]
    private static void Main()
    {
        CheckPhaseTransitions();
        Check(Loc.RunKeyAudit() == 0, "All locale keys must remain complete");
        foreach (var lang in new[] { "zh", "en", "ja" })
        {
            Loc.Initialize(lang);
            CheckDeviceSizeMenu();
            using var tray = new TrayIcon();
            var commands = new List<string>();
            tray.Command += commands.Add;
            foreach (var phase in new[] { "day", "night", "" })
            {
                var state = State(phase);
                tray.Build(state);
                var menu = Menu(tray);
                var scene = Item(menu.Items, "scene-menu");
                var auto = Item(scene.DropDownItems, "preview-auto");
                Check(auto.Checked && !auto.Enabled, "Current auto scene must be checked and inert");
                auto.PerformClick();
                Check(commands.Count == 0, "Current scene must not restart");
                var preview = Item(menu.Items, "preview-menu");
                var groups = preview.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
                Check(groups.Select(x => (string?)x.Tag).SequenceEqual(new[]
                {
                    "preview-day-actions", "preview-night-actions", "preview-voice", "preview-feedback", "preview-call"
                }), "Preview groups separate idle actions, speech, input feedback and calls");
                Check(!Walk(menu.Items).Any(x => (string?)x.Tag == "advanced-menu"), "Advanced must disappear");
                var day = groups[0]; var night = groups[1]; var voice = groups[2]; var feedback = groups[3]; var calls = groups[4];
                Check(day.Checked == (phase == "day") && night.Checked == (phase == "night"),
                    "Current-period marker must not move or disable the groups");
                Check(groups.All(g => g.Enabled), "Manual previews remain accessible in either phase");
                Check(day.DropDownItems.OfType<ToolStripMenuItem>().Select(x => (string?)x.Tag)
                    .SequenceEqual(new[] { "event:day-action", "preview-sunrise" }), "Sunrise belongs inside Day");
                Check(night.DropDownItems.OfType<ToolStripMenuItem>().Select(x => (string?)x.Tag)
                    .SequenceEqual(new[] { "event:night-action", "preview-sunset" }), "Sunset belongs inside Night");
                Check(!preview.DropDownItems.OfType<ToolStripMenuItem>().Any(x => (string?)x.Tag == "preview-sunset"),
                    "Sunset must not occupy a fourth category");
                foreach (var group in new[] { day, night })
                {
                    var action = group.DropDownItems.OfType<ToolStripMenuItem>().First();
                    action.PerformClick();
                    Check(commands.Single() == (string)action.Tag!, "Periodic preview must keep its exact event command");
                    commands.Clear();
                }
                foreach (var tag in new[] { "preview-speak:day", "preview-speak:night", "event:night-ptt" })
                {
                    var action = Walk(preview.DropDownItems).Single(x => (string?)x.Tag == tag);
                    action.PerformClick();
                    Check(commands.Single() == tag, "Visual preview keeps its correct command owner: " + tag);
                    commands.Clear();
                }
                foreach (var callPhase in new[] { "day", "night" })
                {
                    var callGroup = Item(calls.DropDownItems, "preview-call:" + callPhase);
                    var commandsExpected = new[] { "full", "enter", "idle", "exit" }
                        .Select(part => "preview-call:" + callPhase + ":" + part).ToArray();
                    Check(callGroup.DropDownItems.OfType<ToolStripMenuItem>().Select(x => (string?)x.Tag)
                        .SequenceEqual(commandsExpected), "Each call phase exposes the full sequence and all three materials");
                    foreach (var tag in commandsExpected)
                    {
                        Item(callGroup.DropDownItems, tag).PerformClick();
                        Check(commands.Single() == tag, "Headset preview emits only its local visual command");
                        commands.Clear();
                    }
                }
                Check(!Walk(preview.DropDownItems).Any(x => (string?)x.Tag is
                    "debug-call" or "event:call-day" or "event:call-night" or "event:return" or "event:future" or "event:invalid"),
                    "Legacy call controls and unexplained/future conditions must not leak into preview");
                if (phase.Length > 0)
                {
                    state.PreviewPhase = phase;
                    tray.Build(state);
                    var selected = Item(Item(Menu(tray).Items, "scene-menu").DropDownItems, "preview-" + phase);
                    Check(selected.Checked && !selected.Enabled, "Selected scene must be inert");
                }
                state.CallPreviewActive = true; state.CallVisualActive = true;
                tray.Build(state);
                var activePreview = Item(Menu(tray).Items, "preview-menu");
                Check(activePreview.Enabled && !Item(activePreview.DropDownItems, "preview-call").Enabled,
                    "During a local call preview, new previews stay fenced but the preview menu stays reachable");
                Item(activePreview.DropDownItems, "preview-stop").PerformClick();
                Check(commands.Single() == "preview-stop", "Local preview cancellation does not emit a real hang-up");
                commands.Clear(); state.CallPreviewActive = false; state.CallVisualActive = false;
                foreach (var fence in new[] { "paused", "call", "return" })
                {
                    state.Paused = fence == "paused"; state.CallActive = fence == "call";
                    state.CallVisualActive = fence == "return";
                    tray.Build(state);
                    var fenced = Menu(tray);
                    Check(!Item(fenced.Items, "scene-menu").Enabled && !Item(fenced.Items, "preview-menu").Enabled,
                        fence + " must fence all previews");
                    foreach (var tag in new[] { "preview-day-actions", "preview-night-actions", "preview-voice", "preview-feedback", "preview-call" })
                        Check(!Item(Item(fenced.Items, "preview-menu").DropDownItems, tag).Enabled, fence + " group fence: " + tag);
                    commands.Clear();
                    Item(Item(Item(fenced.Items, "preview-menu").DropDownItems, "preview-voice").DropDownItems,
                        "preview-speak:day").PerformClick();
                    Check(commands.Count == 0, "Disabled conditional previews must not emit commands");
                    if (state.CallActive) Check(Item(fenced.Items, "hold-release").Enabled, "Call hang-up must remain reachable");
                }
            }
            CheckPartialCapabilities();
            CheckPictureInPictureMenu();
        }
        CheckConditionalScheduling();
        Console.WriteLine($"Tray categories and conditional scheduling: {assertions} assertions passed across zh/en/ja.");
    }

    private static void CheckDeviceSizeMenu()
    {
        using var tray = new TrayIcon();
        var commands = new List<string>(); tray.Command += commands.Add;
        tray.Build(new TrayState { DeviceSizePercent = 125 });
        var menu = Item(Menu(tray).Items, "device-size-menu");
        var slider = (TrackBar)menu.DropDownItems.OfType<ToolStripControlHost>().Single().Control;
        Check(slider.Minimum == 50 && slider.Maximum == 200 && slider.Value == 125,
            "size menu exposes the persisted 50-200 percent range");
        slider.Value = 150;
        Check(commands.SequenceEqual(new[] { "device-size:150" }), "size changes retain the shared settings command owner");
        Check(menu.DropDownItems.OfType<ToolStripLabel>().Single().Text == "150%",
            "slider immediately shows its current percentage");
    }

    private static void CheckPictureInPictureMenu()
    {
        using var tray = new TrayIcon();
        var commands = new List<string>(); tray.Command += commands.Add;
        var state = State("day");
        state.PictureInPictureStreams = new[] { new PictureInPictureStream(
            PictureInPictureController.CalendarWeatherStream, "menu.pip.calendar_weather"),
            new PictureInPictureStream(PictureInPictureController.SystemResourcesStream, "menu.pip.system_resources") };
        tray.Build(state);
        var menu = Menu(tray); var root = Item(menu.Items, "pip-menu");
        Check(root.Text == Loc.T("menu.pip"), "PiP menu follows the user language");
        Check(menu.Items.IndexOf(root) == menu.Items.IndexOf(Item(menu.Items, "scene-menu")) + 1 &&
            menu.Items.IndexOf(Item(menu.Items, "preview-menu")) == menu.Items.IndexOf(root) + 1,
            "PiP is placed between Scene and Preview as requested");
        Check(Item(root.DropDownItems, "pip-toggle").Checked, "Enabled preference has a check mark");
        Check(Item(root.DropDownItems, "pip-stream:calendar-weather").Checked,
            "Selected implemented stream has its own marker");
        Check(root.DropDownItems.OfType<ToolStripMenuItem>().Select(x => (string?)x.Tag)
            .SequenceEqual(new[] { "pip-toggle", "pip-stream:calendar-weather", "pip-stream:system-resources", "pip-location" }),
            "No unimplemented future stream placeholders are shown");
        Item(root.DropDownItems, "pip-toggle").PerformClick();
        Check(commands.SequenceEqual(new[] { "pip-toggle" }), "PiP switch emits its dedicated preference command");
        commands.Clear();
        state.PictureInPictureEnabled = false; state.Paused = true; state.CompanionVisible = false; state.CallActive = true;
        tray.Build(state); root = Item(Menu(tray).Items, "pip-menu");
        var toggle = Item(root.DropDownItems, "pip-toggle");
        Check(toggle.Enabled && !toggle.Checked, "PiP preferences remain editable while paused, hidden or calling");
        Item(root.DropDownItems, "pip-stream:calendar-weather").PerformClick();
        Check(commands.SequenceEqual(new[] { "pip-stream:calendar-weather" }),
            "Choosing a content stream emits its stable id");
        commands.Clear();
        state.PictureInPictureStreams = Array.Empty<PictureInPictureStream>();
        tray.Build(state); root = Item(Menu(tray).Items, "pip-menu");
        toggle = Item(root.DropDownItems, "pip-toggle");
        Check(!toggle.Enabled && !Item(root.DropDownItems, "pip-unavailable").Enabled,
            "Unsupported character explains why PiP controls are disabled");
        toggle.PerformClick();
        Check(commands.Count == 0, "Unsupported character cannot emit a no-op PiP toggle");
        Check(state.PictureInPictureStream == PictureInPictureController.CalendarWeatherStream,
            "Unavailable display does not clear the saved stream preference");
    }

    private static void CheckPartialCapabilities()
    {
        using var tray = new TrayIcon();
        var commands = new List<string>(); tray.Command += commands.Add;
        var state = new TrayState { SimpleMode = true, CurrentPhase = "simple" };
        tray.Build(state);
        var groups = Item(Menu(tray).Items, "preview-menu").DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        Check(groups.Length == 1 && (string?)groups[0].Tag == "preview-base-loop", "Missing capabilities leave no grey placeholder categories");
        groups[0].PerformClick(); Check(commands.Single() == "preview-base-loop", "Base inspection uses a bounded command, separate from scene pinning"); commands.Clear();
        state.SpeakSimpleAvailable = true; state.CallSimpleAvailable = true; state.AwaySimpleAvailable = true;
        state.Events.Add(new() { Id = "input", Phase = "simple", Kind = "conditional", Condition = "device.ptt_started" });
        state.Events.Add(new() { Id = "local-message", Phase = "simple", Kind = "conditional", Condition = "device.text_submitted" });
        state.Events.Add(new() { Id = "received-message", Phase = "simple", Kind = "conditional", Condition = "hashi.message_received" });
        tray.Build(state);
        var menu = Item(Menu(tray).Items, "preview-menu");
        Check(Item(menu.DropDownItems, "preview-feedback").Text == Loc.T("menu.preview.category.feedback"), "Full and simple packs share the input feedback name");
        Check(menu.DropDownItems.OfType<ToolStripMenuItem>().All(x => x.Enabled), "Provided capabilities remain enabled");
        var feedback = Item(menu.DropDownItems, "preview-feedback");
        foreach (var id in new[] { "local-message", "received-message" })
        {
            var action = Item(feedback.DropDownItems, "event:" + id);
            Check(action.Text == Loc.T("menu.preview.feedback.text"), "Both received-message contracts use the shared semantic label");
            action.PerformClick();
            Check(commands.Single() == "event:" + id, "Received-message preview keeps the pack's own event");
            commands.Clear();
        }
        state.CallActive = true; tray.Build(state);
        Check(!Item(Menu(tray).Items, "preview-menu").Enabled, "A real phone call still fences the preview menu");
        state = new TrayState { CurrentPhase = "day", AwayDayAvailable = true, AwayNightAvailable = true };
        tray.Build(state); menu = Item(Menu(tray).Items, "preview-menu");
        Check(!menu.DropDownItems.OfType<ToolStripMenuItem>().Any(x => (string?)x.Tag is "preview-voice" or "preview-feedback" or "preview-call"), "Empty optional categories are hidden in full packs too");
        var away = Item(menu.DropDownItems, "preview-away");
        foreach (var phase in new[] { "day", "night" })
        {
            var actions = Item(away.DropDownItems, "preview-away:" + phase).DropDownItems.OfType<ToolStripMenuItem>().ToArray();
            Check(actions.Select(x => (string?)x.Tag).SequenceEqual(new[] { "full", "enter", "idle", "exit" }.Select(p => "preview-away:" + phase + ":" + p)), "Phone previews expose all stages in both phases");
            actions[0].PerformClick(); Check(commands.Single() == "preview-away:" + phase + ":full", "Phone preview selects its own phase without placing a real call"); commands.Clear();
        }
    }

    private static void CheckPhaseTransitions()
    {
        var dayStart = TimeSpan.FromHours(7);
        var nightStart = TimeSpan.FromHours(18);
        var engine = new PhaseEngine { Current = Phase.Night };
        var morning = new DateTime(2026, 10, 24, 7, 0, 0);
        engine.Tick(morning, dayStart, nightStart, out var changed);
        Check(changed && engine.Current.ToString() == "Sunrise", "Night must enter sunrise at day_start");
        engine.Tick(morning.AddSeconds(1), dayStart, nightStart, out changed);
        Check(!changed && engine.Current.ToString() == "Sunrise", "Schedule ticks must let sunrise finish");
        var complete = typeof(PhaseEngine).GetMethod("SunriseCompleted");
        Check(complete != null, "Sunrise completion must be owned by the phase engine");
        complete!.Invoke(engine, null);
        Check(engine.Current == Phase.Day, "Sunrise completion must enter Day");
        engine.Tick(morning.AddMinutes(1), dayStart, nightStart, out changed);
        Check(!changed && engine.Current == Phase.Day, "Sunrise must not repeat");
        complete.Invoke(engine, null);
        Check(engine.Current == Phase.Day, "Late duplicate completion must be inert");
        Check(engine.InitialFor(morning, dayStart, nightStart) == Phase.Day, "Daytime boot must start Day");
        engine.Tick(morning.Date.AddHours(18), dayStart, nightStart, out changed);
        Check(changed && engine.Current == Phase.Sunset, "Sunset must remain intact");
        engine.SunsetCompleted();
        Check(engine.Current == Phase.Night, "Sunset must finish Night");
        engine.BeginPreview(Phase.Day);
        engine.Tick(morning.Date.AddHours(23), dayStart, nightStart, out changed);
        Check(!changed && engine.Effective == Phase.Day, "Preview must stay explicit");
        engine.EndPreview();
        engine.Current = engine.InitialFor(morning.Date.AddHours(23), dayStart, nightStart);
        Check(engine.Current == Phase.Night, "Returning to auto must use the schedule");
    }

    private static void CheckConditionalScheduling()
    {
        var dir = Path.Combine(Environment.CurrentDirectory, "tmp", "verification_20261023", "menu_categories");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "scheduler_fixture.json");
        EventDefinition Definition(string id, string kind, string condition) => new()
        {
            Id = id, Phase = "day", Kind = kind, Condition = condition,
            MinIntervalSeconds = 0, CooldownSeconds = 0,
            Clips = new() { new() { Id = "main", Path = "synthetic-not-a-playback-test.mp4" } }
        };
        File.WriteAllText(path, JsonSerializer.Serialize(new EventManifest
        {
            Events = new()
            {
                Definition("random", "periodic", ""),
                Definition("future", "conditional", "desktop.unlocked"),
                Definition("missing", "conditional", " ")
            }
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }));
        var scheduler = new EventScheduler();
        scheduler.LoadManifest(path);
        Check(scheduler.Find("missing") == null, "A conditional action must declare a nonempty trigger");
        Check(scheduler.Find("future") != null, "New non-voice trigger declarations must be retained");
        var fired = new List<string>();
        scheduler.EventDue += (d, _) => fired.Add(d.Id);
        scheduler.SetPhase("day"); scheduler.SetFrequency(1);
        scheduler.Tick(DateTime.Now.AddMinutes(2));
        Check(fired.SequenceEqual(new[] { "random" }), "Conditional actions must never enter random scheduling");
        fired.Clear();
        Check(!scheduler.Trigger("unrelated.signal") && fired.Count == 0, "Unmatched conditions must do nothing");
        Check(scheduler.Trigger("desktop.unlocked") && fired.SequenceEqual(new[] { "future" }),
            "A matching non-voice condition must trigger only its declared action");
        scheduler.SetPhase("night"); fired.Clear();
        Check(!scheduler.Trigger("desktop.unlocked") && fired.Count == 0, "Automatic triggers retain phase boundaries");
    }
}
