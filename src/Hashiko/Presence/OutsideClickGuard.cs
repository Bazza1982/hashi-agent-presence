using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Point = System.Drawing.Point;

namespace Hashiko.Presence;

/// <summary>Observe outside presses only while the quick panel exists; never consume input.</summary>
internal sealed class OutsideClickGuard : IDisposable
{
    private readonly Window _window;
    private readonly Func<Point, bool> _inside;
    private readonly Action _close;
    private readonly HookProc _proc;
    private IntPtr _hook;
    private bool _disposed, _closing;
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    public OutsideClickGuard(Window window, Func<Point, bool> inside, Action close)
    {
        _window = window; _inside = inside; _close = close; _proc = Observe;
        window.SourceInitialized += (_, _) => _hook = SetWindowsHookEx(14, _proc, GetModuleHandle(null), 0);
    }
    private IntPtr Observe(int code, IntPtr message, IntPtr data)
    {
        if (!_disposed && !_closing && code >= 0 && message.ToInt64() is 0x201 or 0x204 or 0x207)
        {
            var p = Marshal.PtrToStructure<NativePoint>(data);
            if (!_inside(new Point(p.X, p.Y)))
            {
                _closing = true;
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_disposed) _close(); }));
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
    }
}
