using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Presence;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

static partial class Program
{
    static bool genericLayerOnly;
    static readonly MethodInfo DesktopCanGrab = typeof(GenericPictureInPictureWindow).Assembly
        .GetType("Hashiko.Presence.DesktopGripInput")!.GetMethod("CanGrab", BindingFlags.Static | BindingFlags.NonPublic)!;
    static bool CanGrabDesktop(Drawing.Point p) => (bool)DesktopCanGrab.Invoke(null, new object[] { p })!;

    static Drawing.Point DesktopGripPosition()
    {
        foreach (var screen in Forms.Screen.AllScreens.OrderByDescending(s => s.Bounds.Y))
        {
            var area = screen.WorkingArea;
            var scale = Hashiko.Native.GetMonitorScaleAt(area.Left + area.Width / 2, area.Top + area.Height / 2);
            int width = (int)Math.Round(360 * scale), height = (int)Math.Round(314 * scale);
            for (int y = area.Top + 24; y + height < area.Bottom; y += 90)
                for (int x = area.Right - width - 400; x >= area.Left + 24; x -= 180)
                    if (CanGrabDesktop(new(x + width / 2, y + (int)Math.Round(13 * scale))))
                        return new(x, y);
        }
        throw new Exception("No exposed desktop grip position is available for real mouse verification.");
    }

    static void DesktopCapture(GenericPictureInPictureWindow popup, string path)
    {
        var rect = popup.PhysicalBounds;
        using var image = new Drawing.Bitmap(rect.Width, rect.Height);
        using var graphics = Drawing.Graphics.FromImage(image);
        graphics.CopyFromScreen(rect.Location, Drawing.Point.Empty, rect.Size);
        image.Save(path);
    }

    static async Task GenericLayerNative(string work)
    {
        var output = Path.Combine(work, "native"); Directory.CreateDirectory(output);
        bool success = false; string? failure = null;
        var cursor = Forms.Cursor.Position; var foreground = Hashiko.Native.GetForegroundWindow();
        Window? cover = null;
        try
        {
            Loc.Initialize("zh");
            var start = DesktopGripPosition();
            var settings = new AppSettings { PictureInPictureEnabled = true,
                PictureInPictureStream = "system-resources", PictureInPictureStyle = "transparent",
                PictureInPicturePositioned = true, PictureInPictureX = start.X, PictureInPictureY = start.Y };
            using var host = new PipHost(settings, output);
            var loader = new PackLoader(PackLoader.FindPacksRoot(), null);
            host.Activate(AgentContext.Resolve(loader, "pudding"), Phase.Simple);
            await host.Start();
            await Wait(() => Task.FromResult(host.Engine.GenericPictureInPicture?.Active == true), "desktop PiP ready", 40);
            var popup = host.Engine.GenericPictureInPicture!;
            var wall = Hashiko.Native.GetParent(popup.Hwnd);
            Check(popup.IsDesktopLayered && Hashiko.Native.IsWallpaperSurface(popup.Hwnd),
                "Generic PiP is a real wallpaper child beneath Explorer's icon layer");
            Check(!Hashiko.Native.IsTopmost(popup.Hwnd) && !Hashiko.Native.IsTopmost(wall),
                "Neither the panel nor its desktop host is topmost");
            Check(Hashiko.Native.HasExStyle(wall, Hashiko.Native.WS_EX_LAYERED) &&
                !Hashiko.Native.HasExStyle(popup.Hwnd, Hashiko.Native.WS_EX_LAYERED),
                "Raised-desktop bridge renders the non-layered WPF composition surface");
            Check(Hashiko.Native.GetForegroundWindow() == foreground, "Showing desktop PiP does not activate a window");
            await Wait(async () => (await GenericWidget(host)).GetProperty("snapshot").ValueKind == JsonValueKind.Object,
                "desktop resource sample");
            await Task.Delay(350);
            DesktopCapture(popup, Path.Combine(output, "transparent-desktop.png"));
            GenericClick(host, "pip-style:solid"); await Task.Delay(250);
            DesktopCapture(popup, Path.Combine(output, "solid-desktop.png"));
            Check(settings.PictureInPictureStyle == "solid" && popup.IsDesktopLayered, "Solid style keeps desktop ancestry");
            var painted = popup.PhysicalBounds;
            using (var screenshot = new Drawing.Bitmap(painted.Width, painted.Height))
            {
                using (var g = Drawing.Graphics.FromImage(screenshot))
                    g.CopyFromScreen(painted.Location, Drawing.Point.Empty, painted.Size);
                int top = (int)Math.Ceiling(26 * painted.Width / 360d);
                var fill = screenshot.GetPixel(painted.Width - 22, top + 24);
                Check(Math.Abs(fill.R - 20) < 8 && Math.Abs(fill.G - 34) < 8 && Math.Abs(fill.B - 47) < 8,
                    "The real desktop pixels contain the solid WebView background");
                int ink = 0;
                for (int y = top + 10; y < painted.Height - 10; y += 2)
                    for (int x = painted.Width / 2; x < painted.Width - 10; x += 2)
                    {
                        var c = screenshot.GetPixel(x, y);
                        if (c.G > 100 && c.B > 100 && c.B > c.R + 10) ink++;
                    }
                Check(ink > 30, "The real desktop pixels contain rendered widget text and trends");
            }
            GenericClick(host, "pip-style:transparent"); await Task.Delay(250);

            var rect = popup.PhysicalBounds;
            cover = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Background = Brushes.LimeGreen, Width = 360, Height = 314, ShowActivated = false, ShowInTaskbar = false };
            cover.Show();
            var coverHwnd = new WindowInteropHelper(cover).Handle;
            Hashiko.Native.SetWindowPos(coverHwnd, Hashiko.Native.HWND_TOP, rect.X, rect.Y, rect.Width, rect.Height,
                Hashiko.Native.SWP_NOACTIVATE | Hashiko.Native.SWP_SHOWWINDOW);
            await Task.Delay(250);
            var grip = new Drawing.Point(rect.X + rect.Width / 2, rect.Y + (int)Math.Round(13 * rect.Width / 360d));
            Check(WindowFromPoint(grip) == coverHwnd, "An ordinary non-topmost application covers the PiP grip");
            DesktopCapture(popup, Path.Combine(output, "application-above.png"));
            Forms.Cursor.Position = grip; mouse_event(2, 0, 0, 0, UIntPtr.Zero); await Task.Delay(100);
            Forms.Cursor.Position = new(grip.X + 35, grip.Y + 20); await Task.Delay(150);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); await Task.Delay(120);
            Check(popup.PhysicalBounds == rect, "Dragging inside an application never moves the covered desktop PiP");
            cover.Close(); cover = null; Hashiko.Native.SetForegroundWindow(foreground); await Task.Delay(200);

            var list = Hashiko.Native.FindChildByClass(Hashiko.Native.GetShellWindow(), "SysListView32");
            var icons = list == IntPtr.Zero ? null : AutomationElement.FromHandle(list)
                .FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            int iconsChecked = 0;
            if (icons != null) foreach (AutomationElement icon in icons)
            {
                var b = icon.Current.BoundingRectangle; if (b.IsEmpty) continue;
                var p = new Drawing.Point((int)(b.Left + b.Width / 2), (int)(b.Top + b.Height / 2));
                if (Hashiko.Native.GetWindowClassName(WindowFromPoint(p)) != "SysListView32") continue;
                Check(!CanGrabDesktop(p), "A visible desktop icon keeps priority over the grip gesture");
                iconsChecked++; break;
            }
            observations.Add(new { type = "desktop-icon-priority", iconsChecked });
            var before = popup.PhysicalBounds;
            await DragGeneric(host, 80, 35);
            Check(popup.PhysicalBounds.X == before.X + 80 && popup.PhysicalBounds.Y == before.Y + 35,
                "Real empty-desktop grip drag moves the behind-icons panel");
            Check(settings.PictureInPictureX == popup.PhysicalBounds.X && settings.PictureInPictureY == popup.PhysicalBounds.Y,
                "Desktop grip drag persists physical position");

            var current = popup.PhysicalBounds;
            var grab = new Drawing.Point(current.X + current.Width / 2, current.Y + (int)Math.Round(13 * current.Width / 360d));
            int menus = 0; popup.MenuRequested += _ => menus++;
            Forms.Cursor.Position = grab; mouse_event(8, 0, 0, 0, UIntPtr.Zero); await Task.Delay(200);
            mouse_event(16, 0, 0, 0, UIntPtr.Zero);
            await Wait(() => Task.FromResult(menus > 0), "desktop grip context menu delivery", 6);
            await Task.Delay(100);
            Check(menus == 1, "The desktop grip requests exactly one existing PiP context menu");
            var delayedClick = Task.Run(() =>
            {
                Thread.Sleep(100);
                mouse_event(8, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(150);
                mouse_event(16, 0, 0, 0, UIntPtr.Zero);
            });
            Thread.Sleep(1400); // Deliberately exceed the UI-thread hook timeout.
            await delayedClick;
            await Wait(() => Task.FromResult(menus == 2), "grip survives a busy WPF dispatcher", 6);
            Check(menus == 2, "Desktop grip input survives a blocked WPF renderer without losing its hook");
            for (int i = 0; i < 3; i++)
            {
                int expected = menus + 1;
                mouse_event(8, 0, 0, 0, UIntPtr.Zero); await Task.Delay(80);
                mouse_event(16, 0, 0, 0, UIntPtr.Zero);
                await Wait(() => Task.FromResult(menus == expected), "repeated desktop grip menu", 6);
            }
            Check(menus == 5, "Repeated desktop right clicks each deliver one menu");


            host.Engine.SetPresentationVisible(false); await Task.Delay(200);
            Check(!popup.Active && !Hashiko.Native.IsWindowVisible(wall) && !host.Engine.SystemResourcesSampling,
                "Hiding the companion hides the desktop host and stops work");
            host.Engine.SetPresentationVisible(true); await Wait(() => Task.FromResult(popup.Active), "desktop PiP resumes");
            Check(popup.IsDesktopLayered && Hashiko.Native.IsWindowVisible(wall), "Resume restores the same desktop host");

            Hashiko.Native.HideWindowNA(popup.Hwnd);
            Hashiko.Native.SetParent(popup.Hwnd, IntPtr.Zero);
            popup.RefreshPlacement();
            await Wait(() => Task.FromResult(popup.IsDesktopLayered && popup.Active &&
                Hashiko.Native.IsWindowVisible(popup.Hwnd)), "desktop parent loss recovers", 12);
            await Wait(async () => {
                var sample = (await GenericWidget(host)).GetProperty("snapshot");
                return sample.ValueKind == JsonValueKind.Object && sample.GetProperty("cpu").ValueKind == JsonValueKind.Number;
            }, "resource sampling resumes after desktop reattachment", 15);
            Check(!Hashiko.Native.IsTopmost(popup.Hwnd), "Parent recovery never falls back to a topmost window");
            Check(host.Engine.SystemResourcesSampling, "Recovered desktop PiP resumes the existing resource sampler");
            Check(popup.PhysicalBounds == current, "Desktop parent recovery retains the saved physical position");
            DesktopCapture(popup, Path.Combine(output, "restored-desktop.png"));
            success = true;
        }
        catch (Exception ex) { failure = ex.ToString(); throw; }
        finally
        {
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); Forms.Cursor.Position = cursor; cover?.Close();
            if (Hashiko.Native.IsWindow(foreground)) Hashiko.Native.SetForegroundWindow(foreground);
            File.WriteAllText(Path.Combine(output, "verification.json"), JsonSerializer.Serialize(new {
                passed = success, checks, assertions = passed, observations, failure,
                actual_desktop_ancestry = true, actual_application_overlap = true,
                actual_mouse_drag = true, isolated_settings = true
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
