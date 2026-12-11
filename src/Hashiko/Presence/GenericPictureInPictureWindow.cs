using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;
using Brushes = System.Windows.Media.Brushes;

namespace Hashiko.Presence;

/// <summary>A movable fallback display, sharing the existing widget modules and native data owner.</summary>
public sealed class GenericPictureInPictureWindow : Window, IDisposable
{
    public const double DesignWidth = 360, DesignHeight = 314, GripHeight = 26;
    public readonly WebView2 View = new() { IsHitTestVisible = false, IsEnabled = false, UseLayoutRounding = false };
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly CoreWebView2Environment _environment;
    private readonly Func<IntPtr> _anchor;
    private readonly Border _grip;
    private readonly TextBlock _gripText;
    private readonly DesktopGripInput _desktopInput;
    private readonly DispatcherTimer _desktopTimer;
    private IntPtr _desktopHost;
    private DateTime _nextDesktopProbe;
    private bool _wanted, _ready, _failed, _disposed, _started, _active, _placing, _dragging, _moved;
    private System.Drawing.Point _dragCursor;
    private Rectangle _dragRect, _rect;
    private string _content = "null", _locale = "{}";
    public bool Ready => _ready;
    public bool Failed => _failed;
    public bool Active => _active;
    public bool IsDesktopLayered => _desktopHost != IntPtr.Zero && Native.IsWallpaperSurface(Hwnd);
    public Rectangle PhysicalBounds => _rect;
    public IntPtr Hwnd => new WindowInteropHelper(this).Handle;
    public event Action? ActiveChanged;
    public event Action<System.Drawing.Point>? MenuRequested;

    public GenericPictureInPictureWindow(AppSettings settings, Action save,
        CoreWebView2Environment environment, Func<IntPtr> anchor)
    {
        _settings = settings; _save = save; _environment = environment; _anchor = anchor;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false; Background = Brushes.Black;
        ShowInTaskbar = false; ShowActivated = false; Topmost = false;
        Width = DesignWidth; Height = DesignHeight; Opacity = 0; IsHitTestVisible = false;
        Icon = Branding.ProductIdentity.WindowIcon();
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(GripHeight) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _gripText = new TextBlock { Text = "⠿", FontSize = 14,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB9,0xE8,0xF3)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _grip = new Border { Child = _gripText, Cursor = Cursors.SizeAll };
        grid.Children.Add(_grip); Grid.SetRow(View, 1); grid.Children.Add(View); Content = grid;
        _desktopInput = new(Dispatcher, () => new Rectangle(_rect.X, _rect.Y, _rect.Width,
                (int)Math.Ceiling(GripHeight * _rect.Width / DesignWidth)),
            p => BeginDrag(p, false), MoveDrag, EndDrag, p => MenuRequested?.Invoke(p));
        _desktopTimer = new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _desktopTimer.Tick += (_, _) =>
        {
            if (_disposed || !_wanted || !_ready) return;
            if (!_active || !IsDesktopLayered) { Place(_rect); SetActive(true); }
            else if (_active) RaiseWithinDesktop();
        };
        _grip.MouseLeftButtonDown += (_,e) => {
            if (e.ChangedButton != MouseButton.Left) return;
            BeginDrag(Forms.Cursor.Position, true); e.Handled = true;
        };
        _grip.MouseMove += (_,_) => MoveDrag(Forms.Cursor.Position);
        _grip.MouseLeftButtonUp += (_,e) => { EndDrag(); e.Handled=true; };
        _grip.LostMouseCapture += (_,_) => EndDrag();
        _grip.MouseRightButtonUp += (_,e) => { MenuRequested?.Invoke(Forms.Cursor.Position); e.Handled=true; };
        SourceInitialized += (_,_) => {
            Native.AddExStyles(Hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            ((HwndSource?)PresentationSource.FromVisual(this))?.AddHook(Hook);
        };
        Loaded += (_,_) => { if (!_started) { _started=true; _=Initialize(); } };
        DpiChanged += (_,_) => {
            if (!_placing && !_dragging && !_disposed)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(!_disposed&&_wanted&&!_dragging&&!_placing)RestorePosition();}));
        };
        ApplyStyle();
    }

    public static string NormalizeStyle(string? value) => value == "transparent" ? "transparent" : "solid";

    /// <summary>Clamp the entire physical window, retaining valid negative desktop coordinates.</summary>
    public static Rectangle Fit(Rectangle requested, Rectangle workArea)
    {
        int w=Math.Min(Math.Max(1,requested.Width),Math.Max(1,workArea.Width));
        int h=Math.Min(Math.Max(1,requested.Height),Math.Max(1,workArea.Height));
        return new(Math.Clamp(requested.X,workArea.Left,workArea.Right-w),
            Math.Clamp(requested.Y,workArea.Top,workArea.Bottom-h),w,h);
    }
    private Rectangle DefaultWorkArea()
    {
        var hwnd=_anchor();
        return hwnd!=IntPtr.Zero ? Forms.Screen.FromHandle(hwnd).WorkingArea : Forms.Screen.PrimaryScreen!.WorkingArea;
    }
    private void RestorePosition()
    {
        var work=DefaultWorkArea();
        if (_settings.PictureInPicturePositioned)
        {
            var saved=new Rectangle(_settings.PictureInPictureX,_settings.PictureInPictureY,1,1);
            var screen=Forms.Screen.AllScreens.FirstOrDefault(s=>s.WorkingArea.Contains(saved.Location));
            if(screen!=null)work=screen.WorkingArea;
        }
        var scale=Native.GetMonitorScaleAt(work.X+work.Width/2,work.Y+work.Height/2);
        if (scale is < .5 or > 4) scale=1;
        int w=(int)Math.Round(DesignWidth*scale),h=(int)Math.Round(DesignHeight*scale);
        int margin=(int)Math.Round(24*scale);
        int x=_settings.PictureInPicturePositioned?_settings.PictureInPictureX:work.Left+margin;
        int y=_settings.PictureInPicturePositioned?_settings.PictureInPictureY:work.Top+margin;
        Place(Fit(new(x,y,w,h),work));
    }
    private void ApplyDesktopScale()
    {
        if (_rect.Width <= 0) return;
        // Desktop children may inherit Explorer's DPI instead of the monitor's.
        // Retain the same physical grip, font and CSS sizes as the saved panel.
        double factor = _rect.Width / DesignWidth / VisualTreeHelper.GetDpi(this).DpiScaleX;
        ((Grid)Content).RowDefinitions[0].Height = new GridLength(GripHeight * factor);
        _gripText.FontSize = 14 * factor;
        _desktopInput.RefreshBounds();
        if (View.CoreWebView2 != null) View.ZoomFactor = Math.Clamp(factor, .25, 5);
    }
    private void BeginDrag(System.Drawing.Point point, bool capture)
    {
        if (!_active || _dragging) return;
        _dragging = true; _moved = false; _dragCursor = point; _dragRect = _rect;
        if (capture) _grip.CaptureMouse();
    }
    private void MoveDrag(System.Drawing.Point point)
    {
        if (!_dragging) return;
        int dx = point.X - _dragCursor.X, dy = point.Y - _dragCursor.Y;
        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 3) return;
        _moved = true;
        Place(new(_dragRect.X + dx, _dragRect.Y + dy, _dragRect.Width, _dragRect.Height));
    }
    private bool EnsureDesktopHost()
    {
        if (_desktopHost != IntPtr.Zero && Native.IsWindow(_desktopHost) &&
            Native.IsWallpaperSurface(Hwnd)) return true;
        HideDesktop();
        if (DateTime.UtcNow < _nextDesktopProbe) return false;
        var desktop = Native.FindWallpaperWorkerW();
        _nextDesktopProbe = DateTime.UtcNow.AddSeconds(3);
        if (desktop == IntPtr.Zero) return false;
        if (_desktopHost != IntPtr.Zero && Native.IsWindow(_desktopHost))
        {
            Native.SetParent(Hwnd, IntPtr.Zero);
            Native.KillWindow(_desktopHost);
        }
        var parent = Native.GetWindowRect(desktop);
        _desktopHost = Native.CreateWallpaperHost(desktop,
            _rect.X - parent.Left, _rect.Y - parent.Top, _rect.Width, _rect.Height);
        if (_desktopHost == IntPtr.Zero || !Native.MakeColorKeyLayered(_desktopHost))
            return false;
        Native.RemoveTopmost(Hwnd);
        Native.AddChildStyle(Hwnd);
        Native.SetParent(Hwnd, _desktopHost);
        return Native.GetParent(Hwnd) == _desktopHost;
    }
    private void RaiseWithinDesktop()
    {
        if (_desktopHost == IntPtr.Zero || !Native.IsWindow(_desktopHost)) return;
        var parent = Native.GetParent(_desktopHost);
        var after = Native.GetWindowClassName(parent) == "Progman"
            ? Native.WallpaperInsertAfter(parent) : Native.HWND_TOP;
        Native.SetWindowPos(_desktopHost, after, 0, 0, 0, 0,
            Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE);
    }
    private void Place(Rectangle rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        _rect = rect;
        if (Hwnd == IntPtr.Zero) return;
        _placing = true;
        try
        {
            if (!EnsureDesktopHost()) return;
            var desktop = Native.GetParent(_desktopHost);
            var parent = Native.GetWindowRect(desktop);
            var after = Native.GetWindowClassName(desktop) == "Progman"
                ? Native.WallpaperInsertAfter(desktop) : Native.HWND_TOP;
            for (int i = 0; i < 2; i++)
            {
                Native.SetWindowPos(_desktopHost, after, rect.X - parent.Left, rect.Y - parent.Top,
                    rect.Width, rect.Height, Native.SWP_NOACTIVATE);
                Native.SetWindowPos(Hwnd, Native.HWND_TOP, 0, 0, rect.Width, rect.Height,
                    Native.SWP_NOACTIVATE);
                var actual = Native.GetWindowRect(Hwnd);
                if (actual.Left == rect.X && actual.Top == rect.Y &&
                    actual.Right - actual.Left == rect.Width && actual.Bottom - actual.Top == rect.Height) break;
            }
        }
        finally { _placing = false; }
        ApplyDesktopScale();
    }
    private void HideDesktop()
    {
        _desktopInput.Enable(false);
        Native.HideWindowNA(Hwnd);
        if (_desktopHost != IntPtr.Zero) Native.HideWindowNA(_desktopHost);
        if (_ready) Send("genericPip.setActive(false)");
        SetLogicalActive(false);
    }
    private void EndDrag()
    {
        if(!_dragging)return;
        _dragging=false;_grip.ReleaseMouseCapture();
        if(!_moved)return;
        var work=Forms.Screen.FromRectangle(_rect).WorkingArea;
        var scale=Native.GetMonitorScaleAt(_rect.X+_rect.Width/2,_rect.Y+_rect.Height/2);
        if(scale is < .5 or > 4)scale=1;
        Place(Fit(new(_rect.X,_rect.Y,(int)Math.Round(DesignWidth*scale),(int)Math.Round(DesignHeight*scale)),work));
        _settings.PictureInPicturePositioned=true;
        _settings.PictureInPictureX=_rect.X;_settings.PictureInPictureY=_rect.Y;_save();
    }
    public void ResetPosition()
    {
        _settings.PictureInPicturePositioned=false;
        if(IsVisible)RestorePosition();
    }
    public void RefreshPlacement()
    {
        if(!_disposed&&_wanted&&!_dragging)
        {
            RestorePosition();
            if(_ready)SetActive(true);
        }
    }
    private IntPtr Hook(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled)
    {
        if(msg==Native.WM_NCHITTEST && !_dragging)
        {
            int y=unchecked((short)((l.ToInt64()>>16)&0xffff));
            var scale=_rect.Width/DesignWidth;
            if(y>=_rect.Top+(int)Math.Ceiling(GripHeight*scale))
            {handled=true;return Native.HTTRANSPARENT;}
        }
        return IntPtr.Zero;
    }
    public void SetContent(string json)
    {
        if(_content==json)return;
        _content=json;if(_ready)Send("genericPip.content("+json+")");
    }
    public void SetLocale(string json)
    {
        if(_locale==json)return;
        _locale=json;if(_ready)Send("genericPip.setLocale("+json+")");
        ApplyStyle();
    }
    public void ApplyStyle()
    {
        Title=Loc.T("menu.pip");
        _grip.ToolTip=Loc.T("menu.pip.drag");
        _grip.Background=NormalizeStyle(_settings.PictureInPictureStyle)=="solid"
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x14,0x22,0x2F))
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(1,0,0,0));
        if(_ready)Send("genericPip.setStyle("+JsonSerializer.Serialize(NormalizeStyle(_settings.PictureInPictureStyle))+")");
    }
    public void ClearPrivateWeatherCache()
    {
        _content="null";
        if(_ready)Send("genericPip.clearPrivateWeatherCache()");
    }
    public void UpdateResources(string json){if(_active)Send("genericPip.updateResources("+json+")");}
    public void SetActive(bool wanted)
    {
        if (_disposed || _failed) return;
        _wanted = wanted;
        _desktopTimer.IsEnabled = wanted;
        if (!wanted)
        {
            if (_ready) Send("genericPip.setActive(false)");
            HideDesktop(); Hide(); return;
        }
        if (!IsVisible) { Show(); RestorePosition(); }
        if (_ready)
        {
            if (!IsDesktopLayered) Place(_rect);
            if (!IsDesktopLayered) { HideDesktop(); return; }
            Send("genericPip.setActive(true)");
            Opacity = 1;
            Native.ClearWallStyles(Hwnd);
            Native.RemoveTopmost(Hwnd);
            Native.ShowWindowNA(Hwnd);
            Native.ShowWindowNA(_desktopHost);
            RaiseWithinDesktop();
            IsHitTestVisible = true;
            SetLogicalActive(true);
            _desktopInput.Enable(true);
        }
    }
    private void SetLogicalActive(bool active)
    {if(_active==active)return;_active=active;ActiveChanged?.Invoke();}
    private void Send(string script){try{if(_ready&&!_disposed)_=View.CoreWebView2.ExecuteScriptAsync(script);}catch{}}
    private static string Embedded(string name)
    {
        using var s=typeof(GenericPictureInPictureWindow).Assembly.GetManifestResourceStream("Hashiko.Pipeline."+name)
            ?? throw new InvalidOperationException("Missing generic PiP runtime");
        using var reader=new StreamReader(s,Encoding.UTF8);return reader.ReadToEnd();
    }
    private async Task Initialize()
    {
        try
        {
            View.DefaultBackgroundColor=System.Drawing.Color.Transparent;
            await View.EnsureCoreWebView2Async(_environment);
            if(_disposed)return;
            Native.DisableChildInput(View.Handle);
            ApplyDesktopScale();
            var core=View.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreDevToolsEnabled=false;
            core.Settings.IsStatusBarEnabled=false;core.Settings.IsZoomControlEnabled=false;
            core.Settings.AreBrowserAcceleratorKeysEnabled=false;
            core.PermissionRequested+=(_,e)=>{e.State=CoreWebView2PermissionState.Deny;e.Handled=true;};
            core.AddWebResourceRequestedFilter("https://assets.local/generic-pip.html",CoreWebView2WebResourceContext.Document);
            core.WebResourceRequested+=(_,e)=>{
                if(e.Request.Uri!="https://assets.local/generic-pip.html")return;
                string html=Embedded("generic-pip.html")
                    .Replace("/* SHARED_WIDGET_STYLE */",Embedded("window-projection.css"))
                    .Replace("/* SHARED_WIDGET_RUNTIME */",Embedded("calendar-weather.js")+"\n"+Embedded("system-resources.js"));
                e.Response=_environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),200,"OK",
                    "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
            core.NavigationStarting+=(_,e)=>{
                if(e.Uri!="https://assets.local/generic-pip.html"){e.Cancel=true;return;}
                _ready=false;SetLogicalActive(false);
            };
            core.ProcessFailed+=(_,_)=>Unavailable();
            core.WebMessageReceived+=(_,e)=>{
                if(_disposed || e.Source!="https://assets.local/generic-pip.html")return;
                if(e.TryGetWebMessageAsString()!="generic-ready")return;
                _ready=true;Send("genericPip.setLocale("+_locale+")");ApplyStyle();
                Send("genericPip.content("+_content+")");SetActive(_wanted);
            };
            core.Navigate("https://assets.local/generic-pip.html");
        }
        catch
        {
            Unavailable();
        }
    }
    private void Unavailable()
    {
        if(_disposed)return;
        _failed=true;_ready=false;_desktopTimer.Stop();HideDesktop();Hide();
        Logger.Warn("generic PiP renderer unavailable");
    }
    public void Dispose()
    {
        if(_disposed)return;
        SetActive(false); _disposed = true;
        _desktopTimer.Stop(); _desktopInput.Dispose();
        if (_desktopHost != IntPtr.Zero)
        {
            Native.SetParent(Hwnd, IntPtr.Zero);
            Native.RemoveChildStyle(Hwnd);
            Native.KillWindow(_desktopHost); _desktopHost = IntPtr.Zero;
        }
        try { View.Dispose(); } catch { }
        Close();
    }
}
