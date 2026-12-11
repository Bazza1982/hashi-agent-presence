using System.Windows.Threading;
using Hashiko.Api;

namespace Hashiko.Presence;

public partial class CompanionCore : IWorkbenchBridgeHost
{
    public WorkbenchBridge DesktopBridge { get; } = new();
    private int _desktopPendingCommands;
    private string _desktopQueuedRequest = "";
    private bool _desktopRequestPending => _desktopPendingCommands > 0;
    private bool _desktopDialUncertain, _desktopDisposed;
    private readonly DesktopMediaView _desktopView = new();
    private DesktopMedia? _desktopCall => _desktopView.Call;
    private void StartDesktopBridge()
    {
        _desktopPresentation = new(StartDesktopCallVisual, StopDesktopCallVisual);
        DesktopBridge.Changed += DesktopBridgeChanged;
        _device.DesktopActionRequested += action => _ = RequestDesktopAsync(action);
        _device.CancelDesktopLaunchRequested += () => DesktopBridge.CancelUnclaimed(_desktopQueuedRequest);
    }
    private void DesktopBridgeChanged()
    {
        if (!_desktopDisposed && !_dispatcher.HasShutdownStarted)
            _dispatcher.BeginInvoke(RefreshDesktopCapabilities, DispatcherPriority.Normal);
    }
    private void RefreshDesktopCapabilities()
    {
        if (_desktopDisposed) return;
        var binding = CurrentHashiBinding();
        _device.SetDesktopAvailable(binding.IsConfigured && !DesktopBridge.Ambiguous(binding.InstanceId) && (DesktopBridge.Available(binding.InstanceId)
            || WorkbenchLauncher.IsConfigured(_s.WorkbenchLauncher)));
        var occupied = _desktopView.CaptureBusy;
        var previousCall = _desktopCall;
        var snapshots = DesktopBridge.MediaSnapshots();
        _desktopView.Update(snapshots, DesktopBridge.UniqueBridge);
        if (_desktopCall == null && snapshots.FirstOrDefault(x => x.Media.Active &&
            string.Equals(x.Media.InstanceId, binding.InstanceId, StringComparison.OrdinalIgnoreCase)) is { } candidate)
            _ = ReadDesktopMediaTargetAsync(candidate.Media);
        SyncDesktopCallPresentation();
        RefreshCaptionProducer();
        if (!occupied && _desktopView.CaptureBusy) _window.Engine.StopSpeak();
        if (_desktopCall != null || (previousCall != null && _desktopCall == null)) _desktopDialUncertain = false;
        _device.SetExternalMediaBusy(_desktopView.CaptureBusy);
        // Losing a bridge is not proof that the media owner released a call.
        _device.SetDesktopMedia(_desktopCall, _desktopCall != null && DesktopBridge.Available(_desktopCall.InstanceId));
        _device.SetDesktopPending(_desktopRequestPending || _desktopDialUncertain);
        _device.SetDesktopCanCancel(DesktopBridge.CanCancelUnclaimed(_desktopQueuedRequest));
        _quickWindow?.SetCallContext(_desktopCall, QuickRouteBusy);
    }
    private async Task RequestDesktopAsync(string action)
    {
        if (_desktopDisposed || (_desktopRequestPending && action is not ("hangup" or "toggle_mute" or "stop_speech" or "toggle_camera" or "open_workbench"))) return;
        if (action is "start_phone" or "start_call" && QuickRouteBusy) return;
        var isDial = action is "start_phone" or "start_call";
        var isControl = action is "hangup" or "toggle_mute" or "stop_speech" or "toggle_camera";
        _desktopPendingCommands++;
        _device.SetDesktopPending(true);
        var binding = CurrentHashiBinding();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var stage = "target"; var requestId = "";
        var launchLocal = false;
        Logger.Info($"device desktop begin: action={action} instance={binding.InstanceId}");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            DesktopTarget target;
            var callId = "";
            if (isControl)
            {
                if (_desktopCall is not { Active: true } call || _desktopView.CallTarget == null) return;
                if (action == "toggle_camera" && call.Transport != "call") return;
                target = _desktopView.CallTarget; callId = call.CallId;
            }
            else if (action == "open_workbench")
            {
                // F29: opening the desktop surface is a local action. A verified HASHI
                // target is optional: while HASHI is unreachable the app still opens and
                // navigates to the conversation this instance last used, without ever
                // claiming that navigation was remotely verified.
                var (opened, verified) = await OpenTargetAsync(binding, deadline.Token);
                if (CurrentHashiBinding() != binding) throw new InvalidOperationException("desktop_target_changed");
                if (opened == null)
                {
                    stage = "launch"; WorkbenchLauncher.Start(_s.WorkbenchLauncher);
                    Logger.Info($"device desktop open local only: instance={binding.InstanceId}");
                    return;
                }
                target = opened; _desktopView.NavigationTarget = opened; launchLocal = !verified;
            }
            else
            {
                target = await _quickClient.ReadDesktopAsync(binding, deadline.Token);
                if (CurrentHashiBinding() != binding) throw new InvalidOperationException("desktop_target_changed");
                _desktopView.NavigationTarget = target;
            }
            if (!isControl && DesktopBridge.Ambiguous(binding.InstanceId)) throw new InvalidOperationException("desktop_bridge_ambiguous");
            var launched = false;
            // A locally opened surface is foregrounded through the same launcher; it is
            // skipped when no launcher is configured so an already running Workbench is
            // still reached through its registered bridge.
            if ((launchLocal || !DesktopBridge.Available(binding.InstanceId))
                && action is "open_workbench" or "start_phone" or "start_call"
                && (!launchLocal || WorkbenchLauncher.IsConfigured(_s.WorkbenchLauncher)))
            {
                stage = "launch"; WorkbenchLauncher.Start(_s.WorkbenchLauncher); launched = true;
            }
            var intent = new DesktopIntent("hap-desktop-" + Guid.NewGuid().ToString("N"), action,
                target, DateTimeOffset.UtcNow.AddSeconds(29), callId);
            requestId = intent.RequestId; stage = "delivery";
            Logger.Info($"device desktop dispatch: request={requestId} action={action} instance={binding.InstanceId} cold={launched}");
            if (isDial) { _desktopDialUncertain = true; _desktopView.DialTarget = target; _desktopQueuedRequest = intent.RequestId; }
            var delivery = DesktopBridge.RequestAsync(intent, deadline.Token, launched, isControl ? _desktopView.ControlBridgeId : "");
            RefreshDesktopCapabilities();
            var receipt = await delivery;
            if (_desktopDisposed || CurrentHashiBinding() != binding) return;
            if (receipt.Result == "failed")
            {
                if (isDial && receipt.ErrorCode != "desktop_outcome_unknown")
                { _desktopDialUncertain = false; _desktopView.DialTarget = null; }
                Logger.Warn($"device desktop receipt: request={requestId} action={action} instance={binding.InstanceId} result=failed dispatched={receipt.BridgeId.Length > 0} code={DesktopActionFeedback.SafeCode(receipt.ErrorCode)} elapsed_ms={elapsed.ElapsedMilliseconds}");
                _device.ShowStatus(DesktopActionFeedback.Message(receipt.ErrorCode, receipt.BridgeId.Length > 0), autoRestore: false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (isDial && (ex is ArgumentException || (ex is InvalidOperationException && ex.Message.StartsWith("desktop_bridge_"))))
            { _desktopDialUncertain = false; _desktopView.DialTarget = null; }
            var code = ex is HashiControlException hc ? hc.Code
                : ex is HashiIngressException hi ? hi.Code
                : ex is OperationCanceledException
                    ? (_desktopDialUncertain ? "desktop_outcome_unknown" : "desktop_context_timeout")
                    : DesktopActionFeedback.SafeCode(ex.Message);
            Logger.Warn($"device desktop exception: request={requestId} action={action} instance={binding.InstanceId} stage={stage} type={ex.GetType().Name} code={code} elapsed_ms={elapsed.ElapsedMilliseconds}");
            if (!_desktopDisposed) _device.ShowStatus(DesktopActionFeedback.Message(code), autoRestore: false);
        }
        finally
        {
            if (isDial) _desktopQueuedRequest = "";
            _desktopPendingCommands--;
            if (!_desktopDisposed) { RefreshDesktopCapabilities(); RenderQuickControls(); }
        }
    }
    /// <summary>F29: verified only when HASHI answered; the cached target is a local resume hint.</summary>
    private async Task<(DesktopTarget? Target, bool Verified)> OpenTargetAsync(HashiInstanceBindingSnapshot binding, CancellationToken ct)
    {
        using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quick.CancelAfter(TimeSpan.FromSeconds(5));
        try { return (await _quickClient.ReadDesktopAsync(binding, quick.Token), true); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var cached = WorkbenchBridge.ReusableOpenTarget(_desktopView.NavigationTarget, binding.InstanceId);
            Logger.Info($"device desktop open without live target: instance={binding.InstanceId} cached={cached != null} code={DesktopActionFeedback.SafeCode(ex.Message)}");
            return (cached, false);
        }
    }
    private void ChooseWorkbenchLauncher()
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        { Title = Loc.T("device.choose_workbench"), Filter = "Workbench|*.exe;*.lnk", CheckFileExists = true };
        if (picker.ShowDialog() != true || !WorkbenchLauncher.IsConfigured(picker.FileName)) return;
        _s.WorkbenchLauncher = picker.FileName;
        SaveSettings(); RefreshDesktopCapabilities();
    }
    private void DisposeDesktopBridge()
    {
        _desktopDisposed = true;
        _desktopPresentation?.Clear(forced: true);
        AbortDesktopVideoVisual();
        DesktopBridge.Changed -= DesktopBridgeChanged;
        DesktopBridge.Dispose();
    }
}
