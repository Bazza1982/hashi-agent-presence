using System;
using System.Runtime.InteropServices;

namespace Hashiko;

public static class Native
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_CHILD = 0x40000000;
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_CLIPSIBLINGS = 0x04000000;
    public const int WS_CLIPCHILDREN = 0x02000000;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WM_NCHITTEST = 0x0084;
    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_RBUTTONUP = 0x0205;
    public const int WM_POWERBROADCAST = 0x0218;
    public const int PBT_POWERSETTINGCHANGE = 0x8013;
    public const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
    public static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    public static readonly IntPtr HTTRANSPARENT = new(-1);
    public const int LWA_ALPHA = 0x2;
    public const int SWP_NOSIZE = 0x0001;
    public const int SWP_NOMOVE = 0x0002;
    public const int SWP_NOZORDER = 0x0004;
    public const int SWP_NOACTIVATE = 0x0010;
    public const int SWP_SHOWWINDOW = 0x0040;
    public const int SWP_FRAMECHANGED = 0x0020;

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POWERBROADCAST_SETTING
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, uint Flags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

    public static bool TryReadConsoleDisplayState(IntPtr lParam, out int state)
    {
        state = 1;
        if (lParam == IntPtr.Zero) return false;
        var header = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(lParam);
        if (header.PowerSetting != GUID_CONSOLE_DISPLAY_STATE || header.DataLength < sizeof(int))
            return false;
        var offset = (int)Marshal.OffsetOf<POWERBROADCAST_SETTING>(nameof(POWERBROADCAST_SETTING.Data));
        state = Marshal.ReadInt32(lParam, offset);
        return true;
    }


    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string? lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint crColor);

    private static WndProcDelegate? _hostWndProc;
    private static bool _hostClassRegistered;

    public static IntPtr FindWindowTop(string className) => FindWindow(className, null);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd); // GW_HWNDPREV=3

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetParent(IntPtr hWnd);

    public static void AddExStyles(IntPtr hwnd, long styles)
    {
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(ex | styles));
    }

    public static void SetNoActivate(IntPtr hwnd, bool noActivate)
    {
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        if (noActivate) ex |= WS_EX_NOACTIVATE;
        else ex &= ~(long)WS_EX_NOACTIVATE;
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>Remove WS_EX_TOPMOST (a child of WorkerW must never be topmost).</summary>
    public static void RemoveTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(ex & ~(long)WS_EX_TOPMOST));
    }

    /// <summary>Undo AddChildStyle: restore a popup top-level style set.</summary>
    public static void RemoveChildStyle(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return;
        long style = GetWindowLongPtr64(hWnd, GWL_STYLE).ToInt64();
        style = (style & ~(long)(WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN)) | (long)WS_POPUP;
        SetWindowLongPtr64(hWnd, GWL_STYLE, new IntPtr(style));
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    public static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);
    public static bool IsTopmost(IntPtr hWnd) =>
        hWnd != IntPtr.Zero &&
        (GetWindowLongPtr64(hWnd, GWL_EXSTYLE).ToInt64() & (long)WS_EX_TOPMOST) != 0;
    public static string GetWindowClassName(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return "";
        var sb = new System.Text.StringBuilder(128);
        GetClassName(hWnd, sb, 128);
        return sb.ToString();
    }

    /// <summary>
    /// True when the window belongs to the desktop/shell band. On Win11 24H2+
    /// ("raised desktop") this band renders the wallpaper ABOVE windows placed
    /// at HWND_BOTTOM, which is why the wall must sit in the normal band instead.
    /// </summary>
    public static bool IsDesktopBandWindow(IntPtr hWnd) =>
        GetWindowClassName(hWnd) is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "WallpaperHost";

    public static long GetExStyle(IntPtr hwnd) =>
        hwnd != IntPtr.Zero ? GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64() : 0;

    public static RECT GetWindowRect(IntPtr hWnd)
    {
        GetWindowRect(hWnd, out var r);
        return r;
    }

    public static IntPtr FindChildByClass(IntPtr parent, string className)
    {
        IntPtr result = IntPtr.Zero;
        EnumChildWindows(parent, (h, _) =>
        {
            var sb = new System.Text.StringBuilder(256);
            GetClassName(h, sb, 256);
            if (sb.ToString() == className && IsWindowVisible(h))
            {
                var r = GetWindowRect(h);
                if (r.Right - r.Left > 500 && r.Bottom - r.Top > 500)
                {
                    result = h;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnableWindow(IntPtr hWnd, bool enable);

    public static IntPtr GetFirstChild(IntPtr parent) => FindWindowEx(parent, IntPtr.Zero, null!, null);
    public static IntPtr GetNextChild(IntPtr parent, IntPtr after) => FindWindowEx(parent, after, null!, null);

    /// <summary>
    /// Route all mouse input past a child window (used for the WebView2
    /// surface, so the DC keeps its click-through / drag behaviour).
    /// </summary>
    public static void DisableChildInput(IntPtr child)
    {
        if (child == IntPtr.Zero) return;
        try { EnableWindow(child, false); } catch { }
    }

    public static void AddChildStyle(IntPtr hWnd)
    {
        long style = GetWindowLongPtr64(hWnd, GWL_STYLE).ToInt64();
        style = (style & ~(long)WS_POPUP) | (long)(WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN);
        SetWindowLongPtr64(hWnd, GWL_STYLE, new IntPtr(style));
    }

    public static void SetClickThrough(IntPtr hwnd, bool on)
    {
        long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        if (on) ex |= WS_EX_TRANSPARENT | (long)WS_EX_NOACTIVATE;
        else ex &= ~(WS_EX_TRANSPARENT | (long)WS_EX_NOACTIVATE);
        // WS_EX_TRANSPARENT drives the DWM into a layered composition path on
        // Win11 26H2 "raised desktop"; once layered, the window never paints.
        ex &= ~(long)WS_EX_LAYERED;
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>
    /// Defensively strip the styles that poison DWM composition (layered) and
    /// mouse hit-testing (transparent). Click-through is done via WM_NCHITTEST
    /// instead, which does not change the composition path.
    /// </summary>
    public static void ClearWallStyles(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        ex &= ~(long)(WS_EX_LAYERED | WS_EX_TRANSPARENT);
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    // Raised desktop (Win11 24H2+): a WS_EX_LAYERED child of Progman placed
    // above Explorer's WorkerW wallpaper layer and below SHELLDLL_DefView.
    public static IntPtr CreateWallpaperHost(IntPtr parent, int x, int y, int w, int h)
    {
        if (!_hostClassRegistered)
        {
            var wndProc = new WndProcDelegate(DefWindowProc);
            _hostWndProc = wndProc; // root the delegate: its unmanaged thunk must live forever
            var wc = new WNDCLASS
            {
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
                hInstance = Marshal.GetHINSTANCE(typeof(Native).Module),
                hbrBackground = CreateSolidBrush(0),
                lpszClassName = "HashikoWallHost"
            };
            RegisterClass(ref wc);
            _hostClassRegistered = true;
        }

        return CreateWindowEx(
            (uint)(WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW),
            "HashikoWallHost", "hashiko-wall-host",
            (uint)(WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN),
            x, y, w, h, parent, IntPtr.Zero, Marshal.GetHINSTANCE(typeof(Native).Module), IntPtr.Zero);
    }

    public static bool HasExStyle(IntPtr hwnd, long style)
    {
        if (hwnd == IntPtr.Zero) return false;
        return (GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64() & style) != 0;
    }

    public static bool MakeOpaqueLayered(IntPtr hwnd)
    {
        return hwnd != IntPtr.Zero && SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
    }

    /// <summary>
    /// A desktop overlay uses a color-keyed native bridge. WPF's per-pixel
    /// layered child is not composed by the raised Windows 11 desktop.
    /// The non-layered WPF surface paints clear pixels as black instead.
    /// </summary>
    public static bool MakeColorKeyLayered(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && SetLayeredWindowAttributes(hwnd, 0, 255, 0x1 | LWA_ALPHA);

    public static void PaintHost(IntPtr hwnd)
    {
        try
        {
            RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, 0x85);
            UpdateWindow(hwnd);
        }
        catch { }
    }

    private static WndProcDelegate? _testChildProc;
    private static bool _testChildRegistered;

    public static IntPtr CreateSolidChild(IntPtr parent, int x, int y, int w, int h, uint color)
    {
        if (!_testChildRegistered)
        {
            var dlg = new WndProcDelegate(DefWindowProc);
            _testChildProc = dlg;
            var wc = new WNDCLASS
            {
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(dlg),
                hInstance = Marshal.GetHINSTANCE(typeof(Native).Module),
                hbrBackground = CreateSolidBrush(color),
                lpszClassName = "HashikoTestChild"
            };
            RegisterClass(ref wc);
            _testChildRegistered = true;
        }
        return CreateWindowEx(0, "HashikoTestChild", "testchild",
            (uint)(WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS), x, y, w, h, parent, IntPtr.Zero,
            Marshal.GetHINSTANCE(typeof(Native).Module), IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public static void ShowWindowNA(IntPtr hwnd) => ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE

    public static void KillWindow(IntPtr hwnd)
    {
        try { DestroyWindow(hwnd); } catch { }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    public static IntPtr WallpaperInsertAfter(IntPtr parent)
    {
        var icons = FindWindowEx(parent, IntPtr.Zero, "SHELLDLL_DefView", null);
        return icons != IntPtr.Zero ? icons : HWND_BOTTOM;
    }

    public static void HideWindowNA(IntPtr hwnd) => ShowWindow(hwnd, 0);

    /// <summary>Verify real desktop ancestry and sibling order, not a cached flag.</summary>
    public static bool IsWallpaperSurface(IntPtr hwnd)
    {
        if (!IsWindow(hwnd) || (GetWindowLongPtr64(hwnd, GWL_STYLE).ToInt64() & WS_CHILD) == 0)
            return false;
        var parent = GetParent(hwnd);
        var shell = GetShellWindow();
        if (GetWindowClassName(parent) == "HashikoWallHost")
        {
            if (GetParent(parent) != shell || !HasExStyle(parent, WS_EX_LAYERED)) return false;
            for (var above = GetWindow(parent, 3); above != IntPtr.Zero; above = GetWindow(above, 3))
                if (GetWindowClassName(above) == "SHELLDLL_DefView") return true;
            return false;
        }
        GetWindowThreadProcessId(shell, out var shellPid);
        GetWindowThreadProcessId(parent, out var parentPid);
        return shellPid != 0 && parentPid == shellPid && GetWindowClassName(parent) == "WorkerW" &&
            FindWindowEx(parent, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero;
    }

    public static IntPtr FindWallpaperWorkerW()
    {
        // On this Windows build FindWindow("Progman") can return NULL even
        // though the shell window exists. GetShellWindow always returns the
        // real Progman; use it first and fall back to FindWindow.
        var progman = GetShellWindow();
        if (progman == IntPtr.Zero || GetWindowClassName(progman) != "Progman")
            progman = FindWindow("Progman", null);

        if (progman != IntPtr.Zero)
        {
            // Raise/split the wallpaper out of DefView, making its icon background
            // transparent. Do NOT send (0xD,0): that tears the layer down again.
            SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0x0002, 1000, out _);
            var raisedIcons = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (raisedIcons != IntPtr.Zero && HasExStyle(progman, 0x00200000))
                return progman;

            // Classic layout: Progman -> SHELLDLL_DefView (icons) + WorkerW
            // (wallpaper). A child of WorkerW is above the wallpaper and below
            // the icon list, which is exactly the DC Full/Half target layer.
            var defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
            {
                var worker = FindWindowEx(progman, defView, "WorkerW", null);
                if (worker != IntPtr.Zero) return worker;
                // Raised desktop: icons are a layered direct child of Progman.
                // Attach as their sibling, explicitly BELOW them.
                return progman;
            }
        }

        // Legacy fallback: File Explorer also has DefViews; never use those.
        GetWindowThreadProcessId(progman, out var shellPid);
        var result = IntPtr.Zero;
        EnumWindows((top, _) =>
        {
            GetWindowThreadProcessId(top, out var topPid);
            var defView = FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellPid != 0 && topPid == shellPid &&
                GetWindowClassName(top) == "WorkerW" && defView != IntPtr.Zero)
            {
                var next = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                if (next != IntPtr.Zero)
                {
                    result = next;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    // ---- DPI-independent monitor geometry (always physical pixels) ----

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    public const int MONITOR_DEFAULTTONEAREST = 2;
    public const uint MONITORINFOF_PRIMARY = 0x1;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    /// <summary>
    /// All monitors in physical pixels, primary first, others in system order.
    /// Unlike WinForms Screen this never depends on the thread DPI context.
    /// </summary>
    public static System.Collections.Generic.List<MONITORINFOEX> EnumerateMonitors()
    {
        var all = new System.Collections.Generic.List<MONITORINFOEX>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, hdc, rc, l) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
            if (GetMonitorInfo(h, ref mi)) all.Add(mi);
            return true;
        }, IntPtr.Zero);

        var primary = new System.Collections.Generic.List<MONITORINFOEX>();
        var rest = new System.Collections.Generic.List<MONITORINFOEX>();
        foreach (var m in all)
        {
            if ((m.dwFlags & MONITORINFOF_PRIMARY) != 0) primary.Add(m);
            else rest.Add(m);
        }
        primary.AddRange(rest);
        return primary;
    }

    /// <summary>Work area (physical px) of the monitor containing or nearest
    /// to the given point. Default RECT when the call fails.</summary>
    public static RECT GetWorkAreaAt(int x, int y)
    {
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
        var h = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        return h != IntPtr.Zero && GetMonitorInfo(h, ref mi) ? mi.rcWork : default;
    }

    /// <summary>Device name (\\.\DISPLAYn) of the monitor containing or
    /// nearest to the given point; "" when the call fails.</summary>
    public static string GetMonitorDeviceAt(int x, int y)
    {
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
        var h = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        return h != IntPtr.Zero && GetMonitorInfo(h, ref mi) ? mi.szDevice ?? "" : "";
    }

    /// <summary>Virtual screen bounds (physical px) as a fallback.</summary>
    public static RECT GetVirtualScreen()
    {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77);
        return new RECT { Left = x, Top = y, Right = x + GetSystemMetrics(78), Bottom = y + GetSystemMetrics(79) };
    }

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>Effective DPI scale of the monitor containing/nearest to the
    /// point, as a multiplier (1.0 = 96 DPI). DPI-context independent.</summary>
    public static double GetMonitorScaleAt(int x, int y)
    {
        try
        {
            var h = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
            if (h != IntPtr.Zero && GetDpiForMonitor(h, 0, out var dx, out _) == 0)
            {
                var s = dx / 96.0;
                if (s > 0.1 && s < 10) return s;
            }
        }
        catch { }
        return 1.0;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int w, int h);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    /// <summary>Round the corners of an opaque window via a window region.
    /// The system owns the region afterwards; do not delete it.</summary>
    public static void SetRoundedRegion(IntPtr hwnd, int width, int height, int radius)
    {
        try
        {
            var rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
            SetWindowRgn(hwnd, rgn, true);
        }
        catch { }
    }
}
