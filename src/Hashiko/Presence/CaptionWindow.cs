using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Hashiko.Presence;

/// <summary>Native, optional caption view; no recording, synthesis or transcript store.</summary>
public sealed class CaptionWindow : Window
{
    private readonly TextBox _text;
    private readonly TextBlock _heading, _page;
    private readonly Button _back, _next, _follow, _full, _stop, _open, _close, _size, _contrast;
    private CaptionProjection? _model;
    private bool _fullText, _allowClose;
    private double _fontSize;
    private bool _highContrast;
    public event Action? CloseCaptionRequested, StopSpeechRequested, OpenConversationRequested;
    public event Action<double, bool>? PreferencesChanged;

    public CaptionWindow(double fontSize, bool highContrast)
    {
        _fontSize = Math.Clamp(fontSize, 18, 44); _highContrast = highContrast;
        Title = Loc.T("caption.title"); Width = 740; Height = 280;
        MinWidth = 470; MinHeight = 240; MaxHeight = 700;
        WindowStyle = WindowStyle.ToolWindow; ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true;
        Icon = Branding.ProductIdentity.WindowIcon();
        var grid = new Grid { Margin = new Thickness(12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _heading = new TextBlock { FontSize = 14, Margin = new Thickness(2, 0, 4, 8), TextWrapping = TextWrapping.Wrap };
        grid.Children.Add(_heading);
        _text = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, BorderThickness = new Thickness(0),
            FontSize = _fontSize, Padding = new Thickness(6), AcceptsReturn = true };
        ScrollViewer.SetPanningMode(_text, PanningMode.VerticalOnly);
        AutomationProperties.SetName(_text, Loc.T("caption.text"));
        Grid.SetRow(_text, 1); grid.Children.Add(_text);
        var footer = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        Button Add(string key, Action action)
        {
            var button = new Button { Content = Loc.T(key), MinHeight = 44, MinWidth = 48,
                Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(2) };
            AutomationProperties.SetName(button, Loc.T(key));
            button.Click += (_, _) => action(); footer.Children.Add(button); return button;
        }
        _back = Add("caption.previous", () => { _model?.Review(-1); Refresh(); });
        _next = Add("caption.next", () => { _model?.Review(1); Refresh(); });
        _page = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6) };
        footer.Children.Add(_page);
        _follow = Add("caption.follow", () => { _model?.Follow(); _fullText = false; Refresh(); });
        _full = Add("caption.full", () => { _fullText = !_fullText; Height = _fullText ? 480 : 280; Refresh(); });
        _stop = Add("caption.stop", () => StopSpeechRequested?.Invoke());
        _open = Add("caption.open", () => OpenConversationRequested?.Invoke());
        _size = Add("caption.size", () => { _fontSize = _fontSize >= 36 ? 22 : _fontSize + 6;
            PreferencesChanged?.Invoke(_fontSize, _highContrast); Refresh(); });
        _contrast = Add("caption.contrast", () => { _highContrast = !_highContrast;
            PreferencesChanged?.Invoke(_fontSize, _highContrast); Refresh(); });
        _close = Add("caption.close", () => CloseCaptionRequested?.Invoke());
        Grid.SetRow(footer, 2); grid.Children.Add(footer); Content = grid;
        Closing += (_, e) => { if (!_allowClose) { e.Cancel = true; CloseCaptionRequested?.Invoke(); Hide(); } };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { CloseCaptionRequested?.Invoke(); e.Handled = true; }
            else if (e.Key == Key.PageUp) { _model?.Review(-1); Refresh(); e.Handled = true; }
            else if (e.Key == Key.PageDown) { _model?.Review(1); Refresh(); e.Handled = true; }
        };
        Refresh();
    }

    public void Render(CaptionProjection model, bool enabled)
    {
        _model = model; Refresh();
        if (!enabled || !model.Visible) { Hide(); return; }
        if (!IsVisible)
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Clamp(area.Left + (area.Width - Width) / 2, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Max(area.Top, area.Bottom - Height - 24);
            Show();
        }
    }

    private void Refresh()
    {
        var current = _model?.Current;
        _heading.Text = current == null ? Loc.T("caption.title") :
            Loc.T("caption." + current.Speaker) + " · " + Loc.T("caption.phase." + current.Phase);
        _text.Text = _model == null ? "" : _fullText ? _model.FullText : _model.PageText;
        _text.FontSize = _fontSize;
        Background = _highContrast ? Brushes.Black : new SolidColorBrush(Color.FromRgb(0x20, 0x27, 0x34));
        _text.Background = Background; _text.Foreground = _highContrast ? Brushes.White : Brushes.WhiteSmoke;
        _heading.Foreground = _text.Foreground; _page.Foreground = _text.Foreground;
        _page.Text = _model == null || _model.Pages.Length == 0 ? "" : $"{_model.PageIndex + 1}/{_model.Pages.Length}";
        _back.IsEnabled = _model?.PageIndex > 0;
        _next.IsEnabled = _model != null && _model.PageIndex + 1 < _model.Pages.Length;
        _stop.IsEnabled = current?.Speaker == "assistant" && current.Phase is "playing" or "preparing";
        _follow.IsEnabled = _model?.Following == false || _fullText;
        _open.IsEnabled = current != null;
    }

    public void ApplyLanguage()
    {
        Title = Loc.T("caption.title");
        foreach (var pair in new[] { (_back,"previous"),(_next,"next"),(_follow,"follow"),
            (_full,"full"),(_stop,"stop"),(_open,"open"),(_close,"close"),(_size,"size"),(_contrast,"contrast") })
        { pair.Item1.Content = Loc.T("caption." + pair.Item2); AutomationProperties.SetName(pair.Item1, Loc.T("caption." + pair.Item2)); }
        AutomationProperties.SetName(_text, Loc.T("caption.text")); Refresh();
    }

    public void DisposeView() { _allowClose = true; Close(); }
}
