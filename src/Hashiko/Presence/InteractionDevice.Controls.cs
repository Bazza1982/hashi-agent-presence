using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Hashiko.Presence;

public partial class InteractionDevice
{
    private Grid _pttSurface = null!, _inputActions = null!, _footer = null!;
    private TextBlock _pttLabel = null!;
    private Button _phoneButton = null!, _videoButton = null!, _hangupButton = null!, _typeButton = null!, _muteButton = null!, _callSettings = null!;
    private Grid _callFooter = null!;
    private Border _moveGrip = null!;
    private bool _desktopAvailable, _desktopPending, _legacyInCall, _desktopInCall, _externalMediaBusy;
    public event Action<string>? DesktopActionRequested;

    private static Brush DeviceBrush(byte r, byte g, byte b) => FloatingControlStyles.Brush(r, g, b);

    private sealed class PassiveActionButton : Button
    {
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            // A passive desktop window must receive the first click without trying
            // to focus itself. Keyboard focus remains available in explicit input mode.
            var focusable = Focusable;
            if (Window.GetWindow(this)?.ShowActivated != true) Focusable = false;
            try { base.OnMouseLeftButtonDown(e); }
            finally { Focusable = focusable; }
        }
    }

    private static Button IconButton(string icon, string label, double width = 44, double height = 38, double iconSize = 19, Brush? stroke = null, Style? style = null)
    {
        var glyph = CommunicatorIcons.Create(icon, iconSize);
        if (stroke != null) glyph.Stroke = stroke;
        var button = new PassiveActionButton
        {
            Content = glyph,
            Width = width,
            Height = height,
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Style = style ?? FloatingControlStyles.GhostButton,
            Cursor = Cursors.Hand,
            Padding = new Thickness(0),
            Focusable = true,
            IsTabStop = true,
            ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        return button;
    }

    private static Button CircleButton(string icon, Brush fill, Brush rim, Brush glyphStroke, string label)
    {
        var button = IconButton(icon, label, width: 44, height: 44, iconSize: 20, stroke: glyphStroke, style: FloatingControlStyles.CircleButton);
        button.Background = fill;
        button.BorderBrush = rim;
        return button;
    }

    private void BuildControls()
    {
        // Seamless single-border chassis matching the 18px rounded window region.
        var body = new Border
        {
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(10, 6, 10, 10),
            Margin = new Thickness(0),
            Background = FloatingControlStyles.WindowSurface,
            BorderBrush = FloatingControlStyles.Brush(0x2B, 0x36, 0x4C),
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true
        };
        var root = new Grid();
        foreach (var height in new[] { 20d, 52, 122, 46, 46 })
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Child = root;
        Content = body;

        // Row 0: Subtle tactile pill drag handle
        _moveGrip = new Border { Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        var gripBar = new Border
        {
            Width = 36,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = FloatingControlStyles.Brush(0x47, 0x55, 0x69),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _moveGrip.MouseEnter += (_, _) => gripBar.Background = FloatingControlStyles.Brush(0x7B, 0x8D, 0xAC);
        _moveGrip.MouseLeave += (_, _) => gripBar.Background = FloatingControlStyles.Brush(0x47, 0x55, 0x69);
        _moveGrip.Child = gripBar;
        AutomationProperties.SetName(_moveGrip, Loc.T("device.move"));
        WireGrip(_moveGrip);
        root.Children.Add(_moveGrip);

        // Row 1: OLED-style status pill card
        var screen = new Border
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 4),
            Background = FloatingControlStyles.CardSurface,
            BorderBrush = FloatingControlStyles.SubtleBorder,
            BorderThickness = new Thickness(1)
        };
        var display = new Grid();
        display.ColumnDefinitions.Add(new ColumnDefinition());
        display.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        display.RowDefinitions.Add(new RowDefinition());
        display.RowDefinitions.Add(new RowDefinition());
        _nameText = new TextBlock
        {
            FontFamily = FloatingControlStyles.DisplayFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = FloatingControlStyles.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _agentText = new TextBlock
        {
            FontSize = 11,
            Foreground = FloatingControlStyles.InkSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _connectionDot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = FloatingControlStyles.Brush(0x64, 0x74, 0x8B),
            Stroke = FloatingControlStyles.Brush(0x33, 0x41, 0x55),
            StrokeThickness = 1.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_connectionDot, 1);
        Grid.SetRow(_agentText, 1);
        Grid.SetColumnSpan(_agentText, 2);
        display.Children.Add(_nameText);
        display.Children.Add(_agentText);
        display.Children.Add(_connectionDot);
        screen.Child = display;
        Grid.SetRow(screen, 1);
        root.Children.Add(screen);

        // Row 2: Hero PTT orb + twin tinted-glass call orbs
        var primaryActions = new Grid { Margin = new Thickness(0, 4, 0, 2) };
        primaryActions.ColumnDefinitions.Add(new ColumnDefinition());
        primaryActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        primaryActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });

        var holdArea = new Grid { VerticalAlignment = VerticalAlignment.Center };
        holdArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(88) });
        holdArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        _pttSurface = new Grid
        {
            Width = 82,
            Height = 82,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Focusable = true
        };
        _pttFace = new Ellipse { Width = 82, Height = 82, IsHitTestVisible = false };
        _pttGlyph = CommunicatorIcons.Create("microphone", 32);
        _pttGlyph.StrokeThickness = 1.9;
        _pttGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _pttGlyph.VerticalAlignment = VerticalAlignment.Center;
        _pttSurface.Children.Add(_pttFace);
        _pttSurface.Children.Add(_pttGlyph);
        _pttLabel = new TextBlock
        {
            Foreground = FloatingControlStyles.InkPrimary,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        Grid.SetRow(_pttLabel, 1);
        holdArea.Children.Add(_pttSurface);
        holdArea.Children.Add(_pttLabel);
        WireHold(_pttSurface);
        primaryActions.Children.Add(holdArea);

        var calls = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 18)
        };
        _phoneButton = CircleButton(
            "phone",
            FloatingControlStyles.VerticalGradient(Color.FromRgb(0x19, 0x35, 0x52), Color.FromRgb(0x11, 0x22, 0x36)),
            FloatingControlStyles.Brush(0x38, 0xBD, 0xF8),
            FloatingControlStyles.Brush(0xE0, 0xF2, 0xFE),
            Loc.T("device.phone"));
        _videoButton = CircleButton(
            "video",
            FloatingControlStyles.VerticalGradient(Color.FromRgb(0x2F, 0x21, 0x4D), Color.FromRgb(0x1E, 0x16, 0x33)),
            FloatingControlStyles.Brush(0xA7, 0x8B, 0xFA),
            FloatingControlStyles.Brush(0xED, 0xE9, 0xFE),
            Loc.T("device.video"));
        _phoneButton.Margin = new Thickness(0, 0, 0, 8);
        _phoneButton.Click += (_, _) => RequestDesktopAction("start_phone");
        _videoButton.Click += (_, _) => RequestDesktopAction("start_call");
        calls.Children.Add(_phoneButton);
        calls.Children.Add(_videoButton);
        Grid.SetColumn(calls, 2);
        primaryActions.Children.Add(calls);
        Grid.SetRow(primaryActions, 2);
        root.Children.Add(primaryActions);

        // Row 3: Full-width tactile keyboard pill (+ optional stop-voice / mute)
        _inputActions = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        _inputActions.ColumnDefinitions.Add(new ColumnDefinition());
        _inputActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var type = _typeButton = IconButton(
            "keyboard",
            Loc.T("device.type"),
            width: double.NaN,
            height: 38,
            iconSize: 20,
            stroke: FloatingControlStyles.Brush(0xDC, 0xE4, 0xF2),
            style: FloatingControlStyles.Button);
        type.HorizontalAlignment = HorizontalAlignment.Stretch;
        type.Background = FloatingControlStyles.CardSurface;
        type.BorderBrush = FloatingControlStyles.HairlineBorder;
        type.BorderThickness = new Thickness(1);
        type.Click += (_, _) => ToggleTextPanel();

        _muteButton = new PassiveActionButton
        {
            Height = 38,
            Visibility = Visibility.Collapsed,
            Style = FloatingControlStyles.Button,
            Background = FloatingControlStyles.ElevatedSurface,
            BorderBrush = FloatingControlStyles.HairlineBorder,
            Foreground = FloatingControlStyles.InkPrimary,
            FontSize = 12,
            FontWeight = FontWeights.Medium
        };
        _muteButton.Click += (_, _) => { if (_desktopMedia?.Active == true && _desktopTelemetryLive) RequestDesktopAction("toggle_mute"); };
        Grid.SetColumnSpan(_muteButton, 2);
        _inputActions.Children.Add(_muteButton);

        _stopVoice = IconButton(
            "stop",
            Loc.T("device.stop_voice"),
            width: 38,
            height: 38,
            iconSize: 16,
            stroke: FloatingControlStyles.Brush(0xFE, 0xCA, 0xCA),
            style: FloatingControlStyles.DangerButton);
        _stopVoice.Visibility = Visibility.Collapsed;
        _stopVoice.IsEnabled = false;
        _stopVoice.Margin = new Thickness(6, 0, 0, 0);
        AutomationProperties.SetAutomationId(_stopVoice, "voice-stop");
        _stopVoice.Click += (_, _) => { if (_voicePlaying && !_inCall) VoiceStopRequested?.Invoke(); };
        Grid.SetColumn(_stopVoice, 1);
        _inputActions.Children.Add(type);
        _inputActions.Children.Add(_stopVoice);
        Grid.SetRow(_inputActions, 3);
        root.Children.Add(_inputActions);

        // Row 4: Unified segmented utility dock (Companion Visibility | Quick Controls)
        _footer = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        var dockBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = FloatingControlStyles.Brush(0x14, 0x1A, 0x26),
            BorderBrush = FloatingControlStyles.SubtleBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3)
        };
        var dockGrid = new Grid();
        dockGrid.ColumnDefinitions.Add(new ColumnDefinition());
        dockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        dockGrid.ColumnDefinitions.Add(new ColumnDefinition());

        var utilityStroke = FloatingControlStyles.Brush(0xCB, 0xD5, 0xE1);
        _hideCompanion = IconButton("eye", Loc.T("quick.hide"), width: double.NaN, height: 36, iconSize: 19, stroke: utilityStroke);
        _hideCompanion.HorizontalAlignment = HorizontalAlignment.Stretch;
        _quickSettings = IconButton("settings", Loc.T("quick.title"), width: double.NaN, height: 36, iconSize: 19, stroke: utilityStroke);
        _quickSettings.HorizontalAlignment = HorizontalAlignment.Stretch;
        _hideCompanion.Click += (_, _) => CompanionVisibilityRequested?.Invoke();
        _quickSettings.Click += (_, _) => QuickControlsRequested?.Invoke();

        var divider = new Border
        {
            Width = 1,
            Margin = new Thickness(0, 7, 0, 7),
            Background = FloatingControlStyles.SubtleBorder
        };
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(_quickSettings, 2);
        dockGrid.Children.Add(_hideCompanion);
        dockGrid.Children.Add(divider);
        dockGrid.Children.Add(_quickSettings);
        dockBorder.Child = dockGrid;
        _footer.Children.Add(dockBorder);
        Grid.SetRow(_footer, 4);
        root.Children.Add(_footer);

        // Call-mode footer: crimson hangup pill + settings pill
        _hangupButton = IconButton("hangup", Loc.T("device.hangup"), width: double.NaN, height: 38, iconSize: 20, stroke: Brushes.White, style: FloatingControlStyles.Button);
        _hangupButton.Background = FloatingControlStyles.VerticalGradient(Color.FromRgb(0xE1, 0x1D, 0x48), Color.FromRgb(0xBE, 0x12, 0x3C));
        _hangupButton.BorderBrush = FloatingControlStyles.Brush(0xFB, 0x71, 0x85);
        _hangupButton.BorderThickness = new Thickness(1);
        _hangupButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _hangupButton.Visibility = Visibility.Collapsed;
        _hangupButton.Click += (_, _) => { if (_inCall) HangupRequested?.Invoke(); else if (_desktopCancellable) CancelDesktopLaunchRequested?.Invoke(); };

        _callFooter = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        _callFooter.ColumnDefinitions.Add(new ColumnDefinition());
        _callFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        _callFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        _callSettings = IconButton("settings", Loc.T("quick.title"), width: 40, height: 38, iconSize: 19, stroke: utilityStroke, style: FloatingControlStyles.Button);
        _callSettings.Background = FloatingControlStyles.CardSurface;
        _callSettings.BorderBrush = FloatingControlStyles.HairlineBorder;
        _callSettings.BorderThickness = new Thickness(1);
        _callSettings.Click += (_, _) => QuickControlsRequested?.Invoke();
        Grid.SetColumn(_callSettings, 2);
        _callFooter.Children.Add(_hangupButton);
        _callFooter.Children.Add(_callSettings);
        Grid.SetRow(_callFooter, 4);
        root.Children.Add(_callFooter);

        // Side text input panel (housed inside DeviceSideWindow)
        _textPanel = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 2) };
        _textPanel.RowDefinitions.Add(new RowDefinition());
        _textPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _textPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _textBox = new TextBox
        {
            FontSize = 14,
            Height = 104,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AcceptsReturn = false,
            Style = FloatingControlStyles.DarkTextBox
        };
        AutomationProperties.SetName(_textBox, Loc.T("device.type"));
        _textBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !e.IsRepeat) { SubmitText(); e.Handled = true; }
        };
        var draftActions = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        _discardDraftButton = new Button
        {
            Content = Loc.T("device.voice_confirmation.discard_draft"),
            Height = 38,
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 12,
            Visibility = Visibility.Collapsed,
            Style = FloatingControlStyles.DangerButton
        };
        _discardDraftButton.Click += (_, _) => DiscardVoiceDraft();
        DockPanel.SetDock(_discardDraftButton, Dock.Left);
        _sendButton = new Button
        {
            Content = Loc.T("device.send"),
            Height = 38,
            FontSize = 13,
            Style = FloatingControlStyles.PrimaryButton
        };
        _sendButton.Click += (_, _) => SubmitText();
        draftActions.Children.Add(_discardDraftButton);
        draftActions.Children.Add(_sendButton);
        Grid.SetRow(draftActions, 1);
        _textPanel.Children.Add(_textBox);
        _textPanel.Children.Add(draftActions);
        _savedDraftsButton = new Button
        {
            Content = Loc.T("device.voice_confirmation.saved_drafts"),
            Height = 30,
            Margin = new Thickness(0, 6, 0, 0),
            FontSize = 12,
            Style = FloatingControlStyles.Button
        };
        _savedDraftsButton.Click += (_, _) => OpenSavedDrafts();
        Grid.SetRow(_savedDraftsButton, 2);
        _textPanel.Children.Add(_savedDraftsButton);

        BuildSidePanel();
        StartDesktopDisplay();
        StartLayoutWatch();
        ApplyQuickLanguage();
        ApplyVoiceStopLanguage();
        UpdatePttVisual();
        UpdateDesktopAvailability();
        UpdateInputActionAvailability();
    }

    private void ApplyCommunicatorLanguage()
    {
        AutomationProperties.SetName(_moveGrip, Loc.T("device.move"));
        AutomationProperties.SetName(_typeButton, Loc.T("device.type"));
        _typeButton.ToolTip = Loc.T("device.type");
        AutomationProperties.SetName(_phoneButton, Loc.T("device.phone"));
        AutomationProperties.SetName(_videoButton, Loc.T("device.video"));
        AutomationProperties.SetName(_hangupButton, Loc.T("device.hangup"));
        _hangupButton.ToolTip = Loc.T("device.hangup");
        AutomationProperties.SetName(_callSettings, Loc.T("quick.title"));
        _callSettings.ToolTip = Loc.T("quick.title");
        UpdateCallFooter();
        UpdateInputActionAvailability();
        UpdatePttVisual();
    }

    public void SetExternalMediaBusy(bool busy)
    {
        _externalMediaBusy = busy;
        if (busy) CancelPttGesture();
        UpdatePttVisual();
    }

    public void SetDesktopPending(bool pending)
    {
        _desktopPending = pending;
        if (pending) CancelPttGesture();
        UpdateInputActionAvailability();
        UpdatePttVisual();
    }

    public void SetDesktopInCall(bool active)
    { _desktopInCall = active; ApplyInCall(_legacyInCall || _desktopInCall); }

    public void SetDesktopAvailable(bool available)
    {
        _desktopAvailable = available;
        UpdateDesktopAvailability();
    }

    public void RequestDesktopAction(string action)
    {
        if (!_desktopAvailable || DesktopActionRequested == null)
        { ShowStatus(Loc.T("device.workbench_unavailable"), autoRestore: false); return; }
        if (_desktopPending || _pttHeld || (_externalMediaBusy && action is "start_phone" or "start_call") || (_inCall && action is "start_phone" or "start_call")) return;
        DesktopActionRequested.Invoke(action);
    }

    private void UpdateDesktopAvailability()
    {
        foreach (var button in new[] { _phoneButton, _videoButton })
        {
            button.IsEnabled = _desktopAvailable && !_desktopPending && !_pttHeld && !_inCall && !_externalMediaBusy;
            ToolTipService.SetShowOnDisabled(button, true);
        }
        _phoneButton.ToolTip = Loc.T(_desktopAvailable ? "device.phone" : "device.workbench_unavailable");
        _videoButton.ToolTip = Loc.T(_desktopAvailable ? "device.video" : "device.workbench_unavailable");
    }

    private void UpdatePttVisual()
    {
        _pttFace.Fill = _inCall || _externalMediaBusy
            ? FloatingControlStyles.VerticalGradient(Color.FromRgb(0x3B, 0x4A, 0x62), Color.FromRgb(0x1E, 0x29, 0x3B))
            : _pttHeld
                ? FloatingControlStyles.VerticalGradient(Color.FromRgb(0xFB, 0x71, 0x85), Color.FromRgb(0xBE, 0x12, 0x3C))
                : FloatingControlStyles.VerticalGradient(Color.FromRgb(0x1B, 0xD2, 0x95), Color.FromRgb(0x09, 0x7A, 0x56));
        _pttFace.Stroke = _pttHovered
            ? FloatingControlStyles.Brush(0xF8, 0xFA, 0xFC)
            : _inCall || _externalMediaBusy
                ? FloatingControlStyles.Brush(0x64, 0x74, 0x8B)
                : _pttHeld
                    ? FloatingControlStyles.Brush(0xFD, 0xA4, 0xAF)
                    : FloatingControlStyles.Brush(0x6E, 0xE7, 0xB7);
        _pttFace.StrokeThickness = _pttHovered ? 2.2 : 1.35;
        _pttFace.Effect = null; // Avoid a persistent GPU glow on a constant desktop surface.
        _pttGlyph.Data = CommunicatorIcons.Geometry(_desktopMedia?.Transport == "call" ? "video" : _inCall ? "phone" : "microphone");
        _pttLabel.FontSize = _desktopMedia != null ? 9.5 : 10.5;
        _pttLabel.Text = _desktopMedia != null ? DesktopCallLabel() : Loc.T(_inCall || _externalMediaBusy ? "device.call_media_busy" : _desktopPending ? "device.desktop_pending" : _pttHeld ? "device.release" : "device.hold");
        var accessibleLabel = _pttLabel.Text;
        if (!_inCall && !_externalMediaBusy && !_desktopPending && !_pttHeld) _pttLabel.Text = "";
        _pttSurface.Cursor = _inCall || _externalMediaBusy ? Cursors.Arrow : Cursors.Hand;
        AutomationProperties.SetName(_pttSurface, accessibleLabel);
        UpdateDesktopAvailability();
    }

    private void ApplyVoiceStopLanguage()
    {
        _stopVoice.ToolTip = Loc.T("device.stop_voice.tip");
        AutomationProperties.SetName(_stopVoice, Loc.T("device.stop_voice"));
        AutomationProperties.SetHelpText(_stopVoice, Loc.T("device.stop_voice.tip"));
    }

    /// <summary>Legacy scoped AP media occupancy, never a claim that a WB call connected.</summary>
    public void SetInCall(bool inCall)
    { _legacyInCall = inCall; ApplyInCall(_legacyInCall || _desktopInCall); }

    private void ApplyInCall(bool inCall)
    {
        if (_inCall == inCall) return;
        if (inCall) CancelPttGesture();
        _inCall = inCall;
        UpdateVoiceStop();
        UpdatePttVisual();
        UpdateCallFooter();
        UpdateInputActionAvailability();
        if (!inCall) UpdateRouteDisplay();
    }
}
