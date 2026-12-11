using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Hashiko.Presence;

public partial class InteractionDevice
{
    private DesktopMedia? _desktopMedia;
    private bool _desktopTelemetryLive;
    private readonly Stopwatch _desktopElapsed = new();
    private readonly DispatcherTimer _desktopClock = new() { Interval = TimeSpan.FromSeconds(1) };

    private bool _desktopCancellable;
    public event Action? CancelDesktopLaunchRequested;
    public void SetDesktopCanCancel(bool cancellable)
    { _desktopCancellable = cancellable; UpdateCallFooter(); }
    private void UpdateCallFooter()
    {
        var show = _inCall || _desktopCancellable;
        _hangupButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _callFooter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _footer.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        var label = Loc.T(_inCall ? "device.hangup" : "device.cancel_connection");
        _hangupButton.ToolTip = label; AutomationProperties.SetName(_hangupButton, label);
    }
    private void StartDesktopDisplay()
    {
        _desktopClock.Tick += (_, _) => UpdatePttVisual();
        Closed += (_, _) => _desktopClock.Stop();
    }

    /// <summary>Only the existing media owner's receipts may start a connected clock.</summary>
    public void SetDesktopMedia(DesktopMedia? media, bool telemetryLive = true)
    {
        media = media?.Active == true ? media : null;
        if (_desktopMedia?.CallId != media?.CallId)
        {
            _desktopElapsed.Reset();
            _desktopClock.Stop();
        }
        _desktopMedia = media;
        _desktopTelemetryLive = telemetryLive;
        if (_desktopMedia != null && telemetryLive && !_desktopElapsed.IsRunning &&
            _desktopMedia.Phase is "active" or "listening" or "speaking")
        {
            _desktopElapsed.Start();
            _desktopClock.Start();
        }
        SetDesktopInCall(_desktopMedia != null);
        UpdateInputActionAvailability();
        UpdatePttVisual();
    }

    private string DesktopCallLabel()
    {
        if (_desktopMedia == null) return Loc.T("device.call_media_busy");
        var type = Loc.T(_desktopMedia.Transport == "phone" ? "device.phone" : "device.video");
        var key = !_desktopTelemetryLive ? "device.call_unknown" :
            _desktopMedia.Phase == "ending" ? "device.call_ending" :
            _desktopMedia.Phase is "paused" or "recovering" ? "device.call_paused" :
            _desktopMedia.Muted ? "device.call_muted" :
            _desktopElapsed.IsRunning ? "device.call_connected" : "device.call_connecting";
        var elapsed = _desktopElapsed.Elapsed;
        var time = _desktopElapsed.IsRunning ? $" {(long)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}" : "";
        return type + "\n" + Loc.T(key) + time;
    }

    private void UpdateInputActionAvailability()
    {
        var desktop = _desktopMedia?.Active == true;
        _inputActions.IsEnabled = (!_inCall || desktop) && !_desktopPending;
        _typeButton.Visibility = desktop ? Visibility.Collapsed : Visibility.Visible;
        _typeButton.IsEnabled = !_inCall && !_desktopPending;
        _muteButton.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;
        _muteButton.IsEnabled = desktop && _desktopTelemetryLive && !_desktopPending &&
            _desktopMedia?.Phase != "ending";
        var text = Loc.T(_desktopMedia?.Muted == true ? "device.unmute" : "device.mute");
        _muteButton.Content = text;
        AutomationProperties.SetName(_muteButton, text);
    }
}
