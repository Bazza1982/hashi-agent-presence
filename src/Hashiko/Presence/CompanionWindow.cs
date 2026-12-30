using System;
using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Hashiko.Pipeline;
using Point = System.Drawing.Point;
using Brushes = System.Windows.Media.Brushes;

namespace Hashiko.Presence;

/// <summary>
/// The single DC window hosting the playback engine, in one of three forms.
///   Full / Half — attached beneath the desktop icon layer: the video
///                 covers the wallpaper while icons stay visible and clickable
///                 above it; click-through via WM_NCHITTEST either way.
///   Pet         — small floating, draggable, always-on-top window that also
///                 acts as the interaction surface in this form.
/// All geometry is physical pixels; WPF DIP properties are never used for
/// placement because they are re-interpreted whenever the window DPI changes.
/// </summary>
public class CompanionWindow : Window
{
    /// <summary>
    /// Full/Half must attach below icons. A disabled diagnostic strategy hides
    /// the wallpaper instead of creating an icon-covering fullscreen fallback.
    /// </summary>
    public static bool PreferIconLayer = true;

    private readonly AppSettings _s;
    private readonly PlaybackEngine _engine;
    private IntPtr _hwnd;
    private Rectangle _lastBounds;
    /// <summary>Authoritative placement target, in physical pixels. Written
    /// before any SetWindowPos so DPI notifications re-assert the NEW rect
    /// instead of fighting it with the previous one.</summary>
    private Rectangle _target;
    private bool _placing;
    private bool _iconLayered;
    private IntPtr _wallHost;
    private IntPtr _displayPowerHandle;

    private static DateTime _workerProbeAt;
    private static IntPtr _workerProbeHandle;

    public CompanionForm Form { get; private set; } = CompanionForm.Full;

    /// <summary>
    /// True when the window is parented into the wallpaper WorkerW (renders
    /// above the wallpaper, below the icon list).
    /// </summary>
    public bool IsIconLayered => _iconLayered;

    /// <summary>"icon-layer" below desktop icons, else awaiting Explorer.</summary>
    public string PlacementStrategy => _iconLayered ? "icon-layer" : "awaiting-desktop";

    public PlaybackEngine Engine => _engine;
    public void PrepareHiddenRenderer()
    {
        if (IsLoaded) { _engine.OnHostLoaded(); return; }
        var opacity = Opacity; Opacity = 0;
        RoutedEventHandler? loaded = null;
        loaded = (_, _) => { Loaded -= loaded; Hide(); Opacity = opacity; };
        Loaded += loaded;
        Show(); // Create the existing WebView/audio owner without presenting a scene.
    }

    /// <summary>Raised when the user drags the Pet form; physical top-left.</summary>
    public event Action<Point>? PetMoved;

    /// <summary>Raised when the monitor DPI context changes; consumers re-anchor.</summary>
    public event Action? LayoutChanged;

    /// <summary>Right-click on the Pet form; physical screen point.</summary>
    public event Action<Point>? MenuRequested;

    /// <summary>Windows console display power state changed (false when monitor powers off).</summary>
    public event Action<bool>? DisplayPowerStateChanged;

    public void ApplyLanguage() => Title = Loc.T("app.title");

    public CompanionWindow(AppSettings settings)
    {
        _s = settings;
        _engine = new PlaybackEngine("dc");
        ApplyLanguage();
        Icon = Branding.ProductIdentity.WindowIcon();
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        // nominal size for the first Show; placement is always physical
        Width = 640;
        Height = 360;
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(5, 8, 5)); // CRT black #050805
        Content = _engine.Host;

        SourceInitialized += (_, _) =>
        {
            var source = (HwndSource?)PresentationSource.FromVisual(this);
            source?.AddHook(WndHook);

            var hwnd = new WindowInteropHelper(this).Handle;
            Native.AddExStyles(hwnd, (long)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            var displayGuid = Native.GUID_CONSOLE_DISPLAY_STATE;
            _displayPowerHandle = Native.RegisterPowerSettingNotification(
                hwnd, ref displayGuid, Native.DEVICE_NOTIFY_WINDOW_HANDLE);
        };
        Loaded += (_, _) => _engine.OnHostLoaded();
        IsVisibleChanged += (_, _) =>
        {
            if (_wallHost == IntPtr.Zero) return;
            if (IsVisible && _iconLayered) Native.ShowWindowNA(_wallHost);
            else Native.HideWindowNA(_wallHost);
        };
        DpiChanged += (_, _) =>
        {
            // WPF raises DpiChanged from inside SetWindowPos while a window
            // crosses a DPI boundary. Re-entering placement there is what
            // produced the old rect <-> new rect oscillation; defer instead.
            if (_placing) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                ApplyCurrent();
                LayoutChanged?.Invoke();
            }));
        };
        MouseLeftButtonDown += OnPetDragStart;
        MouseLeftButtonUp += OnPetDragEnd;
    }

    public IntPtr WindowHwnd
    {
        get
        {
            try { return new WindowInteropHelper(this).Handle; }
            catch { return IntPtr.Zero; }
        }
    }

    /// <summary>Apply a form against the given screen bounds (physical px).</summary>
    public void ApplyForm(CompanionForm form, Rectangle screen)
    {
        var target = CompanionLayout.For(form, screen, _s);
        var formChanged = Form != form;
        // identical request while visible: nothing to move, nothing to repaint
        if (!formChanged && IsVisible && target == _lastBounds) return;
        Form = form;
        _target = target;   // authoritative before Show/SetWindowPos

        if (!IsVisible) Show();
        _hwnd = new WindowInteropHelper(this).Handle;

        if (form == CompanionForm.Pet)
        {
            if (_iconLayered) ReleaseIconLayer();
            Topmost = true;
            Native.ClearWallStyles(_hwnd);
            PositionTopLevel(target, Native.HWND_TOPMOST);
        }
        else
        {
            Topmost = false;
            Native.ClearWallStyles(_hwnd);
            if (_iconLayered && !formChanged)
                RepositionInIconLayer(target);
            else
                ApplyIconLayer(target);
        }
        _lastBounds = target;
        var rr = Native.GetWindowRect(_hwnd);
        Logger.Info($"dc form={form} rect={rr.Left},{rr.Top} {rr.Right - rr.Left}x{rr.Bottom - rr.Top} iconLayer={_iconLayered}");
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(RefreshSurfaces));
    }

    private void RefreshSurfaces()
    {
        try { UpdateLayout(); } catch { }
        _engine.RefreshSurface();
    }

    /// <summary>Force the behind-icons strategy on/off (diagnostics only).</summary>
    public void SetIconLayerStrategy(bool on)
    {
        if (Form == CompanionForm.Pet) return;
        if (on) ApplyIconLayer(_lastBounds);
        else
        {
            ReleaseIconLayer();
            Native.HideWindowNA(_hwnd);
        }
    }

    /// <summary>Re-anchor the current geometry after a DPI context change.</summary>
    public void ApplyCurrent()
    {
        var target = _target.Width > 0 ? _target : _lastBounds;
        if (!IsVisible || target.Width <= 0) return;
        _hwnd = new WindowInteropHelper(this).Handle;
        if (Form == CompanionForm.Pet)
            PositionTopLevel(target, Native.HWND_TOPMOST);
        else if (_iconLayered)
            RepositionInIconLayer(target);
        else
            ApplyIconLayer(target);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(RefreshSurfaces));
    }

    /// <summary>
    /// Maintain desktop parenting and sibling order, retrying hidden surfaces.
    /// The core invokes this only while unpaused.
    /// </summary>
    public void HealthCheck()
    {
        if (_hwnd == IntPtr.Zero || !Native.IsWindow(_hwnd)) return;

        if (Form == CompanionForm.Pet)
        {
            var cur = Native.GetWindowRect(_hwnd);
            if (cur.Left != _lastBounds.X || cur.Top != _lastBounds.Y ||
                cur.Right - cur.Left != _lastBounds.Width ||
                cur.Bottom - cur.Top != _lastBounds.Height)
                PositionTopLevel(_lastBounds, Native.HWND_TOPMOST);
            return;
        }

        if (_iconLayered)
        {
            var parent = Native.GetParent(_hwnd);
            var parentClass = Native.GetWindowClassName(parent);
            if (parent == IntPtr.Zero || !Native.IsWindow(parent) ||
                (parentClass != "WorkerW" && parentClass != "Progman" && parentClass != "HashikoWallHost"))
            {
                Logger.Info($"dc: icon-layer parent lost ({parentClass}) -> re-attaching");
                ApplyIconLayer(_lastBounds);
            }
            else
            {
                RepositionInIconLayer(_lastBounds);
            }
            return;
        }

        ApplyIconLayer(_lastBounds);
    }

    private void ApplyIconLayer(Rectangle bounds)
    {
        var worker = PreferIconLayer ? FindWorkerCached() : IntPtr.Zero;
        if (worker != IntPtr.Zero)
        {
            Topmost = false;
            Native.RemoveTopmost(_hwnd);
            if (Native.GetWindowClassName(worker) == "Progman")
            {
                if (_wallHost == IntPtr.Zero || !Native.IsWindow(_wallHost))
                    _wallHost = Native.CreateWallpaperHost(worker, 0, 0, bounds.Width, bounds.Height);
                if (_wallHost == IntPtr.Zero || !Native.MakeOpaqueLayered(_wallHost))
                {
                    Native.HideWindowNA(_hwnd);
                    return;
                }
                worker = _wallHost;
            }
            // Set WS_CHILD first: popup owners must not masquerade as parents.
            Native.AddChildStyle(_hwnd);
            Native.SetParent(_hwnd, worker);
            Native.ClearWallStyles(_hwnd);
            Native.AddExStyles(_hwnd, (long)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));

            var actualParent = Native.GetParent(_hwnd);
            if (actualParent == worker)
            {
                _iconLayered = true;
                RepositionInIconLayer(bounds);
                Logger.Info($"dc: icon layer active (parent WorkerW {worker})");
                return;
            }
            Logger.Warn($"dc: icon layer reparent failed (want {worker}, got {actualParent})");
            Native.SetParent(_hwnd, IntPtr.Zero);
            Native.RemoveChildStyle(_hwnd);
        }
        _iconLayered = false;
        // Never cover icons when Explorer is unavailable. HealthCheck retries.
        Native.HideWindowNA(_hwnd);
        Logger.Warn("dc: wallpaper host unavailable; surface hidden until reattachment");
    }

    /// <summary>
    /// FindWallpaperWorkerW costs two SendMessageTimeout round-trips (~2 s on
    /// this build, where the raised desktop never answers). Cache the probe so
    /// a screen/form switch is not delayed by seconds of dead waiting.
    /// </summary>
    private static IntPtr FindWorkerCached()
    {
        var now = DateTime.UtcNow;
        if (_workerProbeHandle != IntPtr.Zero && Native.IsWindow(_workerProbeHandle) &&
            now - _workerProbeAt < TimeSpan.FromSeconds(30))
            return _workerProbeHandle;

        // Do not cache a failed probe for long: Explorer may still be
        // rebuilding the desktop right after login / a shell restart.
        if (_workerProbeHandle == IntPtr.Zero && now - _workerProbeAt < TimeSpan.FromSeconds(3))
            return IntPtr.Zero;

        _workerProbeHandle = Native.FindWallpaperWorkerW();
        _workerProbeAt = DateTime.UtcNow;
        return _workerProbeHandle;
    }

    private void RepositionInIconLayer(Rectangle bounds)
    {
        var parent = Native.GetParent(_hwnd);
        if (parent == _wallHost && _wallHost != IntPtr.Zero)
        {
            var desktop = Native.GetParent(_wallHost);
            var dr = Native.GetWindowRect(desktop);
            Native.SetWindowPos(_wallHost, Native.WallpaperInsertAfter(desktop),
                bounds.X - dr.Left, bounds.Y - dr.Top, bounds.Width, bounds.Height,
                Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
        var pr = parent != IntPtr.Zero ? Native.GetWindowRect(parent) : new Native.RECT();
        var rel = new Rectangle(bounds.X - pr.Left, bounds.Y - pr.Top, bounds.Width, bounds.Height);
        _target = bounds;
        SetPhysical(rel.X, rel.Y, rel.Width, rel.Height,
            Native.WallpaperInsertAfter(parent), bounds, verify: false);
    }

    private void ReleaseIconLayer()
    {
        if (!_iconLayered || _hwnd == IntPtr.Zero) return;
        try
        {
            Native.SetParent(_hwnd, IntPtr.Zero);
            Native.RemoveChildStyle(_hwnd);
        }
        catch { }
        if (_wallHost != IntPtr.Zero) { Native.KillWindow(_wallHost); _wallHost = IntPtr.Zero; }
        _iconLayered = false;
    }

    private void PositionTopLevel(Rectangle r, IntPtr insertAfter)
    {
        _target = r;
        SetPhysical(r.X, r.Y, r.Width, r.Height, insertAfter, r, verify: true);
    }

    /// <summary>
    /// Place the window in physical pixels only. WPF's Left/Top/Width/Height
    /// are deliberately never written: they are DIP units interpreted against
    /// whatever DPI the window currently has, so mixing them with physical
    /// placement makes the size multiply by the DPI scale on every move.
    /// </summary>
    private void SetPhysical(int x, int y, int w, int h, IntPtr insertAfter,
        Rectangle expectedScreenRect, bool verify)
    {
        if (_hwnd == IntPtr.Zero) return;
        var flags = (uint)(Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        _placing = true;
        try
        {
            Native.SetWindowPos(_hwnd, insertAfter, x, y, w, h, flags);
            if (verify)
            {
                var rr = Native.GetWindowRect(_hwnd);
                if (rr.Left != expectedScreenRect.X || rr.Top != expectedScreenRect.Y ||
                    rr.Right - rr.Left != expectedScreenRect.Width ||
                    rr.Bottom - rr.Top != expectedScreenRect.Height)
                {
                    // WPF consumed WM_DPICHANGED's suggested (DIP-scaled) rect
                    // during the call above. The window now carries the new
                    // DPI context, so a second physical placement sticks.
                    Native.SetWindowPos(_hwnd, insertAfter, x, y, w, h, flags);
                }
            }
        }
        catch { }
        finally { _placing = false; }
    }

    private IntPtr WndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_POWERBROADCAST && wParam == (IntPtr)Native.PBT_POWERSETTINGCHANGE &&
            Native.TryReadConsoleDisplayState(lParam, out var displayState))
        {
            var displayOn = !DisplayPowerPolicy.IsDisplayOff(displayState);
            Dispatcher.BeginInvoke(new Action(() => DisplayPowerStateChanged?.Invoke(displayOn)));
            return IntPtr.Zero;
        }

        // The Pet window IS the interaction surface in that form: its
        // right-click must open the same menu as the walkie-talkie.
        if (msg == Native.WM_RBUTTONUP && Form == CompanionForm.Pet)
        {
            var p = System.Windows.Forms.Cursor.Position;
            Dispatcher.BeginInvoke(new Action(() =>
                MenuRequested?.Invoke(new Point(p.X, p.Y))));
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == Native.WM_NCHITTEST && Form != CompanionForm.Pet)
        {
            handled = true;
            return Native.HTTRANSPARENT;
        }
        return IntPtr.Zero;
    }

    private void OnPetDragStart(object sender, MouseButtonEventArgs e)
    {
        if (Form != CompanionForm.Pet || e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch { }
    }

    private void OnPetDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (Form != CompanionForm.Pet) return;
        try
        {
            var r = Native.GetWindowRect(_hwnd);
            _lastBounds = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            _target = _lastBounds;
            PetMoved?.Invoke(new Point(r.Left, r.Top));
        }
        catch { }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_displayPowerHandle != IntPtr.Zero)
        {
            Native.UnregisterPowerSettingNotification(_displayPowerHandle);
            _displayPowerHandle = IntPtr.Zero;
        }
        _engine.Dispose();
        if (_wallHost != IntPtr.Zero) { Native.KillWindow(_wallHost); _wallHost = IntPtr.Zero; }
        base.OnClosed(e);
    }
}
