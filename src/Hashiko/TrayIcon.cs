using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Hashiko.Presence;

namespace Hashiko;

/// <summary>One previewable event shown in the tray menu.</summary>
public class TrayEventItem
{
    public string Id = "";
    public string Label = "";
    public string Phase = "";
    public string Kind = "";       // periodic | conditional
    public string Condition = "";  // condition id for conditional events
}
public class PackMenuItem
{
    public string Id = "";
    public string Name = "";
    public bool Active;
}

public class TrayState
{
    public string Form = "full";   // full | half | pet
    public string PhaseText = "";
    public string CurrentPhase = "";  // "day" | "night" | "" (sunset)
    public bool Paused;
    public bool DeviceVisible;
    public int DeviceSizePercent = AppSettings.DefaultDeviceSizePercent;
    public bool CompanionVisible = true;
    public bool AudioEnabled;
    public int VolumePercent = 100;
    public int VolumeMaxPercent = 400;
    public int ScreenCount = 1;
    public int ScreenIndex = -1;
    public bool PictureInPictureEnabled = true;
    public bool PictureInPictureGeneric;
    public string PictureInPictureStyle = "solid";
    public string PictureInPictureStream = PictureInPictureController.CalendarWeatherStream;
    public IReadOnlyList<PictureInPictureStream> PictureInPictureStreams = Array.Empty<PictureInPictureStream>();
    public string Language = "auto";   // auto | zh | en | ja
    public string AudioOutputMode = "auto";  // auto | default
    public string AudioDeviceName = "";
    public string AudioDeviceId = "";
    public bool AudioFallback;
    public string PreviewPhase = "";   // "" | day | night | sunset
    public bool HoldActive;              // end-hold freeze active (in a call)
    public bool CallActive;              // semantic Call: answering / away, before hang-up
    public bool CallVisualActive;        // departure / away / return; previews remain fenced
    public bool SpeakDayAvailable, SpeakNightAvailable; // declared voice-reply visuals
    public bool SimpleMode, SpeakSimpleAvailable, CallSimpleAvailable;
    public bool AwaySimpleAvailable, AwayDayAvailable, AwayNightAvailable;
    public bool CallDayAvailable, CallNightAvailable; // verified headset call materials
    public bool CallPreviewActive; // local, bounded visual preview; never a real call
    public string FrequencyPreset = "medium";   // low | medium | high | custom
    public double FrequencyProbability = 0.15;  // effective per-window probability
    public string HashiInstanceId = "";
    public string HashiBaseUrl = "";
    public List<TrayEventItem> Events = new();
    public List<PackMenuItem> Packs = new();
}

public class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon = new();
    private ContextMenuStrip? _menu;
    private readonly Icon _trayImage = MakeIcon();
    private IntPtr _detachedPrevFg;
    private ToolStripMenuItem? _volumeRoot;
    private ToolStripMenuItem? _previewRoot;
    private ToolStripLabel? _volumeLabel;
    private TrackBar? _volumeSlider;
    private bool _volumeSyncing;
    private ToolStripMenuItem? _freqRoot;
    private ToolStripLabel? _freqCustomLabel;
    private TrackBar? _freqSlider;
    private bool _freqSyncing;

    public event Action<string>? Command;

    public TrayIcon()
    {
        _icon.Icon = _trayImage;
        _icon.Text = Loc.T("app.title");
        _icon.Visible = true;
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) Command?.Invoke("pause");
        };
    }

    public void ShowBalloon(string text)
    {
        // The application icon and installed shell identity identify the toast.
        // NIIF_NONE avoids Windows substituting its generic blue information icon.
        try { _icon.ShowBalloonTip(3000, Loc.T("app.title"), text, ToolTipIcon.None); }
        catch { }
    }

    public void SetStatus(string status) => _icon.Text = Loc.T("app.title") + " — " + status;

    public void Build(TrayState st)
    {
        _menu?.Dispose();
        _volumeRoot = null;
        _previewRoot = null;
        _volumeLabel = null;
        _volumeSlider = null;
        _freqRoot = null;
        _freqCustomLabel = null;
        _freqSlider = null;
        var m = new ContextMenuStrip();
        TrayMenuTheme.ApplyTo(m);

        void Item(string text, string cmd, string iconName, bool check = false, bool enabled = true, Color? iconColor = null)
        {
            var it = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(text))
            {
                Tag = cmd,
                Checked = check,
                Enabled = enabled,
                Image = TrayMenuTheme.Icon(iconName, iconColor),
                Padding = new Padding(2, 4, 12, 4)
            };
            it.Click += (_, _) => Command?.Invoke(cmd);
            m.Items.Add(it);
        }

        // ---------------- header + play state ----------------
        var title = Loc.T("app.title") + " — " +
                    (st.SimpleMode ? "" : Loc.T("mode.full") + " · ") + st.PhaseText +
                    (st.CallActive ? Loc.T("menu.in_call.suffix") : "");
        m.Items.Add(new ToolStripMenuItem(title)
        {
            Enabled = false,
            Image = TrayMenuTheme.Icon("sparkle", TrayMenuTheme.AccentMint),
            Padding = new Padding(2, 4, 12, 4)
        });
        m.Items.Add(new ToolStripSeparator());
        Item(st.Paused ? Loc.T("menu.resume") : Loc.T("menu.pause"), "pause",
            st.Paused ? "play" : "pause", iconColor: st.Paused ? TrayMenuTheme.AccentMint : null);
        // hang-up covers the whole call lifecycle (answering / away / returning),
        // not just the end-hold freeze
        if (st.CallActive)
        {
            Item(Loc.T("menu.end_call"), "hold-release", "hangup", iconColor: TrayMenuTheme.DangerTextColor);
            m.Items.Add(new ToolStripSeparator());
        }

        Item(Loc.T("device.open_workbench"), "workbench-open", "workbench");
        Item(Loc.T("device.choose_workbench"), "workbench-choose", "folder");
        Item(Loc.T("device.toggle_mute"), "workbench-mute", "mic-off");

        // ---------------- form ----------------
        var formMenu = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("menu.form")))
        {
            Image = TrayMenuTheme.Icon("layout"),
            Padding = new Padding(2, 4, 12, 4)
        };
        void FormItem(string label, string cmd, string form)
        {
            var it = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(label)) { Tag = cmd, Checked = st.Form == form };
            it.Click += (_, _) => Command?.Invoke(cmd);
            formMenu.DropDownItems.Add(it);
        }
        FormItem(Loc.T("menu.form.full"), "form-full", "full");
        FormItem(Loc.T("menu.form.half"), "form-half", "half");
        FormItem(Loc.T("menu.form.pet"), "form-pet", "pet");
        m.Items.Add(formMenu);

        // ---------------- device: an action label; built into the window in pet form ----------------
        Item(st.CompanionVisible ? Loc.T("quick.hide") : Loc.T("quick.show"), "companion-toggle",
            st.CompanionVisible ? "eye-off" : "eye");

        var deviceSize = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("device.size")))
        {
            Tag = "device-size-menu",
            Image = TrayMenuTheme.Icon("resize"),
            Padding = new Padding(2, 4, 12, 4)
        };
        var sizeLabel = new ToolStripLabel { ForeColor = TrayMenuTheme.TextColor };
        var sizeSlider = new TrackBar
        {
            Minimum = AppSettings.MinDeviceSizePercent, Maximum = AppSettings.MaxDeviceSizePercent,
            Value = Math.Clamp(st.DeviceSizePercent, AppSettings.MinDeviceSizePercent, AppSettings.MaxDeviceSizePercent),
            TickFrequency = 25, SmallChange = 5, LargeChange = 25, Width = 250, Height = 45,
            BackColor = TrayMenuTheme.SurfaceColor, AccessibleName = Loc.T("device.size")
        };
        sizeLabel.Text = sizeSlider.Value + "%";
        sizeSlider.ValueChanged += (_, _) =>
        {
            sizeLabel.Text = sizeSlider.Value + "%";
            Command?.Invoke("device-size:" + sizeSlider.Value);
        };
        deviceSize.DropDownItems.Add(sizeLabel);
        deviceSize.DropDownItems.Add(new ToolStripControlHost(sizeSlider)
        { AutoSize = false, Width = 262, Height = 49, Margin = Padding.Empty, Padding = Padding.Empty });
        m.Items.Add(deviceSize);

        // ---------------- screen ----------------
        var screenMenu = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("menu.screen")))
        {
            Image = TrayMenuTheme.Icon("monitor"),
            Padding = new Padding(2, 4, 12, 4)
        };
        var autoIt = new ToolStripMenuItem(Loc.T("menu.screen.auto")) { Tag = "screen-auto", Checked = st.ScreenIndex < 0 };
        autoIt.Click += (_, _) => Command?.Invoke("screen-auto");
        screenMenu.DropDownItems.Add(autoIt);
        for (var i = 0; i < st.ScreenCount; i++)
        {
            var idx = i;
            var it = new ToolStripMenuItem(Loc.T("menu.screen.n", idx + 1)) { Tag = $"screen-{i}", Checked = st.ScreenIndex == i };
            it.Click += (_, _) => Command?.Invoke($"screen-{idx}");
            screenMenu.DropDownItems.Add(it);
        }
        m.Items.Add(screenMenu);

        // ---------------- character pack ----------------
        if (st.Packs.Count > 0)
        {
            var packMenu = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("menu.pack")))
            {
                Image = TrayMenuTheme.Icon("pack"),
                Padding = new Padding(2, 4, 12, 4)
            };
            foreach (var p in st.Packs)
            {
                var pid = p.Id;
                var it = new ToolStripMenuItem(p.Name) { Tag = "pack:" + pid, Checked = p.Active };
                it.Click += (_, _) => Command?.Invoke("pack:" + pid);
                packMenu.DropDownItems.Add(it);
            }
            m.Items.Add(packMenu);
        }

        m.Items.Add(new ToolStripSeparator());

        // Scene selection is persistent; action preview is a one-shot action.
        // Preview groups follow material/trigger semantics, never time-dependent priority.
        var previewEnabled = st.CompanionVisible && !st.Paused && !st.CallActive && !st.CallVisualActive;
        var effectivePhase = st.SimpleMode ? "simple" : st.CurrentPhase.Length > 0 ? st.CurrentPhase : "sunset";
        var phases = st.SimpleMode ? new[] { "simple" } : new[] { "day", "night" };
        var sceneValue = st.PreviewPhase.Length == 0
            ? Loc.T("menu.scene.auto.current", Loc.T("phase." + effectivePhase))
            : Loc.T("phase." + st.PreviewPhase);
        var sceneMenu = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("menu.scene", sceneValue)))
        {
            Tag = "scene-menu",
            Enabled = previewEnabled,
            Image = TrayMenuTheme.Icon("scene"),
            Padding = new Padding(2, 4, 12, 4)
        };
        ToolStripMenuItem PreviewItem(string label, string cmd, bool selected = false)
        {
            var item = new ToolStripMenuItem(label)
            {
                Tag = cmd, Checked = selected, Enabled = previewEnabled && !selected
            };
            item.Click += (_, _) => Command?.Invoke(cmd);
            return item;
        }
        sceneMenu.DropDownItems.Add(PreviewItem(Loc.T("menu.scene.auto"), "preview-auto", st.PreviewPhase.Length == 0));
        if (st.SimpleMode)
            sceneMenu.DropDownItems.Add(PreviewItem(Loc.T("menu.scene.simple"), "preview-simple", st.PreviewPhase == "simple"));
        else
        {
            sceneMenu.DropDownItems.Add(PreviewItem(Loc.T("menu.scene.day"), "preview-day", st.PreviewPhase == "day"));
            sceneMenu.DropDownItems.Add(PreviewItem(Loc.T("menu.scene.night"), "preview-night", st.PreviewPhase == "night"));
        }
        m.Items.Add(sceneMenu);

        // PiP changes a saved display preference; it remains configurable while
        // paused/hidden/in a call. The compositor retains the normal scene gates.
        var pipMenu = new ToolStripMenuItem(Loc.T("menu.pip"))
        {
            Tag = "pip-menu",
            Image = TrayMenuTheme.Icon("pip"),
            Padding = new Padding(2, 4, 12, 4)
        };
        var pipAvailable = st.PictureInPictureStreams.Count > 0;
        var pipToggle = new ToolStripMenuItem(Loc.T("menu.pip.enabled"))
        {
            Tag = "pip-toggle", Checked = st.PictureInPictureEnabled, Enabled = pipAvailable
        };
        pipToggle.Click += (_, _) => Command?.Invoke("pip-toggle");
        pipMenu.DropDownItems.Add(pipToggle);
        pipMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (var stream in st.PictureInPictureStreams)
        {
            var command = "pip-stream:" + stream.Id;
            var item = new ToolStripMenuItem(Loc.T(stream.LabelKey))
            {
                Tag = command, Checked = st.PictureInPictureStream == stream.Id
            };
            item.Click += (_, _) => Command?.Invoke(command);
            pipMenu.DropDownItems.Add(item);
        }
        if (!pipAvailable)
            pipMenu.DropDownItems.Add(new ToolStripMenuItem(Loc.T("menu.pip.unavailable"))
                { Tag = "pip-unavailable", Enabled = false });
        pipMenu.DropDownItems.Add(new ToolStripSeparator());
        var locationItem = new ToolStripMenuItem(Loc.T("menu.pip.location")) { Tag = "pip-location" };
        locationItem.Click += (_, _) => Command?.Invoke("pip-location");
        pipMenu.DropDownItems.Add(locationItem);
        if (st.PictureInPictureGeneric)
        {
            pipMenu.DropDownItems.Add(new ToolStripSeparator());
            var background = new ToolStripMenuItem(Loc.T("menu.pip.background")) { Tag = "pip-background" };
            foreach (var style in new[] { "solid", "transparent" })
            {
                var command = "pip-style:" + style;
                var item = new ToolStripMenuItem(Loc.T("menu.pip." + style))
                    { Tag = command, Checked = st.PictureInPictureStyle == style };
                item.Click += (_, _) => Command?.Invoke(command);
                background.DropDownItems.Add(item);
            }
            pipMenu.DropDownItems.Add(background);
            var reset = new ToolStripMenuItem(Loc.T("menu.pip.reset_position")) { Tag = "pip-reset-position" };
            reset.Click += (_, _) => Command?.Invoke("pip-reset-position");
            pipMenu.DropDownItems.Add(reset);
        }
        m.Items.Add(pipMenu);

        ToolStripMenuItem EventItem(TrayEventItem ev)
        {
            var id = ev.Id;
            return PreviewItem(string.IsNullOrWhiteSpace(ev.Label) ? id : ev.Label, "event:" + id);
        }
        var actionsMenu = new ToolStripMenuItem(Loc.T("menu.preview"))
        {
            Tag = "preview-menu",
            Enabled = previewEnabled,
            Image = TrayMenuTheme.Icon("preview"),
            Padding = new Padding(2, 4, 12, 4)
        };
        if (st.SimpleMode)
            actionsMenu.DropDownItems.Add(PreviewItem(Loc.T("menu.preview.loop"), "preview-base-loop"));
        // Categories stay fixed as the effective scene changes.
        foreach (var phase in phases)
        {
            var phaseActions = st.Events.Where(e => e.Kind == "periodic" &&
                string.Equals(e.Phase, phase, StringComparison.OrdinalIgnoreCase)).ToList();
            var category = new ToolStripMenuItem(Loc.T("menu.preview.category." + phase))
            {
                Tag = "preview-" + phase + "-actions",
                Checked = !st.SimpleMode && string.Equals(st.CurrentPhase, phase, StringComparison.OrdinalIgnoreCase),
                Enabled = previewEnabled
            };
            foreach (var ev in phaseActions) category.DropDownItems.Add(EventItem(ev));
            if (!st.SimpleMode)
            {
                if (phaseActions.Count > 0) category.DropDownItems.Add(new ToolStripSeparator());
                var transition = phase == "day" ? "sunrise" : "sunset";
                category.DropDownItems.Add(PreviewItem(Loc.T("menu.preview." + transition), "preview-" + transition,
                    st.PreviewPhase == transition));
            }
            if (category.DropDownItems.Count > 0) actionsMenu.DropDownItems.Add(category);
        }

        ToolStripMenuItem Group(string key, string tag) =>
            new(Loc.T(key)) { Tag = tag, Enabled = previewEnabled };
        void FinishGroup(ToolStripMenuItem group)
        {
            if (group.DropDownItems.Count > 0) actionsMenu.DropDownItems.Add(group);
        }

        var voiceMenu = Group("menu.preview.category.voice", "preview-voice");
        foreach (var phase in phases)
            if (phase == "simple" ? st.SpeakSimpleAvailable : phase == "day" ? st.SpeakDayAvailable : st.SpeakNightAvailable)
                voiceMenu.DropDownItems.Add(PreviewItem(Loc.T(st.SimpleMode ? "menu.preview.speak.simple" : "phase." + phase), "preview-speak:" + phase));
        FinishGroup(voiceMenu);

        var feedbackMenu = Group("menu.preview.category.feedback", "preview-feedback");
        foreach (var phase in phases)
        {
            // Only user-facing, implemented input feedback belongs here.
            // Future/unknown conditions and legacy call internals stay out.
            var feedback = st.Events.Where(e => e.Kind == "conditional" && e.Phase == phase &&
                e.Condition is "device.ptt_started" or "device.text_submitted" or "hashi.message_received").ToList();
            if (feedback.Count == 0) continue;
            var group = st.SimpleMode ? feedbackMenu : Group("phase." + phase, "preview-feedback:" + phase);
            foreach (var ev in feedback)
                group.DropDownItems.Add(PreviewItem(Loc.T(ev.Condition == "device.ptt_started"
                    ? "menu.preview.feedback.record" : "menu.preview.feedback.text"), "event:" + ev.Id));
            if (!st.SimpleMode) feedbackMenu.DropDownItems.Add(group);
        }
        FinishGroup(feedbackMenu);

        var callMenu = Group(st.SimpleMode ? "menu.preview.category.video" : "menu.preview.category.call", "preview-call");
        foreach (var phase in phases)
        {
            if (!(phase == "simple" ? st.CallSimpleAvailable : phase == "day" ? st.CallDayAvailable : st.CallNightAvailable)) continue;
            var group = st.SimpleMode ? callMenu : Group("phase." + phase, "preview-call:" + phase);
            foreach (var part in new[] { "full", "enter", "idle", "exit" })
                group.DropDownItems.Add(PreviewItem(Loc.T("menu.preview.call." + part + (st.SimpleMode ? ".simple" : "")),
                    "preview-call:" + phase + ":" + part));
            if (!st.SimpleMode) callMenu.DropDownItems.Add(group);
        }
        FinishGroup(callMenu);
        var awayMenu = Group("menu.preview.category.away", "preview-away");
        foreach (var phase in phases)
        {
            if (!(phase == "simple" ? st.AwaySimpleAvailable : phase == "day" ? st.AwayDayAvailable : st.AwayNightAvailable)) continue;
            var group = st.SimpleMode ? awayMenu : Group("phase." + phase, "preview-away:" + phase);
            foreach (var part in new[] { "full", "enter", "idle", "exit" })
                group.DropDownItems.Add(PreviewItem(Loc.T("menu.preview.away." + part),
                    "preview-away:" + phase + ":" + part));
            if (!st.SimpleMode) awayMenu.DropDownItems.Add(group);
        }
        FinishGroup(awayMenu);
        if (st.CallPreviewActive)
        {
            // Keep cancellation reachable while every other preview is fenced.
            actionsMenu.Enabled = true;
            actionsMenu.DropDownItems.Add(new ToolStripSeparator());
            var stop = new ToolStripMenuItem(Loc.T("menu.preview.stop")) { Tag = "preview-stop" };
            stop.Click += (_, _) => Command?.Invoke("preview-stop");
            actionsMenu.DropDownItems.Add(stop);
        }
        _previewRoot = actionsMenu;
        m.Items.Add(actionsMenu);

        // ---------------- event frequency ----------------
        // One shared source of truth with the API (GET/PUT /v1/events/frequency):
        // presets plus a custom probability slider, all in the same 60s-window
        // semantics documented in the SPEC.
        var freqPreset = st.FrequencyPreset is "low" or "high" or "custom"
            ? st.FrequencyPreset : "medium";
        var freqMenu = new ToolStripMenuItem(
            TrayMenuTheme.CleanLabel(Loc.T("menu.frequency", Loc.T("menu.frequency.preset." + freqPreset))))
        {
            Image = TrayMenuTheme.Icon("frequency"),
            Padding = new Padding(2, 4, 12, 4)
        };

        void FreqItem(string label, string cmd, string preset)
        {
            var it = new ToolStripMenuItem(label) { Tag = cmd, Checked = freqPreset == preset };
            it.Click += (_, _) => Command?.Invoke(cmd);
            freqMenu.DropDownItems.Add(it);
        }
        FreqItem(Loc.T("menu.frequency.low"), "freq-low", "low");
        FreqItem(Loc.T("menu.frequency.medium"), "freq-medium", "medium");
        FreqItem(Loc.T("menu.frequency.high"), "freq-high", "high");

        var freqCustom = new ToolStripMenuItem(Loc.T("menu.frequency.custom"))
        {
            Checked = freqPreset == "custom"
        };
        var freqPctVal = (int)Math.Round(Math.Clamp(st.FrequencyProbability, 0.005, 1.0) * 100);
        var freqCustomLabel = new ToolStripLabel
        {
            AutoSize = false,
            Width = 250,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = TrayMenuTheme.TextColor
        };
        void FreqText(int p)
        {
            freqCustomLabel.Text = Loc.T("menu.frequency.custom.label", p,
                Math.Round(1.0 / Math.Max(0.005, p / 100.0), 1));
        }
        FreqText(freqPctVal);
        var freqSlider = new TrackBar
        {
            Minimum = 1,
            Maximum = 100,
            Value = Math.Clamp(freqPctVal, 1, 100),
            TickFrequency = 10,
            SmallChange = 1,
            LargeChange = 10,
            TickStyle = TickStyle.None,
            AutoSize = false,
            Width = 250,
            Height = 45,
            BackColor = TrayMenuTheme.SurfaceColor
        };
        freqSlider.ValueChanged += (_, _) =>
        {
            if (_freqSyncing) return;
            FreqText(freqSlider.Value);
            Command?.Invoke("freq-custom:" + freqSlider.Value);
        };
        freqCustom.DropDownItems.Add(freqCustomLabel);
        freqCustom.DropDownItems.Add(new ToolStripControlHost(freqSlider)
        {
            AutoSize = false,
            Width = 262,
            Height = 49,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        });
        freqMenu.DropDownItems.Add(freqCustom);
        m.Items.Add(freqMenu);
        _freqRoot = freqMenu;
        _freqCustomLabel = freqCustomLabel;
        _freqSlider = freqSlider;

        // ---------------- volume ----------------
        // A real slider inside the menu: the clips are quiet ambience, so the
        // useful range runs well past 100% (up to 400% = +12 dB).
        var volMenu = new ToolStripMenuItem
        {
            Image = TrayMenuTheme.Icon(st.AudioEnabled ? "volume" : "volume-off"),
            Padding = new Padding(2, 4, 12, 4)
        };
        var volLabel = new ToolStripLabel
        {
            AutoSize = false,
            Width = 250,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = TrayMenuTheme.TextColor
        };
        var maxVol = Math.Max(100, st.VolumeMaxPercent);
        var volPercent = Math.Clamp(st.VolumePercent, 0, maxVol);

        void VolumeText(int pct)
        {
            volMenu.Text = TrayMenuTheme.CleanLabel(st.AudioEnabled
                ? Loc.T("menu.volume.on", pct)
                : Loc.T("menu.volume.muted", pct));
            volLabel.Text = Loc.T("menu.volume.label", pct);
        }
        VolumeText(volPercent);

        var slider = new TrackBar
        {
            Minimum = 0,
            Maximum = maxVol,
            Value = volPercent,
            TickFrequency = 50,
            SmallChange = 5,
            LargeChange = 25,
            TickStyle = TickStyle.None,
            AutoSize = false,
            Width = 250,
            Height = 45,
            BackColor = TrayMenuTheme.SurfaceColor
        };
        slider.ValueChanged += (_, _) =>
        {
            if (_volumeSyncing) return;
            VolumeText(slider.Value);
            Command?.Invoke("volume:" + slider.Value);
        };

        volMenu.DropDownItems.Add(volLabel);
        volMenu.DropDownItems.Add(new ToolStripControlHost(slider)
        {
            AutoSize = false,
            Width = 262,
            Height = 49,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        });
        volMenu.DropDownItems.Add(new ToolStripSeparator());

        var muteItem = new ToolStripMenuItem(st.AudioEnabled ? Loc.T("menu.volume.mute") : Loc.T("menu.volume.unmute"))
        {
            Checked = !st.AudioEnabled
        };
        muteItem.Click += (_, _) => Command?.Invoke("audio-toggle");
        volMenu.DropDownItems.Add(muteItem);

        volMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (var preset in new[] { 50, 100, 200, 300, 400 })
        {
            var pct = preset;
            var it = new ToolStripMenuItem($"{pct}%")
            {
                Tag = "volume:" + pct,
                Checked = volPercent == pct
            };
            it.Click += (_, _) =>
            {
                if (slider.Value == pct) Command?.Invoke("volume:" + pct);
                else slider.Value = pct;
            };
            volMenu.DropDownItems.Add(it);
        }

        m.Items.Add(volMenu);
        _volumeRoot = volMenu;
        _volumeLabel = volLabel;
        _volumeSlider = slider;

        // ---------------- audio output ----------------
        // Audio follows the display's speakers (auto) or stays on the
        // system default device; the info line shows what is effective.
        var audioOutMenu = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("menu.audio_out.summary", st.AudioDeviceName)))
        {
            Image = TrayMenuTheme.Icon("audio-out"),
            Padding = new Padding(2, 4, 12, 4)
        };
        void AudioOutItem(string label, string cmd, string mode)
        {
            var it = new ToolStripMenuItem(label) { Tag = cmd, Checked = st.AudioOutputMode == mode };
            it.Click += (_, _) => Command?.Invoke(cmd);
            audioOutMenu.DropDownItems.Add(it);
        }
        AudioOutItem(Loc.T("menu.audio_out.auto"), "audio-output-auto", "auto");
        AudioOutItem(Loc.T("menu.audio_out.default"), "audio-output-default", "default");
        audioOutMenu.DropDownItems.Add(new ToolStripSeparator());
        var currentDevice = st.AudioDeviceName;
        string currentLabel;
        if (st.AudioOutputMode == "default" || st.AudioFallback)
            currentLabel = Loc.T("menu.audio_out.sysdefault", currentDevice.Length > 0 ? currentDevice : "—");
        else
            currentLabel = Loc.T("menu.audio_out.current", currentDevice.Length > 0 ? currentDevice : "—");
        var currentDeviceLine = new ToolStripMenuItem(currentLabel) { Enabled = false };
        var systemVolumeLine = new ToolStripMenuItem(Loc.T("menu.audio_out.volume.unavailable")) { Enabled = false };
        audioOutMenu.DropDownItems.Add(currentDeviceLine);
        audioOutMenu.DropDownItems.Add(systemVolumeLine);
        // Read the actual endpoint on menu open; app gain is not Windows volume.
        // This is a view only: it never sets an endpoint or changes its volume.
        void RefreshOutputDetails()
        {
            try
            {
                using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                using var device = st.AudioDeviceId.Length > 0
                    ? enumerator.GetDevice(st.AudioDeviceId)
                    : enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
                var percent = (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                var deviceName = device.FriendlyName;
                var driverSuffix = deviceName.LastIndexOf(" (", StringComparison.Ordinal);
                var shortName = driverSuffix > 0 ? deviceName.Substring(0, driverSuffix) : deviceName;
                audioOutMenu.Text = TrayMenuTheme.CleanLabel(Loc.T("menu.audio_out.summary", shortName));
                currentDeviceLine.Text = Loc.T(st.AudioOutputMode == "default" || st.AudioFallback
                    ? "menu.audio_out.sysdefault" : "menu.audio_out.current", device.FriendlyName);
                systemVolumeLine.Text = Loc.T(device.AudioEndpointVolume.Mute
                    ? "menu.audio_out.volume.muted" : "menu.audio_out.volume", percent);
            }
            catch
            {
                systemVolumeLine.Text = Loc.T("menu.audio_out.volume.unavailable");
            }
        }
        m.Opening += (_, _) => RefreshOutputDetails();
        audioOutMenu.DropDownOpening += (_, _) => RefreshOutputDetails();
        m.Items.Add(audioOutMenu);

        // ---------------- language ----------------
        // Native names for the three languages stay constant across tables;
        // "auto" shows what the OS resolves to so the choice is transparent.
        var langMenu = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("menu.lang")))
        {
            Image = TrayMenuTheme.Icon("globe"),
            Padding = new Padding(2, 4, 12, 4)
        };
        void LangItem(string label, string code, string cmd)
        {
            var it = new ToolStripMenuItem(label) { Tag = cmd, Checked = st.Language == code };
            it.Click += (_, _) => Command?.Invoke(cmd);
            langMenu.DropDownItems.Add(it);
        }
        LangItem(string.Format(Loc.T("menu.lang.auto"), Loc.LangName(Loc.Detected)), "auto", "lang-auto");
        LangItem(Loc.LangName(UiLanguage.Zh), "zh", "lang-zh");
        LangItem(Loc.LangName(UiLanguage.En), "en", "lang-en");
        LangItem(Loc.LangName(UiLanguage.Ja), "ja", "lang-ja");
        m.Items.Add(langMenu);

        // ---------------- HASHI instance ----------------
        // AP owns only this instance choice. Agent routing is configured in
        // the selected HASHI instance and is deliberately absent here.
        var hashiMenu = new ToolStripMenuItem(TrayMenuTheme.CleanLabel(Loc.T("menu.hashi")))
        {
            Image = TrayMenuTheme.Icon("link", TrayMenuTheme.AccentSky),
            Padding = new Padding(2, 4, 12, 4)
        };
        if (st.HashiInstanceId.Length > 0)
        {
            hashiMenu.DropDownItems.Add(new ToolStripMenuItem(
                Loc.T("menu.hashi.current", st.HashiInstanceId)) { Enabled = false });
            hashiMenu.DropDownItems.Add(new ToolStripMenuItem(
                Loc.T("menu.hashi.url", st.HashiBaseUrl)) { Enabled = false });
        }
        else
        {
            hashiMenu.DropDownItems.Add(new ToolStripMenuItem(
                Loc.T("menu.hashi.unbound")) { Enabled = false });
        }
        hashiMenu.DropDownItems.Add(new ToolStripSeparator());
        var scanHashi = new ToolStripMenuItem(Loc.T("menu.hashi.scan"))
        {
            Tag = "hashi-scan",
            Image = TrayMenuTheme.Icon("scan", TrayMenuTheme.AccentMint)
        };
        scanHashi.Click += (_, _) => Command?.Invoke("hashi-scan");
        hashiMenu.DropDownItems.Add(scanHashi);
        var configureHashi = new ToolStripMenuItem(Loc.T("menu.hashi.configure"))
        {
            Tag = "hashi-configure",
            Image = TrayMenuTheme.Icon("settings")
        };
        configureHashi.Click += (_, _) => Command?.Invoke("hashi-configure");
        hashiMenu.DropDownItems.Add(configureHashi);
        var clearHashi = new ToolStripMenuItem(Loc.T("menu.hashi.clear"))
        {
            Tag = "hashi-clear",
            Enabled = st.HashiInstanceId.Length > 0,
            Image = TrayMenuTheme.Icon("clear", TrayMenuTheme.DangerTextColor)
        };
        clearHashi.Click += (_, _) => Command?.Invoke("hashi-clear");
        hashiMenu.DropDownItems.Add(clearHashi);
        m.Items.Add(hashiMenu);


        m.Items.Add(new ToolStripSeparator());
        Item(Loc.T("menu.exit"), "exit", "power", iconColor: TrayMenuTheme.DangerTextColor);

        static void StyleSubmenus(ToolStripItemCollection items)
        {
            foreach (ToolStripItem entry in items)
            {
                if (entry is ToolStripMenuItem mi)
                {
                    if (mi.Padding == Padding.Empty) mi.Padding = new Padding(2, 4, 12, 4);
                    if (mi.DropDownItems.Count > 0)
                    {
                        TrayMenuTheme.StyleDropDown(mi);
                        StyleSubmenus(mi.DropDownItems);
                    }
                }
            }
        }
        StyleSubmenus(m.Items);

        _menu = m;
        _icon.ContextMenuStrip = m;
    }

    /// <summary>Live update of the open volume slider (no menu rebuild).</summary>
    public void SetVolumeDisplay(int percent, bool audioEnabled)
    {
        _volumeSyncing = true;
        try
        {
            var max = _volumeSlider?.Maximum ?? AppSettings.MaxVolumePercent;
            var pct = Math.Clamp(percent, 0, max);
            if (_volumeRoot != null)
            {
                _volumeRoot.Text = TrayMenuTheme.CleanLabel(audioEnabled
                    ? Loc.T("menu.volume.on", pct)
                    : Loc.T("menu.volume.muted", pct));
                _volumeRoot.Image = TrayMenuTheme.Icon(audioEnabled ? "volume" : "volume-off");
            }
            if (_volumeLabel != null) _volumeLabel.Text = Loc.T("menu.volume.label", pct);
            if (_volumeSlider != null && _volumeSlider.Value != pct) _volumeSlider.Value = pct;
        }
        finally { _volumeSyncing = false; }
    }

    /// <summary>Live update of the open frequency slider (no menu rebuild).</summary>
    public void SetFrequencyDisplay(double probability)
    {
        _freqSyncing = true;
        try
        {
            var pct = (int)Math.Round(Math.Clamp(probability, 0.005, 1.0) * 100);
            if (_freqRoot != null)
                _freqRoot.Text = TrayMenuTheme.CleanLabel(Loc.T("menu.frequency",
                    Loc.T("menu.frequency.preset.custom")));
            if (_freqCustomLabel != null)
                _freqCustomLabel.Text = Loc.T("menu.frequency.custom.label", pct,
                    Math.Round(1.0 / Math.Max(0.005, pct / 100.0), 1));
            if (_freqSlider != null && _freqSlider.Value != Math.Clamp(pct, 1, 100))
                _freqSlider.Value = Math.Clamp(pct, 1, 100);
        }
        finally { _freqSyncing = false; }
    }

    /// <summary>
    /// Show the current tray menu detached at a screen point (device
    /// right-click). Focus is restored to its previous owner on close.
    /// </summary>

    /// <summary>Diagnostics: every visible menu text in the active language,
    /// with checked/disabled markers for verification.</summary>
    public List<string> DumpMenuTexts()
    {
        var list = new List<string>();
        var menu = _menu;
        if (menu == null) return list;
        void Walk(ToolStripItemCollection items, int depth)
        {
            foreach (ToolStripItem it in items)
            {
                if (it is ToolStripSeparator) continue;
                var extra = "";
                if (it is ToolStripMenuItem mi)
                {
                    if (mi.Checked) extra += " [checked]";
                    if (!mi.Enabled) extra += " [disabled]";
                }
                list.Add(new string(' ', depth * 2) + it.Text + extra);
                if (it is ToolStripMenuItem mi2 && mi2.DropDownItems.Count > 0)
                    Walk(mi2.DropDownItems, depth + 1);
            }
        }
        Walk(menu.Items, 0);
        return list;
    }

    public void ShowMenuAt(System.Drawing.Point screenPoint, bool openVolume = false, bool openPreview = false, string[]? previewPath = null)
    {
        var menu = _menu;
        if (menu == null) return;
        _detachedPrevFg = Native.GetForegroundWindow();
        menu.Closed -= OnDetachedMenuClosed;
        menu.Closed += OnDetachedMenuClosed;
        try { menu.Show(screenPoint); } catch { }
        if (openVolume) { try { _volumeRoot?.ShowDropDown(); } catch { } }
        if (openPreview)
        {
            try
            {
                _previewRoot?.ShowDropDown();
                var parent = _previewRoot;
                foreach (var tag in previewPath ?? Array.Empty<string>())
                {
                    parent = parent?.DropDownItems.OfType<ToolStripMenuItem>()
                        .SingleOrDefault(item => (string?)item.Tag == tag);
                    if (parent == null) break;
                    parent.ShowDropDown();
                }
            }
            catch { }
        }
    }

    private void OnDetachedMenuClosed(object? sender, ToolStripDropDownClosedEventArgs e)
    {
        var prev = _detachedPrevFg;
        _detachedPrevFg = IntPtr.Zero;
        if (prev != IntPtr.Zero && Native.IsWindow(prev))
        {
            try { Native.SetForegroundWindow(prev); } catch { }
        }
    }

    public void Dispose()
    {
        try { _icon.Visible = false; _icon.Dispose(); } catch { }
        _menu?.Dispose();
        _trayImage.Dispose();
    }

    private static Icon MakeIcon()
    {
        return Branding.ProductIdentity.LoadIcon(SystemInformation.SmallIconSize);
    }
}
