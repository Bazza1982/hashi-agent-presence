using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Hashiko.Presence;

/// <summary>
/// Explorer owns input above wallpaper children. A dedicated message pump
/// observes only the exposed desktop grip; WPF and icon queries stay on the
/// dispatcher so a busy renderer cannot make Windows time out the mouse hook.
/// </summary>
internal sealed class DesktopGripInput : IDisposable
{
    private const uint StateMessage = 0x8001, QuitMessage = 0x0012;
    private readonly Dispatcher _dispatcher;
    private readonly Func<Rectangle> _bounds;
    private readonly Action<Point> _begin, _move, _menu;
    private readonly Action _end;
    private readonly MouseProc _callback;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook; // Owned only by the message-pump thread.
    private int _generation;
    private volatile bool _enabled, _disposed, _dragging, _pendingMove;
    private volatile BoundsSnapshot _grip = new(Rectangle.Empty);
    private volatile PositionSnapshot _latest = new(Point.Empty);
    private volatile RightGesture? _right;

    private sealed record BoundsSnapshot(Rectangle Value);
    private sealed record PositionSnapshot(Point Value);
    private sealed class RightGesture
    {
        internal IntPtr Target;
        internal Point Down;
        internal bool Allowed;
    }

    internal DesktopGripInput(Dispatcher dispatcher, Func<Rectangle> bounds,
        Action<Point> begin, Action<Point> move, Action end, Action<Point> menu)
    {
        _dispatcher = dispatcher; _bounds = bounds;
        _begin = begin; _move = move; _end = end; _menu = menu;
        _callback = Observe;
    }

    internal void RefreshBounds() => _grip = new(_bounds());

    internal void Enable(bool enabled)
    {
        if (_disposed) return;
        if (enabled) RefreshBounds();
        if (_enabled == enabled) return;
        _enabled = enabled;
        Interlocked.Increment(ref _generation);
        if (!enabled)
        {
            if (_dragging) { _dragging = false; _end(); }
            _right = null; _pendingMove = false;
        }
        if (_thread == null && enabled)
        {
            _thread = new Thread(Pump) { IsBackground = true, Name = "Desktop PiP grip" };
            _thread.Start();
        }
        var id = Volatile.Read(ref _threadId);
        if (id != 0) PostThreadMessage(id, StateMessage, UIntPtr.Zero, IntPtr.Zero);
    }

    private void Pump()
    {
        try
        {
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // Create the thread queue before publishing its ID.
            Volatile.Write(ref _threadId, GetCurrentThreadId());
            ApplyHookState();
            while (!_disposed && GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
                if (message.Message == StateMessage) ApplyHookState();
        }
        finally
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero; Volatile.Write(ref _threadId, 0);
        }
    }

    private void ApplyHookState()
    {
        if (_enabled && !_disposed && _hook == IntPtr.Zero)
        {
            _hook = SetWindowsHookEx(14, _callback, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) Logger.Warn("desktop PiP grip input unavailable");
        }
        else if ((!_enabled || _disposed) && _hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero;
        }
    }

    internal static bool CanGrab(Point point)
    {
        var target = WindowFromPoint(point);
        if (!IsDesktopTarget(target)) return false;
        try
        {
            // Query Explorer directly: FromPoint can return the visible WPF
            // overlay instead of the icon list which owns native hit testing.
            var request = new CacheRequest { TreeScope = TreeScope.Element };
            request.Add(AutomationElement.BoundingRectangleProperty);
            using (request.Activate())
            {
                var icons = AutomationElement.FromHandle(target).FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                foreach (AutomationElement icon in icons)
                    if (icon.Cached.BoundingRectangle.Contains(point.X, point.Y)) return false;
            }
            return true;
        }
        catch { }
        return false; // Leave unknown icon gestures to Explorer.
    }

    private static bool IsDesktopTarget(IntPtr hwnd)
    {
        if (Native.GetWindowClassName(hwnd) != "SysListView32" ||
            Native.GetWindowClassName(Native.GetParent(hwnd)) != "SHELLDLL_DefView") return false;
        var root = Native.GetParent(Native.GetParent(hwnd));
        GetWindowThreadProcessId(root, out var owner);
        GetWindowThreadProcessId(Native.GetShellWindow(), out var shell);
        return owner != 0 && owner == shell &&
            Native.GetWindowClassName(root) is "Progman" or "WorkerW";
    }

    private void Post(Action action)
    {
        int generation = Volatile.Read(ref _generation);
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_disposed && _enabled && generation == Volatile.Read(ref _generation)) action();
        }));
    }

    private IntPtr Observe(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && _enabled && !_disposed)
        {
            var point = Marshal.PtrToStructure<MouseData>(data).Point;
            int msg = message.ToInt32();
            if (msg == 0x0204 && _grip.Value.Contains(point) && IsDesktopTarget(WindowFromPoint(point)))
            {
                // Hold only this grip candidate while the dispatcher checks icons.
                // If an icon owns it, forward its down/up messages in original order.
                var gesture = new RightGesture { Target = WindowFromPoint(point), Down = point };
                _right = gesture;
                Post(() =>
                {
                    gesture.Allowed = _bounds().Contains(point) && CanGrab(point);
                    if (!gesture.Allowed) ForwardRight(gesture.Target, gesture.Down, down: true);
                });
                return new IntPtr(1);
            }
            if (msg == 0x0201)
            {
                if (_grip.Value.Contains(point) && IsDesktopTarget(WindowFromPoint(point)))
                    Post(() =>
                    {
                        if (!_bounds().Contains(point) || !CanGrab(point)) return;
                        if ((GetAsyncKeyState(1) & 0x8000) == 0) return;
                        SendMessageTimeout(WindowFromPoint(point), 0x001F, IntPtr.Zero, IntPtr.Zero,
                            2, 50, out _); // Cancel only the empty-desktop selection gesture.
                        _dragging = true; _begin(point);
                    });
            }
            else if (msg == 0x0200 && _dragging)
            {
                _latest = new(point);
                if (!_pendingMove)
                {
                    _pendingMove = true;
                    Post(() => { _pendingMove = false; if (_dragging) _move(_latest.Value); });
                }
            }
            else if (msg == 0x0202 && _dragging)
            {
                _dragging = false;
                Post(() => { _move(point); _end(); });
            }
            else if (msg == 0x0205)
            {
                var gesture = _right;
                if (gesture != null)
                {
                    _right = null;
                    Post(() =>
                    {
                        if (!gesture.Allowed) ForwardRight(gesture.Target, point, down: false);
                        else if (_bounds().Contains(point) && IsDesktopTarget(WindowFromPoint(point))) _menu(point);
                    });
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    private static void ForwardRight(IntPtr target, Point point, bool down)
    {
        if (!Native.IsWindow(target) || !IsDesktopTarget(target)) return;
        ScreenToClient(target, ref point);
        int flags = down ? 2 : 0;
        if ((GetAsyncKeyState(16) & 0x8000) != 0) flags |= 4;
        if ((GetAsyncKeyState(17) & 0x8000) != 0) flags |= 8;
        long packed = ((long)(ushort)point.Y << 16) | (ushort)point.X;
        PostMessage(target, down ? 0x0204u : 0x0205u, new IntPtr(flags), new IntPtr(packed));
    }

    public void Dispose()
    {
        if (_disposed) return;
        Enable(false); _disposed = true;
        var id = Volatile.Read(ref _threadId);
        if (id != 0) PostThreadMessage(id, QuitMessage, UIntPtr.Zero, IntPtr.Zero);
    }

    private delegate IntPtr MouseProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public Point Point; public uint Mouse, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MessageData
    {
        public IntPtr Hwnd; public uint Message; public UIntPtr WParam; public IntPtr LParam;
        public uint Time; public Point Point; public uint Private;
    }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, MouseProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern int GetMessage(out MessageData message, IntPtr hwnd, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out MessageData message, IntPtr hwnd, uint first, uint last, uint flags);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, UIntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? module);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg,
        IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
}
