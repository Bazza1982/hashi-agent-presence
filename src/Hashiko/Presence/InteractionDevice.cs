using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using TextBox = System.Windows.Controls.TextBox;

namespace Hashiko.Presence;

/// <summary>
/// The floating walkie-talkie interaction device.
///   · press-and-hold the round button → PttStarted / PttStopped
///   · click the ⌨ key                  → expands the text input area
///   · Enter or Send                    → one confirmed TextSender submission
/// Draggable by the grip strip and always on top. It remains non-activating
/// except while the user explicitly opens text entry or a voice confirmation.
/// </summary>
public partial class InteractionDevice : Window
{
    /// <summary>Design size in DIPs (WPF units).</summary>
    public const double DesignWidth = 168;
    public const double DesignHeight = 318;

    private Ellipse _pttFace = null!;
    private System.Windows.Shapes.Path _pttGlyph = null!;
    private bool _inCall;
    private Grid _textPanel = null!;
    private TextBlock _nameText = null!;
    private Button _sendButton = null!;
    private Button _discardDraftButton = null!;
    private Button _savedDraftsButton = null!;
    private TextBox _textBox = null!;
    private SafeVoiceDraftStore? _voiceDraftStore;
    private SafeVoiceDraftScope? _voiceDraftScope;
    private SafeVoiceDraftScope? _ordinaryDraftScope;
    public bool LastKeptDraftSeparate { get; private set; }
    private bool _suppressDraftSave;
    public SafeVoiceDraftScope? ActiveVoiceDraftScope => _voiceDraftScope;
    public event Action? TextPanelOpened;
    public event Action? SavedDraftSelected;
    public event Action? UseCurrentSessionRequested;
    private readonly DispatcherTimer _reassertTimer;
    private readonly DispatcherTimer _statusTimer;
    private string _routeLabel = "";
    private bool _pttHeld;
    private bool _pttHovered;
    private bool _dragMoved;
    private bool _dragging;
    private bool _placing;
    private IntPtr _interactivePreviousForeground;
    private Rectangle _physRect;
    private Point _dragStartCursor;
    private Rectangle _dragStartRect;
    private readonly FloatingTopmostGuard _topmostGuard;
    private TextBlock _agentText = null!;
    private Ellipse _connectionDot = null!;
    private Button _hideCompanion = null!;
    private Button _quickSettings = null!;
    private Button _stopVoice = null!;
    private bool _voicePlaying;
    public event Action? VoiceStopRequested;
    public event Action? QuickControlsRequested;
    public event Action? CompanionVisibilityRequested;
    public Rectangle PhysicalBounds => _physRect;
    public void ReassertTopmost() => _topmostGuard.Raise();
    internal IntPtr PassiveForeground => _textPanel.Visibility == Visibility.Visible
        ? Native.GetForegroundWindow() : _topmostGuard.LastExternalForeground;

    /// <summary>PTT button pressed (start of a hold-to-talk gesture).</summary>
    public event Action? PttStarted;

    /// <summary>PTT button released (end of a hold-to-talk gesture).</summary>
    public event Action? PttStopped;

    /// <summary>Dedicated hangup action; the host ends its scoped call.</summary>
    public event Action? HangupRequested;


    /// <summary>Right-click anywhere on the device; physical screen point.</summary>
    public event Action<Point>? MenuRequested;

    /// <summary>Physical top-left after a drag.</summary>
    public event Action<Point>? PositionChanged;

    public InteractionDevice()
    {
        _topmostGuard = new FloatingTopmostGuard(this);
        Title = Loc.T("device.title");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        // opaque window: layered (AllowsTransparency) windows lose mouse
        // hit-testing on this machine (clicks pass straight through)
        AllowsTransparency = false;
        Background = FloatingControlStyles.Brush(0x0D, 0x10, 0x18);
        FontFamily = FloatingControlStyles.UiFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Topmost = true;
        Width = DesignWidth * _layoutScale;
        Height = DesignHeight * _layoutScale;

        _reassertTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _reassertTimer.Tick += (_, _) =>
        {
            _reassertTimer.Stop();
            if (_dragging) return;
            var r = Native.GetWindowRect(WindowHwnd);
            if (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0) return;
            var scale = Native.GetMonitorScaleAt(
                r.Left + (r.Right - r.Left) / 2,
                r.Top + (r.Bottom - r.Top) / 2);
            var w = Math.Max(1, (int)Math.Round(DesignWidth * _layoutScale * scale));
            var h = Math.Max(1, (int)Math.Round(DisplayedDesignHeight * _layoutScale * scale));
            PlacePhysical(new Rectangle(r.Left, r.Top, w, h));
        };

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            ClearStatus(); UpdateRouteDisplay();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.AddExStyles(hwnd, (long)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            UpdateRegion();
        };
        SizeChanged += (_, _) => UpdateRegion();

        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var pos = System.Windows.Forms.Cursor.Position;
            MenuRequested?.Invoke(new Point(pos.X, pos.Y));
        };

        // A device window that crosses a DPI boundary gets a WM_DPICHANGED
        // suggested rect from WPF. Re-place from the stored PHYSICAL rect —
        // never from Width/Height (DIP), which is what made the window grow
        // 120 → 210 → 368 → 644 and then collapse to 1×1 in a loop.
        DpiChanged += (_, _) =>
        {
            if (_placing || _dragging) return;
            _reassertTimer.Stop();
            _reassertTimer.Start();
        };

        BuildControls();
        _textBox.TextChanged += (_, _) =>
        {
            if (!_suppressDraftSave) SaveVoiceDraft();
            UpdateTextSendAvailability();
            if (!_suppressDraftSave && HasPreviousSubmission(_textBox.Text.Trim()))
                ShowStatus(Loc.T(IsAlreadyAcceptedText(_textBox.Text.Trim())
                    ? "device.voice_confirmation.cleanup_failed"
                    : "device.voice_confirmation.previous_send_unknown"), autoRestore: false);
        };
        ((FrameworkElement)Content).LayoutTransform = new ScaleTransform(_layoutScale, _layoutScale);
    }

    public IntPtr WindowHwnd
    {
        get
        {
            try { return new WindowInteropHelper(this).Handle; }
            catch { return IntPtr.Zero; }
        }
    }

    private void UpdateRegion()
    {
        try
        {
            var hwnd = WindowHwnd;
            if (hwnd == IntPtr.Zero) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = _physRect.Width > 0
                ? _physRect.Width
                : (int)Math.Ceiling(Math.Max(1, ActualWidth) * dpi.DpiScaleX);
            var h = _physRect.Height > 0
                ? _physRect.Height
                : (int)Math.Ceiling(Math.Max(1, ActualHeight) * dpi.DpiScaleY);
            var scale = _physRect.Width > 0 ? _physRect.Width / DesignWidth : dpi.DpiScaleX;
            var radius = (int)Math.Round(18 * scale);
            Native.SetRoundedRegion(hwnd, w, h, radius);
        }
        catch { }
    }

    /// <summary>
    /// Save the current physical rect after a drag and re-size it for the
    /// monitor it now lives on. Reading the live window rect (instead of the
    /// pre-drag one) is what lets the device cross a DPI boundary.
    /// </summary>
    private void SavePhysicalPosition()
    {
        var r = Native.GetWindowRect(WindowHwnd);
        if (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0) return;
        var scale = Native.GetMonitorScaleAt(
            r.Left + (r.Right - r.Left) / 2,
            r.Top + (r.Bottom - r.Top) / 2);
        var w = Math.Max(1, (int)Math.Round(DesignWidth * _layoutScale * scale));
        var h = Math.Max(1, (int)Math.Round(DisplayedDesignHeight * _layoutScale * scale));
        _physRect = new Rectangle(r.Left, r.Top, w, h);
        PlacePhysical(_physRect);
        var actual = Native.GetWindowRect(WindowHwnd);
        _physRect = new Rectangle(actual.Left, actual.Top,
            actual.Right - actual.Left, actual.Bottom - actual.Top);
        PositionChanged?.Invoke(new Point(actual.Left, actual.Top));
    }

    /// <summary>
    /// Place the device at a physical top-left position, sizing it from the
    /// TARGET monitor's scale. The caller already resolved the scale with
    /// GetDpiForMonitor, so this never depends on the window's current DPI
    /// context (which is exactly what flipped during a screen switch).
    /// </summary>
    public void Place(int x, int y, double scale)
    {
        if (scale < 0.5 || scale > 4.0) scale = 1.0;
        var w = Math.Max(1, (int)Math.Round(DesignWidth * _layoutScale * scale));
        var h = Math.Max(1, (int)Math.Round(DisplayedDesignHeight * _layoutScale * scale));
        PlacePhysical(new Rectangle(x, y, w, h));
    }

    private void PlacePhysical(Rectangle r, bool log = true)
    {
        if (!_dragging)
        {
            var work = System.Windows.Forms.Screen.FromRectangle(r).WorkingArea;
            r.X = Math.Clamp(r.X, work.Left, Math.Max(work.Left, work.Right - r.Width));
            r.Y = Math.Clamp(r.Y, work.Top, Math.Max(work.Top, work.Bottom - r.Height));
        }
        _physRect = r;
        var hwnd = WindowHwnd;
        if (hwnd == IntPtr.Zero) return;
        _placing = true;
        try
        {
            var flags = (uint)(Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, r.X, r.Y, r.Width, r.Height, flags);
            var rr = Native.GetWindowRect(hwnd);
            if (rr.Left != r.X || rr.Top != r.Y ||
                rr.Right - rr.Left != r.Width || rr.Bottom - rr.Top != r.Height)
            {
                // WPF applied the DIP-scaled WM_DPICHANGED suggestion during
                // the first call; the second physical placement wins.
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, r.X, r.Y, r.Width, r.Height, flags);
                rr = Native.GetWindowRect(hwnd);
            }
            UpdateRegion();
            if (log)
                Logger.Info($"device place: req=({r.X},{r.Y}) {r.Width}x{r.Height} actual=({rr.Left},{rr.Top} {rr.Right - rr.Left}x{rr.Bottom - rr.Top})");
        }
        catch { }
        finally { _placing = false; }
        _sideWindow?.PlaceBeside();
    }

    /// <summary>Project the playback owner's state without changing layout size.</summary>
    public void SetVoicePlayback(bool playing)
    {
        _voicePlaying = playing;
        UpdateVoiceStop();
    }

    private void UpdateVoiceStop()
    {
        var available = _voicePlaying && !_inCall;
        _stopVoice.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        _stopVoice.IsEnabled = available;
    }

    private void ToggleTextPanel()
    {
        var open = _textPanel.Visibility != Visibility.Visible;
        _textPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        if (open) BeginInteractiveInput();
        RefreshSidePanel(activate: open);
        if (open) TextPanelOpened?.Invoke();

        if (open)
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _textBox.Focus();
                    Keyboard.Focus(_textBox);
                }
                catch { }
            }, DispatcherPriority.Input);
        }
        else EndInteractiveInput();
    }

    private void BeginInteractiveInput()
    {
        var hwnd = WindowHwnd;
        if (hwnd == IntPtr.Zero) return;
        var foreground = Native.GetForegroundWindow();
        if (foreground != hwnd) _interactivePreviousForeground = foreground;
        Native.SetNoActivate(hwnd, false);
        try
        {
            ShowActivated = true;
            Activate();
            Native.SetForegroundWindow(hwnd);
        }
        catch { }
    }

    private void EndInteractiveInput()
    {
        var hwnd = WindowHwnd;
        if (hwnd != IntPtr.Zero) Native.SetNoActivate(hwnd, true);
        ShowActivated = false;
        var previous = _interactivePreviousForeground;
        _interactivePreviousForeground = IntPtr.Zero;
        if (previous != IntPtr.Zero && previous != hwnd)
        {
            try { Native.SetForegroundWindow(previous); } catch { }
        }
    }

    /// <summary>Show the Safe Voice transcript and require an explicit choice.</summary>
    public SafeVoiceChoice ConfirmVoiceTranscript(string transcript, Func<bool>? keepRequested = null)
    {
        var textEntryWasOpen = _textPanel.Visibility == Visibility.Visible;
        var kept = false;
        if (!textEntryWasOpen) BeginInteractiveInput();
        try
        {
            var dialog = new SafeVoiceConfirmWindow(this, transcript) { KeepRequested = keepRequested };
            dialog.ShowDialog();
            kept = dialog.Choice == SafeVoiceChoice.Keep && !LastKeptDraftSeparate;
            return dialog.Choice;
        }
        finally
        {
            if (!textEntryWasOpen || kept)
            {
                if (_textPanel.Visibility == Visibility.Visible)
                {
                    BeginInteractiveInput();
                    RefreshSidePanel(activate: true);
                    Dispatcher.BeginInvoke(() =>
                    {
                        _textBox.Focus();
                        Keyboard.Focus(_textBox);
                    }, DispatcherPriority.Input);
                }
                else EndInteractiveInput();
            }
        }
    }

    public void ConfigureVoiceDraftStore(SafeVoiceDraftStore store) => _voiceDraftStore = store;

    private bool SaveVoiceDraft(string? text = null, string? interaction = null, string? snapshot = null)
    {
        if (_voiceDraftScope == null) return true;
        try
        {
            _voiceDraftStore!.Save(new SafeVoiceDraft(_voiceDraftScope, text ?? _textBox.Text,
                interaction ?? _textInteraction, snapshot ?? _textSnapshot));
            return true;
        }
        catch
        {
            ShowStatus(Loc.T("device.voice_confirmation.save_failed"), autoRestore: false);
            return false;
        }
    }

    /// <summary>Persist first, preserve any existing input, then expose it for editing.</summary>
    public bool KeepVoiceDraft(SafeVoiceDraftScope scope, string transcript, string pendingId = "")
    {
        if (_voiceDraftStore == null || _textPending) return false;
        try
        {
            if (_voiceDraftScope != null && !SaveVoiceDraft())
                return false;
            var stored = _voiceDraftStore.Load(scope);
            var pendingIds = stored?.KeptPendingIds ?? Array.Empty<string>();
            if (!string.IsNullOrEmpty(pendingId) && Array.IndexOf(pendingIds, pendingId) >= 0)
            {
                if (stored?.Text.Length == 0)
                {
                    LastKeptDraftSeparate = _voiceDraftScope != scope && _textBox.Text.Length > 0;
                    ShowStatus(Loc.T("device.voice_confirmation.already_processed"));
                    return true;
                }
                LastKeptDraftSeparate = _voiceDraftScope != scope &&
                    (_voiceDraftScope != null || _textBox.Text.Length > 0);
                if (!LastKeptDraftSeparate && _voiceDraftScope == null)
                {
                    RestoreVoiceDraft(scope);
                    if (_voiceDraftScope != scope) return false;
                }
                var submitted = !LastKeptDraftSeparate && HasPreviousSubmission(_textBox.Text.Trim());
                var status = LastKeptDraftSeparate ? "device.voice_confirmation.kept_separately"
                    : "device.voice_confirmation.kept";
                if (submitted) status = IsAlreadyAcceptedText(_textBox.Text.Trim())
                    ? "device.voice_confirmation.cleanup_failed" : "device.voice_confirmation.previous_send_unknown";
                ShowStatus(Loc.T(status), autoRestore: !LastKeptDraftSeparate && !submitted);
                return true;
            }
            var existing = stored?.Text ?? "";
            LastKeptDraftSeparate = _voiceDraftScope == null && _textBox.Text.Length > 0 &&
                _ordinaryDraftScope != scope;
            if (!LastKeptDraftSeparate && (_voiceDraftScope == null || _voiceDraftScope == scope) &&
                _textBox.Text.Length > 0 && _textBox.Text != existing)
                existing = existing.Length == 0 ? _textBox.Text : existing + "\n\n" + _textBox.Text;
            var combined = existing.Length == 0 ? transcript : existing + "\n\n" + transcript;
            if (!string.IsNullOrEmpty(pendingId))
            {
                Array.Resize(ref pendingIds, pendingIds.Length + 1);
                pendingIds[^1] = pendingId;
            }
            _voiceDraftStore.Save(new SafeVoiceDraft(scope, combined, KeptPendingIds: pendingIds));
            if (LastKeptDraftSeparate)
            {
                ShowStatus(Loc.T("device.voice_confirmation.kept_separately"), autoRestore: false);
                return true;
            }
            _voiceDraftScope = scope;
            _ordinaryDraftScope = null;
            _discardDraftButton.Visibility = Visibility.Visible;
            _textInteraction = _textSnapshot = "";
            _suppressDraftSave = true;
            try { _textBox.Text = combined; }
            finally { _suppressDraftSave = false; }
            if (_textPanel.Visibility != Visibility.Visible) ToggleTextPanel();
            ShowStatus(Loc.T("device.voice_confirmation.kept"));
            return true;
        }
        catch
        {
            // The confirmation remains open with the original transcript.
            ShowStatus(Loc.T("device.voice_confirmation.save_failed"), autoRestore: false);
            return false;
        }
    }

    /// <summary>Restore only the current conversation, never overwrite ordinary input.</summary>
    public void RestoreVoiceDraft(SafeVoiceDraftScope scope)
    {
        if (_voiceDraftStore == null || _textPending) return;
        try
        {
            var saved = _voiceDraftStore.Load(scope);
            if (_voiceDraftScope != null && _voiceDraftScope != scope)
            {
                if (!SaveVoiceDraft()) return;
                _voiceDraftScope = null;
                _discardDraftButton.Visibility = Visibility.Collapsed;
                _suppressDraftSave = true;
                try { _textBox.Clear(); }
                finally { _suppressDraftSave = false; }
                _textInteraction = _textSnapshot = "";
            }
            if (_voiceDraftScope == scope || _textBox.Text.Length > 0) return;
            if (saved == null || saved.Text.Length == 0)
            {
                _ordinaryDraftScope = scope;
                return;
            }
            _ordinaryDraftScope = null;
            _voiceDraftScope = scope;
            _discardDraftButton.Visibility = Visibility.Visible;
            _textInteraction = saved.InteractionId;
            _textSnapshot = saved.Snapshot;
            _suppressDraftSave = true;
            try { _textBox.Text = saved.Text; }
            finally { _suppressDraftSave = false; }
            var submitted = HasPreviousSubmission(saved.Text.Trim());
            ShowStatus(Loc.T(IsAlreadyAcceptedText(saved.Text.Trim())
                ? "device.voice_confirmation.cleanup_failed"
                : submitted ? "device.voice_confirmation.previous_send_unknown"
                : "device.voice_confirmation.restored"), autoRestore: !submitted);
        }
        catch { ShowStatus(Loc.T("device.voice_confirmation.save_failed"), autoRestore: false); }
    }

    private void OpenSavedDrafts()
    {
        if (_voiceDraftStore == null || _textPending) return;
        try
        {
            var drafts = _voiceDraftStore.List(out var unreadable);
            var menu = new ContextMenu { PlacementTarget = _savedDraftsButton };
            foreach (var draft in drafts)
            {
                var scope = draft.Scope;
                var item = new MenuItem
                {
                    Header = $"{scope.Binding.InstanceId} · {scope.SessionId} · {scope.ContextGeneration}",
                    Tag = scope
                };
                item.Click += (_, _) =>
                {
                    SavedDraftSelected?.Invoke();
                    if (_voiceDraftScope == null && _textBox.Text.Length > 0)
                    {
                        ShowStatus(Loc.T("device.voice_confirmation.input_busy"), autoRestore: false);
                        return;
                    }
                    RestoreVoiceDraft(scope);
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new MenuItem { Header = Loc.T("device.voice_confirmation.no_drafts"), IsEnabled = false });
            if (_voiceDraftScope != null)
            {
                menu.Items.Add(new Separator());
                var useCurrent = new MenuItem { Header = Loc.T("device.voice_confirmation.use_current") };
                useCurrent.Click += (_, _) => UseCurrentSessionRequested?.Invoke();
                menu.Items.Add(useCurrent);
            }
            _savedDraftsButton.ContextMenu = menu;
            menu.IsOpen = true;
            if (unreadable)
                ShowStatus(Loc.T("device.voice_confirmation.some_unreadable"), autoRestore: false);
        }
        catch
        {
            ShowStatus(Loc.T("device.voice_confirmation.save_failed"), autoRestore: false);
        }
    }

    /// <summary>After explicit confirmation, copy the current text to a selected conversation.</summary>
    public bool CopyVoiceDraftTo(SafeVoiceDraftScope target)
    {
        if (_voiceDraftStore == null || _voiceDraftScope == null || _textPending) return false;
        if (IsAlreadyAcceptedText(_textBox.Text.Trim()))
        {
            ShowStatus(Loc.T("device.voice_confirmation.cleanup_failed"), autoRestore: false);
            return false;
        }
        if (_voiceDraftScope == target) return true;
        try
        {
            if (!SaveVoiceDraft()) return false;
            var existing = _voiceDraftStore.Load(target)?.Text ?? "";
            var combined = existing.Length == 0 ? _textBox.Text : existing + "\n\n" + _textBox.Text;
            _voiceDraftStore.Save(new SafeVoiceDraft(target, combined));
            _voiceDraftScope = target;
            _ordinaryDraftScope = null;
            _textInteraction = _textSnapshot = "";
            _suppressDraftSave = true;
            try { _textBox.Text = combined; }
            finally { _suppressDraftSave = false; }
            UpdateTextSendAvailability();
            ShowStatus(Loc.T("device.voice_confirmation.restored"));
            return true;
        }
        catch
        {
            ShowStatus(Loc.T("device.voice_confirmation.save_failed"), autoRestore: false);
            return false;
        }
    }

    private void DiscardVoiceDraft()
    {
        if (_voiceDraftScope == null || _textPending || !SaveVoiceDraft("", "", "")) return;
        _acceptedUnclearedInteractions.Remove(_textInteraction);
        _voiceDraftScope = null;
        _ordinaryDraftScope = null;
        _discardDraftButton.Visibility = Visibility.Collapsed;
        _suppressDraftSave = true;
        try { _textBox.Clear(); }
        finally { _suppressDraftSave = false; }
        _textInteraction = _textSnapshot = "";
        ShowStatus(Loc.T("device.discarded"));
    }

    /// <summary>Re-apply the current UI language to every visible label.</summary>
    public void ApplyLanguage()
    {
        Title = Loc.T("device.title");
        Icon ??= Branding.ProductIdentity.WindowIcon();
        _typeButton.ToolTip = Loc.T("device.type");
        _sideWindow.ApplyLanguage(_textPanel.Visibility == Visibility.Visible);
        UpdateTextSendAvailability();
        _discardDraftButton.Content = Loc.T("device.voice_confirmation.discard_draft");
        _savedDraftsButton.Content = Loc.T("device.voice_confirmation.saved_drafts");
        ApplyVoiceStopLanguage();
        ApplyQuickLanguage();
        ApplyCommunicatorLanguage();
        UpdateRouteDisplay();
    }
    /// <summary>Show the single configured HASHI instance, or an explicit
    /// unbound state. HASHI owns the Agent destination.</summary>
    private void ApplyQuickLanguage()
    {
        if (_quickSettings == null) return;
        _quickSettings.ToolTip = Loc.T("quick.title");
        _hideCompanion.ToolTip = Loc.T(_companionVisible ? "quick.hide" : "quick.show");
        System.Windows.Automation.AutomationProperties.SetName(_quickSettings, Loc.T("quick.title"));
        System.Windows.Automation.AutomationProperties.SetName(_hideCompanion, (string)_hideCompanion.ToolTip);
    }
    private bool _companionVisible = true;
    public void SetCompanionVisible(bool visible)
    {
        _companionVisible = visible;
        var icon = CommunicatorIcons.Create(visible ? "eye" : "eye-off", 19);
        icon.Stroke = visible ? FloatingControlStyles.Brush(0xCB, 0xD5, 0xE1) : FloatingControlStyles.InkMuted;
        _hideCompanion.Content = icon;
        ApplyQuickLanguage();
    }
    public void SetConnectionState(string agent, bool connected)
    {
        _agentText.Text = agent.Length > 0 ? agent : Loc.T("quick.agent.none");
        _agentText.ToolTip = _agentText.Text;
        if (!connected) CancelPttGesture();
        _connectionDot.Fill = connected
            ? FloatingControlStyles.Brush(0x22, 0xC5, 0x5E)
            : FloatingControlStyles.Brush(0x64, 0x74, 0x8B);
        _connectionDot.Stroke = connected
            ? FloatingControlStyles.Brush(0x14, 0x53, 0x2D)
            : FloatingControlStyles.Brush(0x33, 0x41, 0x55);
        _connectionDot.ToolTip = Loc.T(connected ? "quick.connected" : "quick.disconnected");
    }
    public void SetRouteLabel(string? label)
    {
        _routeLabel = (label ?? "").Trim();
        UpdateRouteDisplay();
    }

    /// <summary>Show readable feedback beside the fixed-size communicator.</summary>
    public void ShowStatus(string text, bool autoRestore = true)
    {
        if (_inCall || string.IsNullOrWhiteSpace(text)) return;
        _statusBox.Text = text.Trim();
        _statusBox.Visibility = Visibility.Visible;
        _statusAutoRestore = autoRestore;
        _statusTimer.Stop();
        RefreshSidePanel();
        if (autoRestore) _statusTimer.Start();
    }

    private void UpdateRouteDisplay()
    {
        if (_inCall) return;
        _nameText.Text = _routeLabel.Length > 0 ? _routeLabel : Loc.T("device.unbound");
    }

}
