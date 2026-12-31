using Microsoft.Win32;
namespace Hashiko.Presence;

public static class DisplayPowerPolicy
{
    public const int ConsoleDisplayOff = 0;
    public const int ConsoleDisplayOn = 1;
    public const int ConsoleDisplayDimmed = 2;

    public static bool IsDisplayOff(int consoleDisplayState) => consoleDisplayState == ConsoleDisplayOff;

    public static bool ShouldPresent(bool companionVisible, bool displayOff, bool paused) =>
        companionVisible && !displayOff && !paused;
}

public partial class CompanionCore
{
    private bool _displayOff;

    private bool EffectivePresentationVisible =>
        DisplayPowerPolicy.ShouldPresent(_companionVisible, _displayOff, _paused);

    private void ReconcilePresentationVisibility()
    {
        if (_captionDisposed) return;
        _window.Engine.SetPresentationVisible(EffectivePresentationVisible);
    }

    private void OnDisplayPowerStateChanged(bool displayOn)
    {
        var nextOff = !displayOn;
        if (_displayOff == nextOff) return;
        _displayOff = nextOff;
        Logger.Info($"display power: {(displayOn ? "on" : "off")} (companionVisible={_companionVisible}, paused={_paused})");
        ReconcilePresentationVisibility();
    }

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
