using Microsoft.Win32;
namespace Hashiko.Presence;
public partial class CompanionCore
{
    private void SuspendNativeInput()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_captionDisposed) return;
            _device.CancelPttGesture();
            if (_pttRecorder.IsRecording) OnPttCancelled();
            _window.Engine.StopSpeak();
            // Unlock does not replay audio, resume capture or submit a discarded recording.
        });
    }
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
    {
        if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect
            or SessionSwitchReason.ConsoleDisconnect) SuspendNativeInput();
    }
    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Suspend) SuspendNativeInput();
    }
}
