using System;
using System.Threading;
using System.Windows;
using Hashiko.Presence;

namespace Hashiko;

public partial class App : System.Windows.Application
{
    private CompanionCore? _core;
    private Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = Environment.GetCommandLineArgs();
        if (Array.Exists(args, a => string.Equals(a, "--runtime-shadow-check", StringComparison.OrdinalIgnoreCase)))
        {
            int result = args.Length == 3
                && string.Equals(args[1], "--runtime-shadow-check", StringComparison.OrdinalIgnoreCase)
                    ? RuntimeShadowCheck.Run(args[2])
                    : 2;
            Shutdown(result);
            return;
        }

        if (Array.Exists(args, a => string.Equals(a, "--base-only", StringComparison.OrdinalIgnoreCase)))
            Environment.SetEnvironmentVariable("AGENT_PRESENCE_BASE_ONLY", "1");
        var captureIndex = Array.FindIndex(args, a =>
            string.Equals(a, "--capture", StringComparison.OrdinalIgnoreCase));
        if (Array.Exists(args, a =>
                string.Equals(a, "--walltest", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "--wallcheck", StringComparison.OrdinalIgnoreCase)))
        {
            Environment.ExitCode = WallTest.Run();
            Shutdown();
            return;
        }

        if (Array.Exists(args, a => string.Equals(a, "--selfcheck", StringComparison.OrdinalIgnoreCase)))
        {
            Environment.ExitCode = SelfCheck.Run();
            Shutdown();
            return;
        }


        // --lang-test: audit the zh/en/ja string tables (diagnostics).
        if (Array.Exists(args, a => string.Equals(a, "--lang-test", StringComparison.OrdinalIgnoreCase)))
        {
            Environment.ExitCode = Loc.RunKeyAudit();
            Shutdown();
            return;
        }

        // --audio-route-test: dump displays, audio endpoints and the routing
        // decision for every display, then exit (diagnostics, no mutex).
        if (Array.Exists(args, a => string.Equals(a, "--audio-route-test", StringComparison.OrdinalIgnoreCase)))
        {
            string report;
            try
            {
                report = AudioRouter.Diagnose();
            }
            catch (Exception diagEx)
            {
                report = "diagnose failed: " + diagEx;
            }
            foreach (var line in report.Split('\n'))
                Logger.Info("audio-route-test: " + line.TrimEnd('\r'));
            try { Console.WriteLine(report); } catch { }
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(AppSettings.AppDataDir, "logs", "audio-route-test.txt"), report); } catch { }
            Shutdown();
            return;
        }

        // Menu language for the "already running" prompt (Loc needs it before
        // the companion core exists; the core re-initializes it the same way).
        Loc.Initialize(AppSettings.Load().Language);
        Branding.ProductIdentity.InitializeShell();

        _mutex = new Mutex(true, @"Local\AgentPresence_v1", out bool createdNew);
        if (!createdNew)
        {
            try
            {
                System.Windows.Forms.MessageBox.Show(
                    Loc.T("already.msg"),
                    Loc.T("already.title"),
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Information);
            }
            catch { }
            Shutdown();
            return;
        }

        _core = new CompanionCore();

        // --api-port <port>: override the local API port for this run
        // (diagnostics). Must be parsed before Start(), because Start()
        // constructs and binds the API server.
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--api-port", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], out var apiPort))
            {
                _core.SetApiPortOverride(apiPort);
                Logger.Info($"api port override: {apiPort}");
            }
        }

        // --lang <auto|zh|en|ja>: override the UI language for this run (diagnostics).
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--lang", StringComparison.OrdinalIgnoreCase))
            {
                _core.SetLanguage(args[i + 1], save: false);
            }
        }

        _core.Start();

        var videoProbeIndex = Array.FindIndex(args, a => string.Equals(a, "--call-video-probe", StringComparison.OrdinalIgnoreCase));
        if (videoProbeIndex >= 0 && videoProbeIndex + 2 < args.Length)
        {
            _core.RunCallVideoProbe(args[videoProbeIndex + 1], args[videoProbeIndex + 2]);
            return;
        }


        // --volume <percent>: override the master gain for this run (diagnostics).
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--volume", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], out var volumePct))
            {
                _core.SetVolumePercent(volumePct, save: false);
                Logger.Info($"volume override: {volumePct}%");
            }
        }





        // --menu-dump: print every tray menu item in the active language, then exit.
        if (Array.Exists(args, a => string.Equals(a, "--menu-dump", StringComparison.OrdinalIgnoreCase)))
        {
            var dumpTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            dumpTimer.Tick += (_, _) =>
            {
                dumpTimer.Stop();
                foreach (var line in _core.DumpMenuTexts()) Logger.Info("menu: " + line);
                Shutdown();
            };
            dumpTimer.Start();
        }

        // --audio-probe <seconds[,seconds...]>: ask the web player for its live
        // audio state at each given time (comma-separated list supported).
        var probeIndex = Array.FindIndex(args, a =>
            string.Equals(a, "--audio-probe", StringComparison.OrdinalIgnoreCase));
        if (probeIndex >= 0)
        {
            var probeTimes = new System.Collections.Generic.List<double>();
            if (probeIndex + 1 < args.Length)
            {
                foreach (var part in args[probeIndex + 1].Split(','))
                    if (double.TryParse(part, out var pv) && pv >= 0)
                        probeTimes.Add(pv);
            }
            if (probeTimes.Count == 0) probeTimes.Add(4.0);

            var probePos = 0;
            var probeTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(Math.Max(0.5, probeTimes[0]))
            };
            probeTimer.Tick += (_, _) =>
            {
                probeTimer.Stop();
                if (probePos >= probeTimes.Count) return;
                _core.ProbeAudio("cli");
                probePos++;
                if (probePos < probeTimes.Count)
                    probeTimer.Interval = TimeSpan.FromSeconds(
                        Math.Max(0.5, probeTimes[probePos] - probeTimes[probePos - 1]));
                probeTimer.Start();
            };
            probeTimer.Start();
        }

        // --screen-sweep [cycles]: cycle through every monitor to exercise the
        // DPI/geometry transitions (diagnostics only).
        var sweepIndex = Array.FindIndex(args, a =>
            string.Equals(a, "--screen-sweep", StringComparison.OrdinalIgnoreCase));
        if (sweepIndex >= 0)
        {
            var cycles = 3;
            var interval = 3.0;
            if (sweepIndex + 1 < args.Length && int.TryParse(args[sweepIndex + 1], out var c) && c > 0)
                cycles = c;
            if (sweepIndex + 2 < args.Length && double.TryParse(args[sweepIndex + 2], out var iv) && iv >= 1)
                interval = iv;
            var count = Math.Max(1, _core.ScreenCount);
            var total = count * cycles;
            var step = 0;
            var sweep = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(interval)
            };
            sweep.Tick += (_, _) =>
            {
                if (step >= total)
                {
                    sweep.Stop();
                    Logger.Info($"sweep: done ({total} switches)");
                    return;
                }
                var idx = step % count;
                step++;
                Logger.Info($"sweep: switch {step}/{total} -> screen {idx}");
                _core.SetScreen(idx);
            };
            sweep.Start();
        }

        // --preview <day|night|sunset|auto> [--preview-after <seconds>]:
        // exercise the same sticky scene-preview path the tray menu uses.
        // --preview-after returns to the automatic schedule after N seconds.
        string? previewPhase = null;
        var previewAfter = 0.0;
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--preview", StringComparison.OrdinalIgnoreCase))
                previewPhase = args[i + 1];
            else if (string.Equals(args[i], "--preview-after", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(args[i + 1], out var pa))
                previewAfter = pa;
        }
        if (!string.IsNullOrEmpty(previewPhase))
        {
            Logger.Info($"preview diagnostics: {previewPhase} after={previewAfter:F0}s");
            _core.PreviewPhase(previewPhase);
            if (previewAfter > 0)
            {
                var pvTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(previewAfter)
                };
                pvTimer.Tick += (_, _) =>
                {
                    pvTimer.Stop();
                    Logger.Info($"preview diagnostics: back to auto after {previewAfter:F0}s");
                    _core.PreviewPhase("auto");
                };
                pvTimer.Start();
            }
        }

        // --event <id> [--event-delay <seconds>]: put one event clip on
        // stage. Works with or without --capture so a normally running
        // companion can be observed from outside.
        string? previewEventId = null;
        var previewEventDelay = 0.0;
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--event", StringComparison.OrdinalIgnoreCase))
                previewEventId = args[i + 1];
            else if (string.Equals(args[i], "--event-delay", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(args[i + 1], out var pd))
                previewEventDelay = pd;
        }
        if (!string.IsNullOrEmpty(previewEventId))
        {
            if (previewEventDelay <= 0)
            {
                _core.PreviewEvent(previewEventId);
            }
            else
            {
                var evTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(previewEventDelay)
                };
                evTimer.Tick += (_, _) =>
                {
                    evTimer.Stop();
                    Logger.Info($"preview event fired after {previewEventDelay:F0}s delay");
                    _core.PreviewEvent(previewEventId);
                };
                evTimer.Start();
            }
        }

        // --speak-preview <day|night> [--speak-preview-delay <seconds>]:
        // dry-run of the voice-reply visual (no audio), same path as the
        // tray Preview → voice reply menu items.
        string? speakPreviewPhase = null;
        var speakPreviewDelay = 0.0;
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--speak-preview", StringComparison.OrdinalIgnoreCase))
                speakPreviewPhase = args[i + 1];
            else if (string.Equals(args[i], "--speak-preview-delay", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(args[i + 1], out var spd))
                speakPreviewDelay = spd;
        }
        if (!string.IsNullOrEmpty(speakPreviewPhase))
        {
            if (speakPreviewDelay <= 0)
            {
                Logger.Info($"speak preview diagnostics: {speakPreviewPhase}");
                _core.SpeakPreview(speakPreviewPhase);
            }
            else
            {
                var spTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(speakPreviewDelay)
                };
                spTimer.Tick += (_, _) =>
                {
                    spTimer.Stop();
                    Logger.Info($"speak preview fired after {speakPreviewDelay:F0}s delay");
                    _core.SpeakPreview(speakPreviewPhase);
                };
                spTimer.Start();
            }
        }

        // --call-preview <day|night> [full|enter|idle|exit] starts the same bounded
        // local visual preview as the tray. It creates no real call.
        var cpIndex = Array.FindIndex(args, a => string.Equals(a, "--call-preview", StringComparison.OrdinalIgnoreCase));
        if (cpIndex >= 0 && cpIndex + 1 < args.Length)
        {
            var cpPhase = args[cpIndex + 1];
            var cpPart = cpIndex + 2 < args.Length && !args[cpIndex + 2].StartsWith("--")
                ? args[cpIndex + 2] : "full";
            var cpTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            cpTimer.Tick += (_, _) =>
            {
                cpTimer.Stop();
                try { _core.PreviewCall(cpPhase, cpPart, away: Array.IndexOf(args, "--away-preview") >= 0); }
                catch (Exception ex) { Logger.Warn("call preview diagnostics: " + ex.Message); }
            };
            cpTimer.Start();
        }

        var cpStopIndex = Array.IndexOf(args, "--call-preview-stop-after");
        if (cpStopIndex >= 0 && cpStopIndex + 1 < args.Length &&
            double.TryParse(args[cpStopIndex + 1], out var cpStopSeconds) && cpStopSeconds > 0)
        {
            var cpStop = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(cpStopSeconds) };
            cpStop.Tick += (_, _) => { cpStop.Stop(); _core.StopCallPreview("user"); };
            cpStop.Start();
        }

        // Real voice pipeline diagnostics. Explicit local audio only; no API
        // credential is read and this never sends a message to HASHI.
        var speakAudioIndex = Array.FindIndex(args, a =>
            string.Equals(a, "--speak-audio", StringComparison.OrdinalIgnoreCase));
        if (speakAudioIndex >= 0 && speakAudioIndex + 1 < args.Length)
        {
            var speakAudioPath = System.IO.Path.GetFullPath(args[speakAudioIndex + 1]);
            var speakAudioDelay = 35.0;
            var delayIndex = Array.FindIndex(args, a =>
                string.Equals(a, "--speak-audio-delay", StringComparison.OrdinalIgnoreCase));
            if (delayIndex >= 0 && delayIndex + 1 < args.Length &&
                double.TryParse(args[delayIndex + 1], out var delay) &&
                double.IsFinite(delay) && delay > 0)
                speakAudioDelay = delay;
            var voiceTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(speakAudioDelay)
            };
            voiceTimer.Tick += (_, _) =>
            {
                voiceTimer.Stop();
                try { _core.Speak(speakAudioPath); }
                catch (Exception ex) { Logger.Warn("speak audio diagnostics failed: " + ex.Message); }
            };
            voiceTimer.Start();
        }

        // --volume-menu <x,y>: open the device menu with the volume submenu
        // expanded (diagnostics).
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--volume-menu", StringComparison.OrdinalIgnoreCase))
            {
                var vmParts = args[i + 1].Split(',');
                if (vmParts.Length == 2 &&
                    int.TryParse(vmParts[0], out var vmx) && int.TryParse(vmParts[1], out var vmy))
                {
                    Logger.Info($"volume menu diagnostics: open at {vmx},{vmy}");
                    _core.ShowDeviceMenuAt(new System.Drawing.Point(vmx, vmy), openVolume: true);
                }
            }
        }

        // --device-menu <x,y>: open the device context menu at a screen point
        // (diagnostics; exercises the same path as the right-click handler).
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--device-menu", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--device-menu-preview", StringComparison.OrdinalIgnoreCase))
            {
                var dmArg = args[i + 1];
                var dmParts = dmArg.Split(',');
                if (dmParts.Length == 2 &&
                    int.TryParse(dmParts[0], out var dmx) &&
                    int.TryParse(dmParts[1], out var dmy))
                {
                    var expandPreview = string.Equals(args[i], "--device-menu-preview",
                        StringComparison.OrdinalIgnoreCase);
                    Logger.Info($"device menu diagnostics: open at {dmx},{dmy} preview={expandPreview}");
                    var pathIndex = Array.IndexOf(args, "--preview-menu-path");
                    var menuPath = pathIndex >= 0 && pathIndex + 1 < args.Length
                        ? args[pathIndex + 1].Split('>') : null;
                    _core.ShowDeviceMenuAt(new System.Drawing.Point(dmx, dmy), openPreview: expandPreview, previewPath: menuPath);
                }
            }
        }

        // --capture <path> <delaySeconds>: run the real companion engine, then
        // save in-process (DPI-aware) captures of the screen / DC / device and exit.
        if (captureIndex >= 0 && captureIndex + 1 < args.Length)
        {
            // keep the schedule tick from cancelling a forced scene during capture
            _core.SuspendSchedule();

            // optional --phase <day|night|sunset> and --form <full|half|pet>
            for (var i = 1; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--phase", StringComparison.OrdinalIgnoreCase) &&
                    Enum.TryParse<Phase>(args[i + 1], true, out var forcedPhase))
                {
                    _core.SetPhaseOverride(forcedPhase);
                    Logger.Info($"capture phase override: {forcedPhase}");
                }
                else if (string.Equals(args[i], "--form", StringComparison.OrdinalIgnoreCase))
                {
                    var f = CompanionFormInfo.Parse(args[i + 1]);
                    _core.SetForm(f, save: false);
                    Logger.Info($"capture form override: {f}");
                }
            }

            var capturePath = args[captureIndex + 1];
            var delayArg = captureIndex + 2 < args.Length ? args[captureIndex + 2] : null;
            var delaySeconds = delayArg != null && double.TryParse(delayArg, out var d) ? d : 4.0;
            // burst syntax: --capture <path> <start:end> captures one PNG per second
            // from <start> to <end> seconds (path gets a _NN suffix).
            if (delayArg != null && delayArg.Contains(':'))
            {
                var parts = delayArg.Split(':');
                var startSec = double.TryParse(parts[0], out var s1) ? s1 : 4;
                var endSec = parts.Length > 1 && double.TryParse(parts[1], out var s2) ? s2 : startSec;
                var burst = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1)
                };
                int shot = 0;
                burst.Tick += (_, _) =>
                {
                    double elapsed = shot;
                    shot++;
                    if (elapsed < startSec) return;
                    try
                    {
                        var numbered = capturePath.Insert(
                            Math.Max(0, capturePath.Length - 4), "_" + ((int)elapsed).ToString("D2"));
                        WallTest.CaptureRegion(_core.TargetBounds, numbered);
                        var dcPath = numbered.Insert(Math.Max(0, numbered.Length - 4), "_dc");
                        WallTest.CaptureWindowPng(_core.CompanionHwnd, dcPath);
                        Logger.Info($"burst capture saved: {numbered}");
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"burst capture failed: {ex.Message}");
                    }
                    if (elapsed >= endSec)
                    {
                        burst.Stop();
                        Shutdown();
                    }
                };
                burst.Start();
            }
            else
            {
                var timer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(Math.Max(0.5, delaySeconds))
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try
                    {
                        var r = Native.GetWindowRect(_core.CompanionHwnd);
                        Logger.Info($"dc rect at capture: {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}");
                        Logger.Info($"engine state: {_core.EngineState}");
                        var dcPath = capturePath.Insert(Math.Max(0, capturePath.Length - 4), "_dc");
                        var devicePath = capturePath.Insert(Math.Max(0, capturePath.Length - 4), "_device");
                        WallTest.CaptureRegion(_core.TargetBounds, capturePath);
                        WallTest.CaptureWindowPng(_core.CompanionHwnd, dcPath);
                        WallTest.CaptureWindowPng(_core.DeviceHwnd, devicePath);
                        Logger.Info($"capture saved: {capturePath}");
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"capture failed: {ex.Message}");
                    }
                    Shutdown();
                };
                timer.Start();
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _core?.Dispose(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
