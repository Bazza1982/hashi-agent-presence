using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Hashiko.Presence;

/// <summary>
/// Native, optional caption view; no recording, synthesis or transcript store.
/// Windows Live Captions style: a compact text-only pill at the bottom of the
/// work area. Controls stay hidden until the pointer rests on the pill
/// ("comes and goes", never a permanent box).
/// </summary>
public sealed class CaptionWindow : Window
{
    private const double FadeSeconds = 0.30;
    private const double IdleSeconds = 8;       // auto fade-out after this idle
    private const double IdleFinalSeconds = 14; // longer grace once text is final

    private readonly TextBox _text;
    private readonly TextBlock _heading, _page;
    private readonly Button _back, _next, _follow, _full, _stop, _open, _size, _contrast, _close;
    private readonly Border _shell;
    private readonly WrapPanel _controls;
    private readonly Storyboard _fade;
    private readonly DispatcherTimer _idle;
    private CaptionProjection? _model;
    private bool _fullText, _allowClose;
    private double _fontSize;
    private bool _highContrast;
    private bool _fadedOut, _fadingOut;
    private int _fadeGeneration;
    public event Action? CloseCaptionRequested, StopSpeechRequested, OpenConversationRequested;
    public event Action<double, bool>? PreferencesChanged;

    public CaptionWindow(double fontSize, bool highContrast)
    {
        _fontSize = Math.Clamp(fontSize, 18, 44); _highContrast = highContrast;
        Title = Loc.T("caption.title");
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 860; MaxHeight = 520;
        AllowsTransparency = true; Background = Brushes.Transparent;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true;
        Opacity = 0; Icon = Branding.ProductIdentity.WindowIcon();

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _heading = new TextBlock { FontSize = 11, Opacity = 0.62, Margin = new Thickness(1, 0, 1, 2), TextWrapping = TextWrapping.NoWrap };
        Grid.SetRow(_heading, 0); grid.Children.Add(_heading);

        _text = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontSize = _fontSize,
            Padding = new Thickness(0),
            AcceptsReturn = true,
            MaxHeight = 240,
            Foreground = Brushes.White
        };
        ScrollViewer.SetPanningMode(_text, PanningMode.VerticalOnly);
        AutomationProperties.SetName(_text, Loc.T("caption.text"));
        Grid.SetRow(_text, 1); grid.Children.Add(_text);

        // Controls live in a collapsed row; they appear only while the pointer
        // rests on the pill, so the default look is pure text.
        _controls = new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        // Hand-drawn stroke icons (24x24 box) so the set is self-contained and crisp.
        static Path StrokePath(string geometry, bool fill = false) => new()
        {
            Data = Geometry.Parse(geometry),
            Stroke = fill ? null : new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF5)),
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = fill ? new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF5)) : null,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        static FrameworkElement Glyph(string geometry, bool half = false)
        {
            if (!half) return new Viewbox { Width = 17, Height = 17, Child = StrokePath(geometry) };
            var iconGrid = new Grid { Width = 17, Height = 17 };
            iconGrid.Children.Add(StrokePath("M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 Z"));
            iconGrid.Children.Add(StrokePath("M12,4 A8,8 0 0 1 12,20 Z", fill: true));
            return iconGrid;
        }
        Button Add(string key, FrameworkElement glyph, Action action)
        {
            var label = Loc.T(key);
            var button = new Button
            {
                Content = glyph,
                MinHeight = 26,
                MinWidth = 30,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(2, 0, 2, 0),
                Opacity = 0.85,
                Cursor = Cursors.Hand,
                ToolTip = label
            };
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetHelpText(button, label);
            button.Click += (_, _) => action();
            _controls.Children.Add(button);
            return button;
        }
        _back = Add("caption.previous", Glyph("M14.5,5.5 L9,12 L14.5,18.5"), () => { _model?.Review(-1); Refresh(); });
        _next = Add("caption.next", Glyph("M9.5,5.5 L15,12 L9.5,18.5"), () => { _model?.Review(1); Refresh(); });
        _page = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), FontSize = 11, Opacity = 0.62 };
        _controls.Children.Add(_page);
        _follow = Add("caption.follow", Glyph("M12,4.5 L12,14.5 M7.5,10.5 L12,15 L16.5,10.5 M6,19 L18,19"), () =>
        {
            _model?.Follow();
            _fullText = false;
            _text.MaxHeight = 240;
            Refresh();
        });
        _full = Add("caption.full", Glyph("M9.5,4.5 L4.5,4.5 L4.5,9.5 M14.5,4.5 L19.5,4.5 L19.5,9.5 M9.5,19.5 L4.5,19.5 L4.5,14.5 M14.5,19.5 L19.5,19.5 L19.5,14.5"), () =>
        {
            _fullText = !_fullText;
            _text.MaxHeight = _fullText ? 400 : 240;
            Refresh();
        });
        _stop = Add("caption.stop", Glyph("M8.5,8.5 L15.5,8.5 L15.5,15.5 L8.5,15.5 Z"), () => StopSpeechRequested?.Invoke());
        _open = Add("caption.open", Glyph("M13.5,4.5 L19.5,4.5 L19.5,10.5 M19.5,4.5 L11,13 M17.5,13.5 L17.5,18.5 Q17.5,19.5 16.5,19.5 L5.5,19.5 Q4.5,19.5 4.5,18.5 L4.5,7.5 Q4.5,6.5 5.5,6.5 L10.5,6.5"), () => OpenConversationRequested?.Invoke());
        _size = Add("caption.size", Glyph("M6.5,18.5 L12,5.5 L17.5,18.5 M8.8,13.8 L15.2,13.8"), () =>
        {
            _fontSize = _fontSize >= 36 ? 22 : _fontSize + 6;
            PreferencesChanged?.Invoke(_fontSize, _highContrast);
            Refresh();
        });
        _contrast = Add("caption.contrast", Glyph("", half: true), () =>
        {
            _highContrast = !_highContrast;
            PreferencesChanged?.Invoke(_fontSize, _highContrast);
            Refresh();
        });
        _close = Add("caption.close", Glyph("M6.5,6.5 L17.5,17.5 M17.5,6.5 L6.5,17.5"), () => CloseCaptionRequested?.Invoke());
        Grid.SetRow(_controls, 2); grid.Children.Add(_controls);

        _shell = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 9, 14, 9),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(4),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            { BlurRadius = 14, ShadowDepth = 1, Opacity = 0.35, Color = Colors.Black },
            Child = grid
        };
        Content = _shell;

        _idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(IdleSeconds) };
        _idle.Tick += (_, _) => { _idle.Stop(); HideControls(); FadeOut(); };

        _fade = new Storyboard();
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(FadeSeconds));
        Storyboard.SetTarget(fade, this);
        Storyboard.SetTargetProperty(fade, new PropertyPath(UIElement.OpacityProperty));
        _fade.Children.Add(fade);
        _fade.Completed += (_, _) =>
        {
            if (IsVisible && !_fadingOut && !IsMouseOver)
                _idle.Start();
        };

        MouseEnter += (_, _) =>
        {
            if (!IsVisible) return;
            _idle.Stop();
            ShowControls();
            if (_fadingOut || _fadedOut)
            {
                CancelFadeOut();
                _fadedOut = false;
                Opacity = 1;
            }
        };
        MouseLeave += (_, _) =>
        {
            HideControls();
            if (IsVisible && !_fadingOut)
                _idle.Start();
        };
        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                _idle.Stop();
                CancelFadeOut();
                _fadedOut = false;
                HideControls();
                CloseCaptionRequested?.Invoke();
                Hide();
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { CloseCaptionRequested?.Invoke(); e.Handled = true; }
            else if (e.Key == Key.PageUp) { _model?.Review(-1); Refresh(); e.Handled = true; }
            else if (e.Key == Key.PageDown) { _model?.Review(1); Refresh(); e.Handled = true; }
        };
        Refresh();
    }

    private void ShowControls() { _controls.Visibility = Visibility.Visible; RepositionSoon(); }
    private void HideControls() { _controls.Visibility = Visibility.Collapsed; RepositionSoon(); }

    private void CancelFadeOut()
    {
        _fadeGeneration++;
        _fadingOut = false;
        _fade.Stop();
        BeginAnimation(OpacityProperty, null);
    }

    private void ResetIdleTimer(CaptionProjection model)
    {
        _idle.Interval = TimeSpan.FromSeconds(model.Current?.Phase == "final" ? IdleFinalSeconds : IdleSeconds);
        _idle.Stop();
        if (!IsMouseOver)
            _idle.Start();
    }

    public void Render(CaptionProjection model, bool enabled)
    {
        _model = model; Refresh();
        if (!enabled || !model.Visible)
        {
            _idle.Stop();
            CancelFadeOut();
            _fadedOut = false;
            HideControls();
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible)
        {
            CancelFadeOut();
            _fadedOut = false;
            Opacity = 0;
            Show();
            Topmost = true;
            Place();
            _idle.Interval = TimeSpan.FromSeconds(model.Current?.Phase == "final" ? IdleFinalSeconds : IdleSeconds);
            _idle.Stop();
            _fade.Begin();
            return;
        }
        Place();
        if (_fadingOut || _fadedOut)
        {
            CancelFadeOut();
            _fadedOut = false;
            Opacity = 1;
        }
        ResetIdleTimer(model);
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        double w = double.IsNaN(ActualWidth) || ActualWidth <= 0 ? 560 : Math.Min(ActualWidth, MaxWidth);
        double h = double.IsNaN(ActualHeight) || ActualHeight <= 0 ? 96 : ActualHeight;
        if (w > area.Width - 48) w = Math.Max(320, area.Width - 48);
        Left = Math.Clamp(area.Left + (area.Width - w) / 2, area.Left, Math.Max(area.Left, area.Right - w));
        Top = Math.Max(area.Top, area.Bottom - h - 24);
    }

    /// <summary>Re-measure after content changes so SizeToContent fits the text.</summary>
    private void RepositionSoon()
    {
        Dispatcher.BeginInvoke(new Action(Place), DispatcherPriority.Loaded);
    }

    private void FadeOut()
    {
        if (!IsVisible || _fadingOut) return;
        _fadingOut = true;
        var generation = ++_fadeGeneration;
        var outFade = new DoubleAnimation(Opacity, 0, TimeSpan.FromSeconds(FadeSeconds));
        outFade.Completed += (_, _) =>
        {
            if (generation != _fadeGeneration || !_fadingOut) return;
            _fadingOut = false;
            _fadedOut = true;
            Hide();
        };
        BeginAnimation(OpacityProperty, outFade);
    }

    /// <summary>Re-translate accessible labels and tooltips in place without replacing vector icons.</summary>
    public void ApplyLanguage()
    {
        Title = Loc.T("caption.title");
        AutomationProperties.SetName(_text, Loc.T("caption.text"));
        foreach (var (button, key) in new (Button, string)[]
        {
            (_back, "caption.previous"), (_next, "caption.next"), (_follow, "caption.follow"),
            (_full, "caption.full"), (_stop, "caption.stop"), (_open, "caption.open"),
            (_size, "caption.size"), (_contrast, "caption.contrast"), (_close, "caption.close")
        })
        {
            var label = Loc.T(key);
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetHelpText(button, label);
        }
        Refresh();
    }

    private void Refresh()
    {
        var current = _model?.Current;
        _heading.Text = current == null ? Loc.T("caption.title") :
            Loc.T("caption." + current.Speaker) + " · " + Loc.T("caption.phase." + current.Phase);
        _text.Text = _model == null ? "" : _fullText ? _model.FullText : _model.PageText;
        _text.FontSize = _fontSize;
        // Live-captions look: dark translucent glass; high contrast = solid black.
        _shell.Background = _highContrast
            ? new SolidColorBrush(Color.FromArgb(0xF0, 0x0A, 0x0A, 0x0A))
            : new SolidColorBrush(Color.FromArgb(0xD9, 0x20, 0x20, 0x20));
        _shell.BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        var fg = new SolidColorBrush(_highContrast ? Colors.White : Color.FromRgb(0xF5, 0xF5, 0xF5));
        _text.Foreground = fg;
        _heading.Foreground = fg; _page.Foreground = fg;
        _page.Text = _model == null || _model.Pages.Length == 0 ? "" : $"{_model.PageIndex + 1}/{_model.Pages.Length}";
        _back.IsEnabled = _model?.PageIndex > 0;
        _next.IsEnabled = _model != null && _model.PageIndex + 1 < _model.Pages.Length;
        _stop.IsEnabled = current?.Speaker == "assistant" && current.Phase is "playing" or "preparing";
        _full.IsEnabled = _model != null && _model.Pages.Length > 1;
        _follow.IsEnabled = _model?.Following == false || _fullText;
        _open.IsEnabled = current != null;
        RepositionSoon();
    }

    public void DisposeView() { _allowClose = true; _idle.Stop(); CancelFadeOut(); Close(); }
}
