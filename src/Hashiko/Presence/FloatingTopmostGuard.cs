using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Hashiko.Presence;

/// <summary>Keep the communicator in the topmost desktop band without taking focus.</summary>
internal sealed class FloatingTopmostGuard : IDisposable
{
    private readonly Window _window;
    private readonly DispatcherTimer _timer;
    private readonly WinEventProc _callback;
    private IntPtr _foregroundHook, _showHook;
    private int _pending;
    private bool _disposed;
    public IntPtr LastExternalForeground { get; private set; } = Native.GetForegroundWindow();
    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr dll,
        WinEventProc callback, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    public FloatingTopmostGuard(Window window)
    {
        _window = window;
        _callback = OnEvent;
        _timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
            { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Raise();
        window.SourceInitialized += (_, _) => Attach();
        window.IsVisibleChanged += (_, _) => { if (window.IsVisible) Raise(); };
        window.Closed += (_, _) => Dispose();
        _timer.Start();
    }
    private void Attach()
    {
        const uint flags = 0x0002; // out of context, skip this process
        _foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, _callback, 0, 0, flags);
        _showHook = SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, _callback, 0, 0, flags);
        Raise();
    }
    private void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        if (_disposed || hwnd == IntPtr.Zero || (evt == 0x8002 && (obj != 0 || child != 0 || GetAncestor(hwnd, 2) != hwnd)))
            return;
        if (evt == 3) LastExternalForeground = hwnd;
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            Interlocked.Exchange(ref _pending, 0);
            Raise();
        }));
    }
    public void Raise()
    {
        if (_disposed || !_window.IsVisible) return;
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (Native.GetParent(hwnd) != IntPtr.Zero)
        {
            Native.SetParent(hwnd, IntPtr.Zero);
            Native.RemoveChildStyle(hwnd);
        }
        _window.Topmost = true;
        Native.AddExStyles(hwnd, Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _timer.Stop();
        if (_foregroundHook != IntPtr.Zero) UnhookWinEvent(_foregroundHook);
        if (_showHook != IntPtr.Zero) UnhookWinEvent(_showHook);
    }
}
