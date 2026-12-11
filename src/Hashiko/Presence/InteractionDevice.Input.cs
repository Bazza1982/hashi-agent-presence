using Microsoft.Win32;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Hashiko.Presence;

public partial class InteractionDevice
{
    private readonly HoldGesture _hold = new();
    private TouchDevice? _holdTouch;
    private StylusDevice? _holdPen;
    private int _holdTimestamp;
    private (string Kind, int Id)? _gripPointer;
    private bool _textPending;
    private string _textInteraction = "", _textSnapshot = "";
    private readonly System.Collections.Generic.HashSet<string> _acceptedUnclearedInteractions = new();
    public Func<string, string, Task<bool>>? TextSender { get; set; }
    public event Action? PttCancelled;

    private void WireHold(FrameworkElement surface)
    {
        Stylus.SetIsPressAndHoldEnabled(surface, false);
        surface.MouseEnter += (_, _) => { _pttHovered = true; UpdatePttVisual(); };
        surface.MouseLeave += (_, _) => { _pttHovered = false; UpdatePttVisual(); };
        surface.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.StylusDevice != null) return; // WPF promotion is not a second gesture.
            BeginHold("mouse", 0, e.Timestamp, () => surface.CaptureMouse());
        };
        surface.PreviewMouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (e.StylusDevice == null) CommitHold("mouse", 0, e.Timestamp);
        };
        surface.LostMouseCapture += (_, _) => { if (_hold.Owns("mouse", 0)) CancelPttGesture(); };
        surface.PreviewTouchDown += (_, e) =>
        {
            e.Handled = true;
            BeginHold("touch", e.TouchDevice.Id, e.Timestamp, () =>
            {
                if (!surface.CaptureTouch(e.TouchDevice)) return false;
                _holdTouch = e.TouchDevice; return true;
            });
        };
        surface.PreviewTouchUp += (_, e) =>
        { e.Handled = true; if (ReferenceEquals(_holdTouch, e.TouchDevice)) CommitHold("touch", e.TouchDevice.Id, e.Timestamp); };
        surface.LostTouchCapture += (_, e) =>
        { if (ReferenceEquals(_holdTouch, e.TouchDevice)) CancelPttGesture(); };
        surface.PreviewStylusDown += (_, e) =>
        {
            if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Touch) return;
            e.Handled = true;
            BeginHold("pen", e.StylusDevice.Id, e.Timestamp, () =>
            {
                if (!surface.CaptureStylus()) return false;
                _holdPen = e.StylusDevice; return true;
            });
        };
        surface.PreviewStylusUp += (_, e) =>
        {
            if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Touch) return;
            e.Handled = true;
            if (ReferenceEquals(_holdPen, e.StylusDevice)) CommitHold("pen", e.StylusDevice.Id, e.Timestamp);
        };
        surface.LostStylusCapture += (_, _) => { if (_holdPen != null) CancelPttGesture(); };
        surface.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Space || e.IsRepeat) return;
            e.Handled = true; BeginHold("keyboard", 0, e.Timestamp, () => true);
        };
        surface.PreviewKeyUp += (_, e) =>
        { if (e.Key == Key.Space) { e.Handled = true; CommitHold("keyboard", 0, e.Timestamp); } };
        surface.LostKeyboardFocus += (_, _) => { if (_hold.Owns("keyboard", 0)) CancelPttGesture(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            CancelPttGesture();
            if (_textPanel.Visibility == Visibility.Visible && !_textPending) ToggleTextPanel();
            e.Handled = true;
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelPttGesture(); };
        SystemEvents.PowerModeChanged += OnHoldPowerChanged;
        SystemEvents.SessionSwitch += OnHoldSessionChanged;
        Closed += (_, _) =>
        {
            SystemEvents.PowerModeChanged -= OnHoldPowerChanged;
            SystemEvents.SessionSwitch -= OnHoldSessionChanged;
            CancelPttGesture(); _statusTimer.Stop(); _reassertTimer.Stop();
        };
    }

    private bool BeginHold(string kind, int id, int timestamp, Func<bool> acquire)
    {
        if (_inCall || _externalMediaBusy || _desktopPending || _textPending || !_hold.Begin(kind, id, acquire)) return false;
        _holdTimestamp = timestamp; _pttHeld = true;
        UpdatePttVisual();
        PttStarted?.Invoke(); // Real capture begins only after pointer ownership succeeds.
        return true;
    }
    private void CommitHold(string kind, int id, int timestamp)
    {
        if (unchecked(timestamp - _holdTimestamp) < 0 || !_hold.Commit(kind, id)) return;
        _pttHeld = false; ReleaseHoldPointer(); UpdatePttVisual();
        PttStopped?.Invoke();
    }
    public void CancelPttGesture()
    {
        if (!_hold.Cancel()) return;
        _pttHeld = false; ReleaseHoldPointer(); UpdatePttVisual();
        PttCancelled?.Invoke();
    }
    private void ReleaseHoldPointer()
    {
        var touch = _holdTouch; var pen = _holdPen;
        _holdTouch = null; _holdPen = null;
        if (touch != null) _pttSurface.ReleaseTouchCapture(touch);
        if (pen != null) _pttSurface.ReleaseStylusCapture();
        if (_pttSurface.IsMouseCaptured) _pttSurface.ReleaseMouseCapture();
    }
    private void OnHoldPowerChanged(object sender, PowerModeChangedEventArgs e)
    { if (e.Mode == PowerModes.Suspend && !Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(CancelPttGesture); }
    private void OnHoldSessionChanged(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(CancelPttGesture);
    }

    private void WireGrip(FrameworkElement grip)
    {
        Stylus.SetIsPressAndHoldEnabled(grip, false);
        Point At(System.Windows.Point p)
        { var screen = grip.PointToScreen(p); return new Point((int)Math.Round(screen.X), (int)Math.Round(screen.Y)); }
        bool Begin(string kind, int id, Point p, Func<bool> capture)
        {
            if (_gripPointer != null || !capture()) return false;
            _gripPointer = (kind, id); _dragging = true; _dragMoved = false; _dragStartCursor = p;
            var r = Native.GetWindowRect(WindowHwnd);
            _dragStartRect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            return true;
        }
        void Move(string kind, int id, Point p)
        {
            if (_gripPointer != (kind, id)) return;
            var dx = p.X - _dragStartCursor.X; var dy = p.Y - _dragStartCursor.Y;
            if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < 2) return;
            _dragMoved = true;
            PlacePhysical(new Rectangle(_dragStartRect.X + dx, _dragStartRect.Y + dy,
                _dragStartRect.Width, _dragStartRect.Height), log: false);
        }
        void End(string kind, int id)
        {
            if (_gripPointer != (kind, id)) return;
            _gripPointer = null; _dragging = false;
            if (_dragMoved) SavePhysicalPosition();
        }
        grip.PreviewMouseLeftButtonDown += (_, e) =>
        { e.Handled = true; if (e.StylusDevice == null) Begin("mouse", 0, At(e.GetPosition(grip)), () => grip.CaptureMouse()); };
        grip.MouseMove += (_, e) => { if (e.StylusDevice == null) Move("mouse", 0, At(e.GetPosition(grip))); };
        grip.PreviewMouseLeftButtonUp += (_, e) =>
        { if (e.StylusDevice != null) return; End("mouse", 0); grip.ReleaseMouseCapture(); e.Handled = true; };
        grip.LostMouseCapture += (_, _) => End("mouse", 0);
        grip.PreviewTouchDown += (_, e) =>
        { e.Handled = true; Begin("touch", e.TouchDevice.Id, At(e.GetTouchPoint(grip).Position), () => grip.CaptureTouch(e.TouchDevice)); };
        grip.TouchMove += (_, e) => { e.Handled = true; Move("touch", e.TouchDevice.Id, At(e.GetTouchPoint(grip).Position)); };
        grip.PreviewTouchUp += (_, e) =>
        { e.Handled = true; End("touch", e.TouchDevice.Id); grip.ReleaseTouchCapture(e.TouchDevice); };
        grip.LostTouchCapture += (_, e) => End("touch", e.TouchDevice.Id);
        grip.PreviewStylusDown += (_, e) =>
        {
            if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Touch) return;
            e.Handled = true;
            Begin("pen", e.StylusDevice.Id, At(e.GetPosition(grip)), () => grip.CaptureStylus());
        };
        grip.StylusMove += (_, e) =>
        {
            if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Touch) return;
            e.Handled = true; Move("pen", e.StylusDevice.Id, At(e.GetPosition(grip)));
        };
        grip.PreviewStylusUp += (_, e) =>
        {
            if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Touch) return;
            e.Handled = true; End("pen", e.StylusDevice.Id); grip.ReleaseStylusCapture();
        };
        grip.LostStylusCapture += (_, e) => End("pen", e.StylusDevice.Id);
    }

    private bool HasPreviousSubmission(string text) =>
        _textInteraction.Length > 0 && _textSnapshot == text;

    private bool IsAlreadyAcceptedText(string text) =>
        HasPreviousSubmission(text) && _acceptedUnclearedInteractions.Contains(_textInteraction);

    private void UpdateTextSendAvailability()
    {
        var text = _textBox.Text.Trim();
        _sendButton.IsEnabled = !_textPending && !IsAlreadyAcceptedText(text);
        _sendButton.Content = Loc.T(HasPreviousSubmission(text)
            ? "device.voice_confirmation.retry_send" : "device.send");
    }

    private async void SubmitText()
    {
        var text = _textBox.Text.Trim();
        var sender = TextSender;
        if (_textPending || text.Length == 0 || sender == null || _inCall) return;
        if (IsAlreadyAcceptedText(text))
        {
            ShowStatus(Loc.T("device.voice_confirmation.cleanup_failed"), autoRestore: false);
            return;
        }
        if (_textSnapshot != text)
        { _textInteraction = Guid.NewGuid().ToString("N"); _textSnapshot = text; }
        if (!SaveVoiceDraft()) return;
        _textPending = true; _textBox.IsReadOnly = true; _sendButton.IsEnabled = false;
        _discardDraftButton.IsEnabled = false; _savedDraftsButton.IsEnabled = false;
        var accepted = false;
        try
        {
            if (!await sender(text, _textInteraction)) return;
            accepted = true;
            var acceptedInteraction = _textInteraction;
            _acceptedUnclearedInteractions.Add(acceptedInteraction);
            var cleared = SaveVoiceDraft("", "", "");

            _voiceDraftScope = null;
            _ordinaryDraftScope = null;
            _discardDraftButton.Visibility = Visibility.Collapsed;
            _suppressDraftSave = true;
            try { _textBox.Clear(); }
            finally { _suppressDraftSave = false; }
            _textInteraction = ""; _textSnapshot = "";
            if (cleared) _acceptedUnclearedInteractions.Remove(acceptedInteraction);
            if (_textPanel.Visibility == Visibility.Visible) ToggleTextPanel();
            if (!cleared) ShowStatus(Loc.T("device.voice_confirmation.cleanup_failed"), autoRestore: false);
        }
        catch
        {
            ShowStatus(Loc.T(accepted ? "device.voice_confirmation.sent_local_issue" : "device.send_failed"),
                autoRestore: false);
        }
        finally
        { _textPending = false; _textBox.IsReadOnly = false; UpdateTextSendAvailability(); _discardDraftButton.IsEnabled = true; _savedDraftsButton.IsEnabled = true; }
    }
}
