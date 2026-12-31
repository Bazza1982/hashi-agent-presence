using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Hashiko;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    private static int _checks;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        _checks++;
    }

    private static void RunUnitChecks()
    {
        // 1. Console display power state classification
        Check(DisplayPowerPolicy.IsDisplayOff(DisplayPowerPolicy.ConsoleDisplayOff), "state 0 is display off");
        Check(!DisplayPowerPolicy.IsDisplayOff(DisplayPowerPolicy.ConsoleDisplayOn), "state 1 is display on");
        Check(!DisplayPowerPolicy.IsDisplayOff(DisplayPowerPolicy.ConsoleDisplayDimmed), "state 2 (dimmed) keeps presentation active");

        // 2. Exhaustive 8-state truth table for effective presentation visibility
        foreach (var visible in new[] { false, true })
        foreach (var displayOff in new[] { false, true })
        foreach (var paused in new[] { false, true })
        {
            var expected = visible && !displayOff && !paused;
            Check(DisplayPowerPolicy.ShouldPresent(visible, displayOff, paused) == expected,
                $"ShouldPresent({visible},{displayOff},{paused}) expected {expected}");
        }

        // 3. Win32 POWERBROADCAST_SETTING decoding
        Check(!Native.TryReadConsoleDisplayState(IntPtr.Zero, out _), "null lParam is rejected");

        static IntPtr AllocSetting(Guid guid, uint dataLength, int value)
        {
            var offset = (int)Marshal.OffsetOf<Native.POWERBROADCAST_SETTING>(nameof(Native.POWERBROADCAST_SETTING.Data));
            var ptr = Marshal.AllocHGlobal(offset + sizeof(int));
            var header = new Native.POWERBROADCAST_SETTING { PowerSetting = guid, DataLength = dataLength };
            Marshal.StructureToPtr(header, ptr, fDeleteOld: false);
            Marshal.WriteInt32(ptr, offset, value);
            return ptr;
        }

        foreach (var expectedState in new[] { 0, 1, 2 })
        {
            var ptr = AllocSetting(Native.GUID_CONSOLE_DISPLAY_STATE, sizeof(int), expectedState);
            try
            {
                Check(Native.TryReadConsoleDisplayState(ptr, out var actual) && actual == expectedState,
                    $"valid console display state {expectedState} parsed");
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        var wrongGuidPtr = AllocSetting(Guid.NewGuid(), sizeof(int), 0);
        try
        {
            Check(!Native.TryReadConsoleDisplayState(wrongGuidPtr, out _), "unrelated power GUID is ignored");
        }
        finally { Marshal.FreeHGlobal(wrongGuidPtr); }

        var shortLenPtr = AllocSetting(Native.GUID_CONSOLE_DISPLAY_STATE, 2, 0);
        try
        {
            Check(!Native.TryReadConsoleDisplayState(shortLenPtr, out _), "truncated payload (<4 bytes) is rejected");
        }
        finally { Marshal.FreeHGlobal(shortLenPtr); }

        // 4. powercfg /requests parser must reject truncated/unprivileged output instead of false-passing
        var parsed = ParsePowerRequests("DISPLAY:\nNone.\n\nSYSTEM:\nNone.\n\nEXECUTION:\nNone.\n");
        Check(parsed.DisplaySection == "None." && parsed.ExecutionSection == "None.",
            "valid powercfg /requests sections parse cleanly");
        var rejectedMissing = false;
        try { ParsePowerRequests("This command requires administrator privileges."); }
        catch (InvalidOperationException) { rejectedMissing = true; }
        Check(rejectedMissing, "unprivileged or malformed powercfg output cannot false-pass");

        Console.WriteLine($"Display power policy and Win32 broadcast checks: {_checks} assertions passed.");
    }

    private sealed class SingleSceneSource(string path) : IClipSource
    {
        public Clip? GetScene(Phase phase) => phase == Phase.Simple ? new("scene", ClipKind.Scene, path) : null;
        public string? GetStill(Phase phase) => null;
    }

    private static (string DisplaySection, string ExecutionSection, string Raw) ParsePowerRequests(string raw)
    {
        static bool TryExtractSection(string text, string heading, out string body)
        {
            var lines = text.Split('\n');
            var found = false;
            var collecting = false;
            var result = new List<string>();
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.EndsWith(":", StringComparison.Ordinal))
                {
                    if (string.Equals(line, heading, StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        collecting = true;
                        continue;
                    }
                    if (collecting) break;
                }
                else if (collecting && line.Length > 0)
                {
                    result.Add(line);
                }
            }
            body = string.Join("\n", result);
            return found;
        }
        if (!TryExtractSection(raw, "DISPLAY:", out var display) ||
            !TryExtractSection(raw, "EXECUTION:", out var execution))
        {
            throw new InvalidOperationException(
                "powercfg /requests output did not contain both DISPLAY: and EXECUTION: sections:\n" + raw);
        }
        return (display, execution, raw);
    }

    private static (string DisplaySection, string ExecutionSection, string Raw) QueryPowerRequests()
    {
        var psi = new ProcessStartInfo("powercfg", "/requests")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("failed to start powercfg");
        var raw = proc.StandardOutput.ReadToEnd();
        var err = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(5000))
            throw new TimeoutException("powercfg /requests timed out");
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"powercfg /requests failed (exit {proc.ExitCode}): {err}\n{raw}");
        return ParsePowerRequests(raw);
    }

    private static bool HasWebViewRequest(string section) =>
        section.Contains("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);

    private static async Task Wait(Func<Task<bool>> predicate, string reason, double seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await predicate()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException(reason);
    }

    private static async Task<JsonElement> Eval(WebView2 view, string expr) =>
        JsonDocument.Parse(await view.CoreWebView2.ExecuteScriptAsync(expr)).RootElement.Clone();

    private static async Task Capture(WebView2 view, string path)
    {
        await using var stream = File.Create(path);
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
    }

    private static async Task RunNativeWakeLockAudit(string sceneClip, string eventClip, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var engine = new PlaybackEngine("wakelock-audit");
        typeof(PlaybackEngine).GetField("_userDataDir", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(engine, Path.Combine(outputDir, "isolated-webview"));
        var view = (WebView2)typeof(PlaybackEngine).GetField("_view", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        var win = new Window
        {
            Width = 800,
            Height = 450,
            Left = 200,
            Top = 120,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Title = "HAP Wake Lock Native Audit",
            Content = engine.Host
        };
        try
        {
            engine.SetAllowedRoots([Path.GetDirectoryName(sceneClip)!, Path.GetDirectoryName(eventClip)!]);
            engine.SetSceneClips(new SingleSceneSource(sceneClip));
            engine.SetVolume(0.25);
            engine.PlayPhase(Phase.Simple);
            win.Loaded += (_, _) => engine.OnHostLoaded();
            win.Show();

            await Wait(() => Task.FromResult(engine.Ready), "WebView did not become ready");
            await Eval(view, "hashiko.stopAll(); hashiko.setVolume(0.25); hashiko.playPhase(0, true, 'audit-base'); true");

            await Wait(async () =>
            {
                var s = await Eval(view, """
                    (() => {
                      const v = document.getElementById('b0');
                      const c = document.getElementById('stage-under');
                      return {
                        frames: v.getVideoPlaybackQuality().totalVideoFrames,
                        paused: v.paused,
                        muted: v.muted,
                        rectW: v.getBoundingClientRect().width,
                        canvasDisplay: getComputedStyle(c).display,
                        canvasW: c.width,
                        canvasH: c.height
                      };
                    })()
                    """);
                return !s.GetProperty("paused").GetBoolean()
                    && s.GetProperty("frames").GetInt32() > 10
                    && s.GetProperty("canvasDisplay").GetString() == "block"
                    && s.GetProperty("canvasW").GetInt32() > 0;
            }, "base wallpaper did not decode and paint to #stage-under");

            await Task.Delay(1500);
            var baseState = await Eval(view, """
                (() => {
                  const v = document.getElementById('b0');
                  const c = document.getElementById('stage-under');
                  const g = c.getContext('2d');
                  const d = g.getImageData(c.width >> 1, c.height >> 1, 1, 1).data;
                  return {
                    muted: v.muted,
                    rectW: v.getBoundingClientRect().width,
                    pxSum: d[0] + d[1] + d[2],
                    audio: JSON.parse(hashiko.audioState())
                  };
                })()
                """);
            await Capture(view, Path.Combine(outputDir, "01_wallpaper_audible.png"));
            var reqAudible = QueryPowerRequests();
            Check(baseState.GetProperty("muted").GetBoolean(), "live base <video> stayed muted");
            Check(baseState.GetProperty("rectW").GetDouble() >= 700, "full viewport <video> geometry preserved for LiveSurface");
            Check(baseState.GetProperty("pxSum").GetInt32() > 0, "#stage-under painted non-black video pixels");
            Check(baseState.GetProperty("audio").GetProperty("routed").GetInt32() >= 8, "paired wallpaper audio routed into Web Audio");
            Check(baseState.GetProperty("audio").GetProperty("error").GetString() == "", "no audio attach error");
            Check(!HasWebViewRequest(reqAudible.DisplaySection),
                "audible wallpaper acquired DISPLAY wake lock:\n" + reqAudible.DisplaySection);

            // Trigger an audible event clip and confirm zero DISPLAY wake lock
            Check(engine.PlayEvent(new Clip("audit-event", ClipKind.Event, eventClip, Loop: false), "audit-ev-1"),
                "event clip started");
            await Wait(async () =>
            {
                var s = await Eval(view, "(() => { const v = document.getElementById('e0'); return { d: getComputedStyle(v).display, f: v.getVideoPlaybackQuality().totalVideoFrames, m: v.muted }; })()");
                return s.GetProperty("d").GetString() == "block" && s.GetProperty("f").GetInt32() > 5;
            }, "event clip did not decode");
            await Task.Delay(1200);
            await Capture(view, Path.Combine(outputDir, "02_event_audible.png"));
            var reqEvent = QueryPowerRequests();
            Check(!HasWebViewRequest(reqEvent.DisplaySection),
                "audible event clip acquired DISPLAY wake lock:\n" + reqEvent.DisplaySection);
            engine.StopEvent();

            // Mute (volume = 0): zero DISPLAY immediately, and EXECUTION audio lock drops after Chromium's ~2s audio hold-off
            engine.SetVolume(0);
            await Wait(async () =>
            {
                var st = await Eval(view, "JSON.parse(hashiko.audioState()).ctx");
                return st.GetString() == "suspended";
            }, "setVolume(0) did not suspend AudioContext", 5);
            await Wait(() => Task.FromResult(!HasWebViewRequest(QueryPowerRequests().ExecutionSection)),
                "muted wallpaper did not release EXECUTION audio lock within 8s", 8);
            var reqMuted = QueryPowerRequests();
            Check(!HasWebViewRequest(reqMuted.DisplaySection), "muted wallpaper held DISPLAY wake lock:\n" + reqMuted.DisplaySection);
            Check(!HasWebViewRequest(reqMuted.ExecutionSection), "muted wallpaper held EXECUTION audio lock:\n" + reqMuted.ExecutionSection);

            // Re-enable volume, then simulate monitor power-off via SetPresentationVisible(false)
            engine.SetVolume(0.25);
            await Wait(async () =>
            {
                var st = await Eval(view, "JSON.parse(hashiko.audioState()).ctx");
                return st.GetString() == "running";
            }, "setVolume(0.25) did not resume AudioContext", 5);
            engine.SetPresentationVisible(false);
            await Wait(async () =>
            {
                var st = await Eval(view, "JSON.parse(hashiko.audioState()).ctx");
                return st.GetString() == "suspended";
            }, "display-off did not suspend AudioContext", 5);
            await Wait(() => Task.FromResult(!HasWebViewRequest(QueryPowerRequests().ExecutionSection)),
                "display-off did not release EXECUTION audio lock within 8s", 8);
            var reqDisplayOff = QueryPowerRequests();
            Check(!HasWebViewRequest(reqDisplayOff.DisplaySection), "display-off held DISPLAY wake lock:\n" + reqDisplayOff.DisplaySection);
            Check(!HasWebViewRequest(reqDisplayOff.ExecutionSection), "display-off held EXECUTION audio lock:\n" + reqDisplayOff.ExecutionSection);

            // Restore display on: wallpaper resumes smoothly with zero DISPLAY wake lock
            engine.SetPresentationVisible(true);
            await Wait(async () =>
            {
                var s = await Eval(view, "(() => { const v = document.getElementById('b0'); const c = document.getElementById('stage-under'); return !v.paused && getComputedStyle(c).display === 'block'; })()");
                return s.GetBoolean();
            }, "display-on did not resume wallpaper");
            var f1 = (await Eval(view, "document.getElementById('b0').getVideoPlaybackQuality().totalVideoFrames")).GetInt32();
            await Task.Delay(500);
            var f2 = (await Eval(view, "document.getElementById('b0').getVideoPlaybackQuality().totalVideoFrames")).GetInt32();
            Check(f2 > f1, "resumed wallpaper frames did not advance");
            await Capture(view, Path.Combine(outputDir, "03_resumed_after_display_on.png"));
            var reqResumed = QueryPowerRequests();
            Check(!HasWebViewRequest(reqResumed.DisplaySection), "resumed wallpaper acquired DISPLAY wake lock:\n" + reqResumed.DisplaySection);

            File.WriteAllText(Path.Combine(outputDir, "wakelock_audit.json"), JsonSerializer.Serialize(new
            {
                passed = true,
                assertions = _checks,
                baseState,
                powerRequests = new
                {
                    audibleWallpaper = new { display = reqAudible.DisplaySection, execution = reqAudible.ExecutionSection },
                    audibleEvent = new { display = reqEvent.DisplaySection, execution = reqEvent.ExecutionSection },
                    mutedWallpaper = new { display = reqMuted.DisplaySection, execution = reqMuted.ExecutionSection },
                    displayOff = new { display = reqDisplayOff.DisplaySection, execution = reqDisplayOff.ExecutionSection },
                    resumed = new { display = reqResumed.DisplaySection, execution = reqResumed.ExecutionSection },
                }
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Native WebView2 wake-lock audit: {_checks} total assertions passed (zero DISPLAY Video Wake Lock).");
        }
        finally
        {
            engine.StopAll();
            engine.Dispose();
            win.Close();
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        RunUnitChecks();
        var nativeIdx = Array.IndexOf(args, "--native-wakelock");
        if (nativeIdx < 0) return 0;
        if (nativeIdx + 3 >= args.Length)
        {
            Console.Error.WriteLine("Usage: --native-wakelock <scene.mp4> <event.mp4> <outputDir>");
            return 2;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await RunNativeWakeLockAudit(args[nativeIdx + 1], args[nativeIdx + 2], args[nativeIdx + 3]);
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }
}
