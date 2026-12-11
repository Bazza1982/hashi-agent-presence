using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows;
using Hashiko.Pipeline;
using Hashiko.Presence;

namespace Hashiko;

/// <summary>
/// --wallcheck verifies real desktop ancestry, z-order, geometry, and recovery.
/// Brightness similarity alone cannot distinguish wallpaper from an icon-covering window.
/// </summary>
public static class WallTest
{
    public static int Run()
    {
        var sb = new StringBuilder();
        void Line(string s) { sb.AppendLine(s); try { Console.WriteLine(s); } catch { } }
        var failed = 0;
        void Check(bool ok, string label) { Line((ok ? "PASS: " : "FAIL: ") + label); if (!ok) failed++; }
        var settings = AppSettings.Load();
        var monitors = Native.EnumerateMonitors();
        if (monitors.Count == 0) return 1;
        var monitor = monitors[monitors.Count > 1 ? 1 : 0].rcWork;
        var bounds = new Rectangle(monitor.Left, monitor.Top,
            monitor.Right - monitor.Left, monitor.Bottom - monitor.Top);
        var win = new CompanionWindow(settings);
        try
        {
            win.Engine.SetSceneClips(new SceneClipSource(settings));
            win.Engine.SetVolume(0);
            win.Engine.PlayPhase(Phase.Day);
            foreach (var form in new[] { CompanionForm.Full, CompanionForm.Half,
                CompanionForm.Pet, CompanionForm.Full })
            {
                win.ApplyForm(form, bounds);
                Pump(900);
                win.HealthCheck();
                var actual = Native.GetWindowRect(win.WindowHwnd);
                var expected = CompanionLayout.For(form, bounds, settings);
                Check(actual.Left == expected.Left && actual.Top == expected.Top &&
                    actual.Right - actual.Left == expected.Width &&
                    actual.Bottom - actual.Top == expected.Height, form + " physical geometry");
                if (form == CompanionForm.Pet)
                    Check(Native.IsTopmost(win.WindowHwnd) && !Native.IsWallpaperSurface(win.WindowHwnd),
                        "Pet stays floating");
                else
                    Check(Native.IsWindowVisible(win.WindowHwnd) && Native.IsWallpaperSurface(win.WindowHwnd),
                        form + " visible below Explorer icons");
            }
            var wallpaperParent = Native.GetParent(win.WindowHwnd);
            win.Hide();
            Pump(150);
            Check(!Native.IsWindowVisible(win.WindowHwnd) &&
                (Native.GetWindowClassName(wallpaperParent) != "HashikoWallHost" ||
                 !Native.IsWindowVisible(wallpaperParent)), "pause hides the opaque host too");
            win.ApplyForm(CompanionForm.Full, bounds);
            Pump(200);
            Check(Native.IsWindowVisible(win.WindowHwnd) && Native.IsWallpaperSurface(win.WindowHwnd),
                "resume restores wallpaper below icons");
            CompanionWindow.PreferIconLayer = false;
            win.SetIconLayerStrategy(true);
            Pump(200);
            Check(!Native.IsWindowVisible(win.WindowHwnd), "unavailable desktop never covers icons");
            CompanionWindow.PreferIconLayer = true;
            win.HealthCheck();
            Pump(300);
            Check(Native.IsWindowVisible(win.WindowHwnd) && Native.IsWallpaperSurface(win.WindowHwnd),
                "hidden surface recovers into real desktop layer");
            Line("Real icon drag, hit-testing and screen appearance require the separate live gesture check.");
        }
        finally
        {
            CompanionWindow.PreferIconLayer = true;
            win.Engine.StopAll();
            win.Close();
            Save(sb);
        }
        return failed == 0 ? 0 : 1;
    }

    private static double PrintWindowAvg(IntPtr hwnd)
    {
        try
        {
            var r = Native.GetWindowRect(hwnd);
            int w = Math.Max(1, r.Right - r.Left), h = Math.Max(1, r.Bottom - r.Top);
            using var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                PrintWindow(hwnd, hdc, 2);
                g.ReleaseHdc(hdc);
            }
            return RegionAvg(bmp);
        }
        catch
        {
            return -1;
        }
    }

    private static string ScreenGrid(System.Drawing.Rectangle rect)
    {
        try
        {
            using var bmp = new Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height));
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(rect.X, rect.Y, 0, 0, bmp.Size);
            }
            var sb = new StringBuilder();
            int cols = 4, rows = 4;
            for (int gy = 0; gy < rows; gy++)
            {
                for (int gx = 0; gx < cols; gx++)
                {
                    double total = 0; long n = 0;
                    for (int y = gy * bmp.Height / rows + 8; y < (gy + 1) * bmp.Height / rows - 8; y += 12)
                    {
                        for (int x = gx * bmp.Width / cols + 8; x < (gx + 1) * bmp.Width / cols - 8; x += 12)
                        {
                            var c = bmp.GetPixel(x, y);
                            total += (c.R + c.G + c.B) / 3.0;
                            n++;
                        }
                    }
                    sb.Append(n > 0 ? $"{total / n,6:F0} " : "   n/a ");
                }
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
        catch
        {
            return "grid capture failed";
        }
    }

    /// <summary>Capture a window's own content via PrintWindow to a PNG.</summary>
    public static void CaptureWindowPng(IntPtr hwnd, string path)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var r = Native.GetWindowRect(hwnd);
            int w = Math.Max(1, r.Right - r.Left), h = Math.Max(1, r.Bottom - r.Top);
            using var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                PrintWindow(hwnd, hdc, 2);
                g.ReleaseHdc(hdc);
            }
            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception ex)
        {
            Logger.Error($"capture window failed: {ex.Message}");
        }
    }

    /// <summary>Capture the given physical screen region to a PNG (in-process, DPI-aware).</summary>
    public static void CaptureRegion(System.Drawing.Rectangle rect, string path)
    {
        using var bmp = new Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height));
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(rect.X, rect.Y, 0, 0, bmp.Size);
        }
        var dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static double ScreenRegionAvg(System.Drawing.Rectangle rect)
    {
        try
        {
            using var bmp = new Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height));
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(rect.X, rect.Y, 0, 0, bmp.Size);
            }
            return RegionAvg(bmp);
        }
        catch
        {
            return -1;
        }
    }

    private static double RegionAvg(Bitmap bmp)
    {
        double total = 0;
        long n = 0;
        int step = 24;
        for (int y = 0; y < bmp.Height; y += step)
        {
            for (int x = 0; x < bmp.Width; x += step)
            {
                var c = bmp.GetPixel(x, y);
                total += (c.R + c.G + c.B) / 3.0;
                n++;
            }
        }
        return n > 0 ? total / n : -1;
    }

    private static void Pump(int milliseconds)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds)
        };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static void Save(StringBuilder sb)
    {
        try
        {
            var dir = Path.Combine(AppSettings.AppDataDir, "logs");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "wallcheck.txt"), sb.ToString());
        }
        catch { }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lp);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
}
