using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Rect = System.Drawing.Rectangle;

namespace Hashiko.Presence;

/// <summary>Transient view; settings and requests remain owned by the host/client.</summary>
public sealed class QuickControlWindow : Window
{
    private readonly InteractionDevice _anchor;
    private readonly ComboBox _instance, _agent, _backend, _model, _effort, _density, _textScale;
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Foreground = FloatingControlStyles.InkSecondary };
    private readonly Ellipse _statusDot;
    private readonly Button _display = new();
    private readonly Button _cameraToggle, _phoneAction, _videoAction;
    private readonly ScrollViewer _scroll;
    private readonly OutsideClickGuard _outside;
    private bool _rendering;
    private IntPtr _previousForeground;
    private readonly IntPtr _passiveForeground;
    private HashiQuickSnapshot? _snapshot;
    private IReadOnlyList<DiscoveredHashiInstance> _discovered = [];
    private bool? _hashiReachable;
    private string _boundInstanceId = "", _boundBaseUrl = "";
    private string _renderSignature = "";

    public bool IsPicking => Boxes.Any(box => box.IsDropDownOpen);
    public event Action? RefreshRequested;
    public event Action? ScanRequested;
    public event Action<QuickChoice>? InstanceRequested;
    public event Action<string, QuickChoice>? SettingRequested;
    public event Action? VisibilityRequested;
    public event Action? CaptionToggleRequested;
    public event Action<string>? DesktopActionRequested;
    public event Action? QuitRequested;
    public event Action? MoreMenuRequested;
    public event Action<string, double>? AppearanceRequested;

    private bool ContainsScreenPoint(System.Drawing.Point point)
    {
        var r = Native.GetWindowRect(Hwnd);
        if (Rect.FromLTRB(r.Left, r.Top, r.Right, r.Bottom).Contains(point) || _anchor.PhysicalBounds.Contains(point)) return true;
        foreach (var box in Boxes)
        {
            if (!box.IsDropDownOpen || box.Template.FindName("PART_Popup", box) is not Popup popup || popup.Child == null) continue;
            if (PresentationSource.FromVisual(popup.Child) is HwndSource source)
            {
                var p = Native.GetWindowRect(source.Handle);
                if (Rect.FromLTRB(p.Left, p.Top, p.Right, p.Bottom).Contains(point)) return true;
            }
        }
        return false;
    }

    public QuickControlWindow(InteractionDevice anchor)
    {
        _anchor = anchor;
        _passiveForeground = anchor.PassiveForeground;
        Title = Loc.T("quick.title");
        Width = 300;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 680;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = FloatingControlStyles.Brush(0x10, 0x14, 0x1E);
        FontFamily = FloatingControlStyles.UiFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Resources[typeof(ScrollBar)] = FloatingControlStyles.ThinScrollBar;
        Icon = Branding.ProductIdentity.WindowIcon();
        Owner = anchor;

        var stack = new StackPanel { Margin = new Thickness(12, 11, 12, 12) };

        // Top Header: Status dot + Title + compact Scan / Refresh / Close
        var header = new DockPanel { Margin = new Thickness(2, 0, 0, 8), LastChildFill = true };

        var close = HeaderIconButton("close", Loc.T("quick.close"), 12);
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);

        var refresh = HeaderChipButton("↻", Loc.T("quick.refresh"));
        refresh.Margin = new Thickness(0, 0, 4, 0);
        refresh.Click += (_, _) => RefreshRequested?.Invoke();
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);

        var scan = HeaderChipButton(Loc.T("quick.scan"), Loc.T("quick.scan"));
        scan.Margin = new Thickness(0, 0, 4, 0);
        scan.Click += (_, _) => ScanRequested?.Invoke();
        DockPanel.SetDock(scan, Dock.Right);
        header.Children.Add(scan);

        var titleGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _statusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = FloatingControlStyles.Brush(0x64, 0x74, 0x8B),
            Margin = new Thickness(0, 1, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        titleGroup.Children.Add(_statusDot);
        titleGroup.Children.Add(new TextBlock
        {
            Text = Loc.T("quick.title"),
            FontFamily = FloatingControlStyles.DisplayFont,
            Foreground = FloatingControlStyles.InkPrimary,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(titleGroup);
        stack.Children.Add(header);

        // Live Summary Pill
        var summaryCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = FloatingControlStyles.Brush(0x15, 0x1C, 0x2A),
            BorderBrush = FloatingControlStyles.SubtleBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 8),
            Child = _summary
        };
        stack.Children.Add(summaryCard);

        // Helper for labeled ComboBox
        ComboBox MakeCombo(string key, double height = 32)
        {
            var box = new ComboBox { Height = height, Style = FloatingControlStyles.DarkComboBox };
            AutomationProperties.SetName(box, Loc.T(key));
            box.PreviewMouseDown += (_, _) => BeginInput();
            box.PreviewKeyDown += (_, _) => BeginInput();
            box.DropDownClosed += (_, _) => EndInput();
            return box;
        }

        UIElement LabeledField(string key, UIElement control, double bottomMargin = 6)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, bottomMargin) };
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T(key),
                Foreground = FloatingControlStyles.InkMuted,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(2, 0, 0, 3)
            });
            panel.Children.Add(control);
            return panel;
        }

        Border Card(UIElement child, double bottomMargin = 8) => new()
        {
            CornerRadius = new CornerRadius(12),
            Background = FloatingControlStyles.CardSurface,
            BorderBrush = FloatingControlStyles.SubtleBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, bottomMargin),
            Child = child
        };

        // Section 1: Routing & Model Cockpit
        var routeStack = new StackPanel();
        _instance = MakeCombo("quick.instance", 33);
        _agent = MakeCombo("quick.agent", 32);
        _backend = MakeCombo("quick.backend", 32);
        _model = MakeCombo("quick.model", 32);
        _effort = MakeCombo("quick.effort", 32);

        routeStack.Children.Add(LabeledField("quick.instance", _instance, 6));
        routeStack.Children.Add(LabeledField("quick.agent", _agent, 6));
        routeStack.Children.Add(LabeledField("quick.backend", _backend, 6));

        var modelEffortRow = new Grid();
        modelEffortRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.45, GridUnitType.Star) });
        modelEffortRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        modelEffortRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        var modelField = LabeledField("quick.model", _model, 0);
        var effortField = LabeledField("quick.effort", _effort, 0);
        Grid.SetColumn(effortField, 2);
        modelEffortRow.Children.Add(modelField);
        modelEffortRow.Children.Add(effortField);
        routeStack.Children.Add(modelEffortRow);
        stack.Children.Add(Card(routeStack, 8));

        // Section 2: Compact 2-column Action Grid
        var actionGrid = new Grid();
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition());
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++)
            actionGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Button GridAction(string key, Action onClick, int row, int col, Brush? borderTint = null)
        {
            var btn = new Button
            {
                Content = Loc.T(key),
                Height = 32,
                FontSize = 11.5,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(0, 0, 0, row < 2 ? 6 : 0),
                Focusable = false,
                Style = FloatingControlStyles.Button
            };
            if (borderTint != null) btn.BorderBrush = borderTint;
            AutomationProperties.SetName(btn, Loc.T(key));
            btn.Click += (_, _) => onClick();
            Grid.SetRow(btn, row);
            Grid.SetColumn(btn, col);
            actionGrid.Children.Add(btn);
            return btn;
        }

        _display.Style = FloatingControlStyles.Button;
        _display.Height = 32;
        _display.FontSize = 11.5;
        _display.Padding = new Thickness(6, 0, 6, 0);
        _display.Margin = new Thickness(0, 0, 0, 6);
        _display.Focusable = false;
        _display.Click += (_, _) => VisibilityRequested?.Invoke();
        Grid.SetRow(_display, 0);
        Grid.SetColumn(_display, 0);
        actionGrid.Children.Add(_display);

        GridAction("caption.enabled", () => CaptionToggleRequested?.Invoke(), 0, 2);
        _phoneAction = GridAction("device.phone", () => DesktopActionRequested?.Invoke("start_phone"), 1, 0,
            FloatingControlStyles.Brush(0x28, 0x5B, 0x7A));
        _videoAction = GridAction("device.video", () => DesktopActionRequested?.Invoke("start_call"), 1, 2,
            FloatingControlStyles.Brush(0x4C, 0x3A, 0x75));
        GridAction("caption.open", () => DesktopActionRequested?.Invoke("open_workbench"), 2, 0);
        _cameraToggle = GridAction("device.camera_toggle", () => DesktopActionRequested?.Invoke("toggle_camera"), 2, 2);
        stack.Children.Add(Card(actionGrid, 8));

        // Section 3: Device Appearance (2-column compact row)
        _density = MakeCombo("device.density", 30);
        _textScale = MakeCombo("device.text_scale", 30);
        _density.Items.Add(new ComboBoxItem { Content = Loc.T("device.compact"), Tag = "compact" });
        _density.Items.Add(new ComboBoxItem { Content = Loc.T("device.touch"), Tag = "touch" });
        foreach (var value in new[] { 1d, 1.25, 1.5, 2 })
            _textScale.Items.Add(new ComboBoxItem { Content = (value * 100).ToString("0") + "%", Tag = value });

        var appearanceRow = new Grid();
        appearanceRow.ColumnDefinitions.Add(new ColumnDefinition());
        appearanceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        appearanceRow.ColumnDefinitions.Add(new ColumnDefinition());
        var densityField = LabeledField("device.density", _density, 0);
        var scaleField = LabeledField("device.text_scale", _textScale, 0);
        Grid.SetColumn(scaleField, 2);
        appearanceRow.Children.Add(densityField);
        appearanceRow.Children.Add(scaleField);
        stack.Children.Add(Card(appearanceRow, 7));

        // Notice text
        _notice.Foreground = FloatingControlStyles.InkMuted;
        _notice.Margin = new Thickness(2, 0, 2, 7);
        stack.Children.Add(_notice);

        // Footer bar: More menu | Quit
        var footerRow = new Grid();
        footerRow.ColumnDefinitions.Add(new ColumnDefinition());
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        footerRow.ColumnDefinitions.Add(new ColumnDefinition());

        var moreBtn = new Button
        {
            Content = Loc.T("device.more"),
            Height = 32,
            FontSize = 11.5,
            Focusable = false,
            Style = FloatingControlStyles.Button
        };
        AutomationProperties.SetName(moreBtn, Loc.T("device.more"));
        moreBtn.Click += (_, _) => MoreMenuRequested?.Invoke();

        var quitLabel = Loc.T("menu.exit").Replace("❌", "").Trim();
        var quitContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var powerIcon = CommunicatorIcons.Create("power", 12);
        powerIcon.Stroke = FloatingControlStyles.Brush(0xFC, 0xA5, 0xA5);
        powerIcon.Margin = new Thickness(0, 0, 6, 0);
        quitContent.Children.Add(powerIcon);
        quitContent.Children.Add(new TextBlock { Text = quitLabel, VerticalAlignment = VerticalAlignment.Center });

        var quitBtn = new Button
        {
            Content = quitContent,
            Height = 32,
            FontSize = 11.5,
            Focusable = false,
            Style = FloatingControlStyles.DangerButton
        };
        AutomationProperties.SetName(quitBtn, Loc.T("menu.exit"));
        quitBtn.Click += (_, _) => QuitRequested?.Invoke();
        Grid.SetColumn(quitBtn, 2);
        footerRow.Children.Add(moreBtn);
        footerRow.Children.Add(quitBtn);
        stack.Children.Add(footerRow);

        // Wire dropdown change events
        void AppearanceChanged()
        {
            if (!_rendering && _density.SelectedItem is ComboBoxItem { Tag: string density } &&
                _textScale.SelectedItem is ComboBoxItem { Tag: double scale })
                AppearanceRequested?.Invoke(density, scale);
        }
        _density.SelectionChanged += (_, _) => AppearanceChanged();
        _textScale.SelectionChanged += (_, _) => AppearanceChanged();
        _instance.SelectionChanged += (_, _) =>
        {
            if (!_rendering && Choice(_instance) is { } c &&
                (!string.Equals(c.Value, _boundInstanceId, StringComparison.OrdinalIgnoreCase) ||
                 (c.BaseUrl.Length > 0 && !string.Equals(c.BaseUrl, _boundBaseUrl, StringComparison.OrdinalIgnoreCase))))
                InstanceRequested?.Invoke(c);
        };
        void Changed(ComboBox box, string setting, Func<string> current)
        {
            box.SelectionChanged += (_, _) =>
            {
                if (!_rendering && Choice(box) is { Available: true } c && c.Value != current())
                    SettingRequested?.Invoke(setting, c);
            };
        }
        Changed(_agent, "agent", () => _snapshot?.AgentId ?? "");
        Changed(_backend, "backend", () => CurrentBackend());
        Changed(_model, "model", () => _snapshot?.Model ?? "");
        Changed(_effort, "effort", () => _snapshot?.Effort ?? "");

        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Content = stack
        };
        Content = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = FloatingControlStyles.Brush(0x2B, 0x36, 0x4C),
            Background = FloatingControlStyles.WindowSurface,
            CornerRadius = new CornerRadius(15),
            ClipToBounds = true,
            Child = _scroll
        };

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyles(Hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            PlaceBeside();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        _outside = new OutsideClickGuard(this, ContainsScreenPoint, Close);
        Closed += (_, _) =>
        {
            _outside.Dispose();
            EndInput();
            var fg = Native.GetForegroundWindow();
            if ((fg == Hwnd || fg == _anchor.WindowHwnd) && _passiveForeground != IntPtr.Zero && Native.IsWindow(_passiveForeground))
                Native.SetForegroundWindow(_passiveForeground);
        };
    }

    private IntPtr Hwnd => new WindowInteropHelper(this).Handle;
    private ComboBox[] Boxes => [_instance, _agent, _backend, _model, _effort, _density, _textScale];

    public void SetCallContext(DesktopMedia? call, bool busy = false)
    {
        _cameraToggle.IsEnabled = call?.Active == true && call.Transport == "call";
        _phoneAction.IsEnabled = !busy;
        _videoAction.IsEnabled = !busy;
    }

    public void SetAppearance(string density, double scale)
    {
        var before = _rendering;
        _rendering = true;
        try
        {
            _density.SelectedItem = _density.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == density) ?? _density.Items[0];
            _textScale.SelectedItem = _textScale.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (double)i.Tag == scale) ?? _textScale.Items[0];
        }
        finally { _rendering = before; }
    }

    private static QuickChoice? Choice(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as QuickChoice;

    private string CurrentBackend() => _snapshot == null ? "" : _snapshot.Provider.Length > 0
        ? _snapshot.Engine + "/" + _snapshot.Provider : _snapshot.Engine;

    private static Button HeaderIconButton(string iconName, string label, double iconSize)
    {
        var icon = CommunicatorIcons.Create(iconName, iconSize);
        icon.Stroke = FloatingControlStyles.InkSecondary;
        var button = new Button
        {
            Content = icon,
            Width = 26,
            Height = 26,
            Focusable = false,
            Style = FloatingControlStyles.GhostButton,
            ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        return button;
    }

    private static Button HeaderChipButton(string text, string label)
    {
        var button = new Button
        {
            Content = text,
            Height = 26,
            MinWidth = 26,
            FontSize = 11,
            Padding = new Thickness(8, 0, 8, 0),
            Focusable = false,
            Style = FloatingControlStyles.Button,
            ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        return button;
    }

    public void PlaceBeside()
    {
        var a = _anchor.PhysicalBounds;
        var work = System.Windows.Forms.Screen.FromRectangle(a).WorkingArea;
        var scale = Native.GetMonitorScaleAt(a.Left + a.Width / 2, a.Top + a.Height / 2);
        MaxHeight = Math.Max(220, (work.Height - 16) / scale);
        _scroll.MaxHeight = MaxHeight - 2;
        UpdateLayout();
        var desiredH = ActualHeight > 0 ? ActualHeight : 560;
        var w = Math.Min(work.Width - 12, (int)Math.Round(300 * scale));
        var h = Math.Min(work.Height - 12, (int)Math.Ceiling(Math.Min(MaxHeight, desiredH) * scale));
        var x = a.Right + 8;
        if (x + w > work.Right) x = a.Left - w - 8;
        x = Math.Clamp(x, work.Left + 6, Math.Max(work.Left + 6, work.Right - w - 6));
        var y = Math.Clamp(a.Top, work.Top + 6, Math.Max(work.Top + 6, work.Bottom - h - 6));
        Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
        Native.SetRoundedRegion(Hwnd, w, h, (int)Math.Round(15 * scale));
    }

    private void BeginInput()
    {
        if (_previousForeground == IntPtr.Zero)
        {
            var hwnd = Native.GetForegroundWindow();
            if (hwnd != Hwnd) _previousForeground = hwnd;
        }
        Native.SetNoActivate(Hwnd, false);
        Activate();
    }

    private void EndInput()
    {
        Native.SetNoActivate(Hwnd, true);
        var previous = _previousForeground;
        _previousForeground = IntPtr.Zero;
        if (previous != IntPtr.Zero && Native.IsWindow(previous) && Native.GetForegroundWindow() == Hwnd)
            Native.SetForegroundWindow(previous);
    }

    private static void Fill(ComboBox box, IEnumerable<QuickChoice> choices, string selected, string selectedUrl = "")
    {
        box.Items.Clear();
        foreach (var c in choices)
        {
            var item = new ComboBoxItem
            {
                Content = c.Label,
                Tag = c,
                IsEnabled = c.Available,
                ToolTip = c.Reason.Length > 0 ? c.Reason : c.Label
            };
            box.Items.Add(item);
            var idMatch = string.Equals(c.Value, selected, StringComparison.OrdinalIgnoreCase);
            var urlMatch = selectedUrl.Length == 0 || c.BaseUrl.Length == 0 ||
                           string.Equals(c.BaseUrl, selectedUrl, StringComparison.OrdinalIgnoreCase);
            if (idMatch && urlMatch && box.SelectedItem == null) box.SelectedItem = item;
        }
        if (box.SelectedItem == null && selected.Length > 0)
        {
            var current = new ComboBoxItem { Content = selected, IsEnabled = false };
            box.Items.Add(current);
            box.SelectedItem = current;
        }
    }

    public void SetDiscoveredInstances(IReadOnlyList<DiscoveredHashiInstance>? discovered, bool? hashiReachable = null)
    {
        _discovered = discovered ?? [];
        _hashiReachable = hashiReachable;
    }

    public void Render(HashiQuickSnapshot? snapshot, HashiInstanceBindingSnapshot binding,
        bool companionVisible, bool loading, bool routeBusy, string notice = "", bool error = false,
        bool instanceSwitching = false)
    {
        var hashiConnected = _hashiReachable ?? (snapshot != null);
        var discoveredSig = string.Join(";", _discovered.Select(d => $"{d.InstanceId}|{d.BaseUrl}|{d.Status}|{d.Environment}|{d.AgentName}"));
        var signature = snapshot?.Data.ToJsonString() + "|" + binding.InstanceId + "|" + binding.BaseUrl + "|" +
                        hashiConnected + "|" + discoveredSig + "|" + companionVisible + "|" + loading + "|" +
                        instanceSwitching + "|" + routeBusy + "|" + notice + "|" + error;
        if (_renderSignature == signature) return;
        if (!_instance.IsDropDownOpen) _renderSignature = signature;
        _rendering = true;
        try
        {
            _snapshot = snapshot;
            _boundInstanceId = binding.InstanceId;
            _boundBaseUrl = binding.BaseUrl;
            List<QuickChoice> instances;
            if (_discovered.Count > 0)
            {
                instances = _discovered.Select(d => new QuickChoice(
                    d.InstanceId,
                    d.FormatSummary(connected: hashiConnected &&
                        string.Equals(d.InstanceId, binding.InstanceId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.BaseUrl, binding.BaseUrl, StringComparison.OrdinalIgnoreCase)),
                    Available: true,
                    BaseUrl: d.BaseUrl)).ToList();
            }
            else
            {
                instances = snapshot?.Instances.ToList() ?? new List<QuickChoice>();
            }
            if (binding.IsConfigured && !instances.Any(x =>
                string.Equals(x.Value, binding.InstanceId, StringComparison.OrdinalIgnoreCase) &&
                (x.BaseUrl.Length == 0 || string.Equals(x.BaseUrl, binding.BaseUrl, StringComparison.OrdinalIgnoreCase))))
                instances.Insert(0, new(binding.InstanceId, binding.InstanceId, BaseUrl: binding.BaseUrl));
            if (!_instance.IsDropDownOpen)
                Fill(_instance, instances, binding.InstanceId, binding.BaseUrl);
            Fill(_agent, snapshot?.Agents ?? [], snapshot?.AgentId ?? "");
            Fill(_backend, snapshot?.BackendChoices ?? [], CurrentBackend());
            Fill(_model, snapshot?.Models ?? [], snapshot?.Model ?? "");
            Fill(_effort, snapshot?.Efforts ?? [], snapshot?.Effort ?? "");
            _instance.IsEnabled = !instanceSwitching && !routeBusy;
            _agent.IsEnabled = !loading && !routeBusy && snapshot != null;
            _backend.IsEnabled = !loading && snapshot is { Online: true, Busy: false } && snapshot.Can("backend") && snapshot.BackendChoices.Any(x => x.Available);
            _model.IsEnabled = !loading && snapshot is { Online: true } && snapshot.Can("model") && snapshot.Models.Count > 0;
            _effort.IsEnabled = !loading && snapshot is { Online: true } && snapshot.Can("effort") && snapshot.Efforts.Count > 0;
            _display.Content = Loc.T(companionVisible ? "quick.hide" : "quick.show");
            AutomationProperties.SetName(_display, (string)_display.Content);

            if (snapshot == null)
            {
                _statusDot.Fill = hashiConnected
                    ? FloatingControlStyles.Brush(0xF5, 0x9E, 0x0B)
                    : FloatingControlStyles.Brush(0x64, 0x74, 0x8B);
                _summary.Text = Loc.T(hashiConnected ? "quick.connected_hashi_only" : "quick.disconnected");
            }
            else if (string.IsNullOrWhiteSpace(snapshot.AgentId))
            {
                _statusDot.Fill = FloatingControlStyles.Brush(0xF5, 0x9E, 0x0B);
                _summary.Text = Loc.T("quick.connected_no_agent");
            }
            else if (!snapshot.Online)
            {
                _statusDot.Fill = FloatingControlStyles.Brush(0xF5, 0x9E, 0x0B);
                _summary.Text = Loc.T("quick.connected_agent_offline", snapshot.AgentName);
            }
            else
            {
                _statusDot.Fill = FloatingControlStyles.Brush(0x22, 0xC5, 0x5E);
                _summary.Text = Loc.T("quick.connected") +
                    " · " + snapshot.AgentName + "\n" + snapshot.Engine +
                    (snapshot.Provider.Length > 0 ? " · " + snapshot.Provider : "") +
                    " · " + snapshot.Model + (snapshot.Effort.Length > 0 ? " · " + snapshot.Effort : "");
            }

            _notice.Text = loading ? Loc.T("quick.loading") : notice.Length > 0 ? notice :
                routeBusy ? Loc.T("quick.recording") : snapshot?.Busy == true ? Loc.T("quick.busy") :
                snapshot?.Efforts.Count == 0 && snapshot?.Online == true ? Loc.T("quick.effort.none") : Loc.T("quick.scope");
            _notice.Foreground = error ? FloatingControlStyles.Brush(0xFC, 0xA5, 0xA5) : FloatingControlStyles.InkMuted;
        }
        finally { _rendering = false; }
    }
}
