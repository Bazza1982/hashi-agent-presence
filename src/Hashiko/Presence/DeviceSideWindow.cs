using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Hashiko.Presence;

/// <summary>Readable, unscaled presentation beside the communicator; owns no delivery state.</summary>
internal sealed class DeviceSideWindow : Window
{
    private readonly InteractionDevice _anchor;
    private readonly Border _surface;
    private readonly TextBlock _title;
    private readonly Button _close;
    private readonly ScrollViewer _scroll;
    private bool _ownerClosing, _positioning;
    public event Action? DismissRequested;

    public DeviceSideWindow(InteractionDevice anchor, UIElement content)
    {
        _anchor = anchor;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 300;
        SizeToContent = SizeToContent.Height;
        Background = FloatingControlStyles.Brush(0x10, 0x14, 0x1E);
        FontFamily = FloatingControlStyles.UiFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Resources[typeof(ScrollBar)] = FloatingControlStyles.ThinScrollBar;

        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 14) };
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        _close = new Button
        {
            Width = 28,
            Height = 28,
            Style = FloatingControlStyles.GhostButton,
            VerticalAlignment = VerticalAlignment.Center
        };
        var closeIcon = CommunicatorIcons.Create("close", 13);
        closeIcon.Stroke = FloatingControlStyles.InkSecondary;
        _close.Content = closeIcon;
        _close.Click += (_, _) => DismissRequested?.Invoke();
        DockPanel.SetDock(_close, Dock.Right);
        header.Children.Add(_close);

        _title = new TextBlock
        {
            FontFamily = FloatingControlStyles.DisplayFont,
            Foreground = FloatingControlStyles.InkPrimary,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(_title);
        stack.Children.Add(header);
        stack.Children.Add(content);

        _scroll = new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _surface = new Border
        {
            Child = _scroll,
            CornerRadius = new CornerRadius(15),
            Background = FloatingControlStyles.WindowSurface,
            BorderThickness = new Thickness(1),
            BorderBrush = FloatingControlStyles.Brush(0x2B, 0x36, 0x4C),
            ClipToBounds = true
        };
        Content = _surface;
        anchor.Closing += OwnerClosing;
        Closing += (_, e) =>
        {
            if (_ownerClosing) return;
            e.Cancel = true;
            DismissRequested?.Invoke();
        };
        Closed += (_, _) => anchor.Closing -= OwnerClosing;
        SourceInitialized += (_, _) =>
            Native.AddExStyles(new WindowInteropHelper(this).Handle, (long)Native.WS_EX_TOOLWINDOW);
    }

    private void OwnerClosing(object? sender, CancelEventArgs e) => _ownerClosing = true;

    public void ApplyLanguage(bool typing)
    {
        Title = _title.Text = Loc.T(typing ? "device.type" : "device.feedback");
        _close.ToolTip = Loc.T("quick.close");
        AutomationProperties.SetName(_close, Loc.T("quick.close"));
    }

    public void Present(bool typing)
    {
        Owner ??= _anchor;
        ApplyLanguage(typing);
        var opening = !IsVisible;
        ShowActivated = typing;
        if (opening) Show();
        UpdateLayout();
        PlaceBeside();
        if (opening)
        {
            var left = new WindowInteropHelper(this).Handle;
            var position = Native.GetWindowRect(left);
            var offset = position.Left < _anchor.PhysicalBounds.Left ? 14 : -14;
            var slide = new TranslateTransform();
            _surface.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }
        if (typing)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetNoActivate(hwnd, false);
            Activate();
            Native.SetForegroundWindow(hwnd);
        }
    }

    public void PlaceBeside()
    {
        if (!IsVisible || _positioning) return;
        _positioning = true;
        try
        {
            var a = _anchor.PhysicalBounds;
            var work = System.Windows.Forms.Screen.FromRectangle(a).WorkingArea;
            var dpi = Native.GetMonitorScaleAt(a.Left + a.Width / 2, a.Top + a.Height / 2);
            Width = Math.Min(300, Math.Max(120, (work.Width - 12) / dpi));
            MaxHeight = Math.Max(80, (work.Height - 12) / dpi);
            _scroll.MaxHeight = MaxHeight - 2;
            UpdateLayout();
            var w = Math.Min(work.Width - 12, (int)Math.Round(Width * dpi));
            var h = Math.Min(work.Height - 12, (int)Math.Ceiling(ActualHeight * dpi));
            var x = a.Right + 8;
            if (x + w > work.Right) x = a.Left - w - 8;
            x = Math.Clamp(x, work.Left + 6, Math.Max(work.Left + 6, work.Right - w - 6));
            var y = Math.Clamp(a.Top, work.Top + 6, Math.Max(work.Top + 6, work.Bottom - h - 6));
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
            Native.SetRoundedRegion(hwnd, w, h, (int)Math.Round(15 * dpi));
        }
        finally { _positioning = false; }
    }
}
