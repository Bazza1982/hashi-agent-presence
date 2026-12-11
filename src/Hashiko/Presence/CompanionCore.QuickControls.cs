using System.Windows;
using System.Windows.Threading;
using Hashiko.Api;

namespace Hashiko.Presence;

public partial class CompanionCore
{
    private readonly HashiControlClient _quickClient = new();
    private readonly HashiInstanceDiscovery _hashiDiscovery = new();
    private QuickControlWindow? _quickWindow;
    private HashiQuickSnapshot? _quickSnapshot;
    private IReadOnlyList<DiscoveredHashiInstance> _discoveredInstances = [];
    private CancellationTokenSource? _quickRead, _quickScan;
    private bool _quickChanging, _quickScanning, _quickDisposed, _quickInstanceCommit, _hashiReachable;
    private int _quickGeneration, _quickIngressPending;
    private int EffectiveApiPort => _apiPortOverride > 0 ? _apiPortOverride : _s.ApiPort;
    private DateTime _lastAutoScanUtc = DateTime.MinValue;
    private string _quickNotice = "", _quickReadNotice = "";
    private bool _quickError;
    private bool _companionVisible = true;
    public bool CompanionVisible => _companionVisible;
    private bool QuickRouteBusy => _pttRecorder.IsRecording || _quickIngressPending > 0 || _desktopRequestPending || _desktopDialUncertain || _desktopView.CaptureBusy || _desktopCall?.Active == true;

    private void ApplyDeviceLayout() =>
        _device.SetLayoutPreferences(_s.DeviceDensity == "touch" ? "touch" : "compact",
            double.IsFinite(_s.DeviceTextScale) ? Math.Clamp(_s.DeviceTextScale, 1, 2) : 1, _s.DeviceSizePercent);

    private void StartQuickControls()
    {
        _s.DeviceVisible = true;
        ApplyDeviceLayout();
        _device.QuickControlsRequested += ToggleQuickControls;
        _device.CompanionVisibilityRequested += () => SetCompanionVisible(!_companionVisible);
        _device.SetCompanionVisible(_companionVisible);
        // Start health read and local auto-discovery immediately in parallel at boot.
        _ = RefreshQuickControlsAsync();
        _ = ScanHashiInstancesAsync(autoConnectIfUnreachable: true, explicitScan: false);
    }
    private void ToggleQuickControls()
    {

        if (_quickWindow != null) { _quickWindow.Close(); return; }
        var foreground = _device.PassiveForeground;
        var panel = new QuickControlWindow(_device);
        _quickWindow = panel;
        panel.RefreshRequested += () => { _quickNotice = ""; _quickError = false; _ = RefreshQuickControlsAsync(); };
        panel.ScanRequested += () => { _quickNotice = ""; _quickError = false; _ = ScanHashiInstancesAsync(autoConnectIfUnreachable: true, explicitScan: true); };
        panel.VisibilityRequested += () => SetCompanionVisible(!_companionVisible);
        panel.CaptionToggleRequested += () => SetCaptionPreferences(!_s.CaptionsEnabled, null, null);
        panel.DesktopActionRequested += action => _ = RequestDesktopAsync(action);
        panel.MoreMenuRequested += () =>
        {
            panel.Close(); var rect = _device.PhysicalBounds;
            ShowDeviceMenuAt(new System.Drawing.Point(rect.Right, rect.Top));
        };
        panel.AppearanceRequested += (density, scale) =>
        {
            _s.DeviceDensity = density; _s.DeviceTextScale = scale; SaveSettings();
            ApplyDeviceLayout(); panel.PlaceBeside();
        };
        panel.SetAppearance(_s.DeviceDensity, _s.DeviceTextScale);
        panel.QuitRequested += () => Application.Current.Shutdown();
        panel.InstanceRequested += choice => _ = SwitchQuickInstanceAsync(choice);
        panel.SettingRequested += (setting, choice) => _ = ApplyQuickSettingAsync(setting, choice);
        panel.Closed += (_, _) => { if (ReferenceEquals(_quickWindow, panel)) _quickWindow = null; };
        RenderQuickControls();
        panel.Show(); panel.PlaceBeside();

        if (foreground != IntPtr.Zero && foreground != _device.WindowHwnd && Native.IsWindow(foreground))
            Native.SetForegroundWindow(foreground);
        _ = RefreshQuickControlsAsync();
        _ = ScanHashiInstancesAsync(autoConnectIfUnreachable: !CurrentHashiBinding().IsConfigured || (!_hashiReachable && _quickSnapshot == null), explicitScan: false);
    }
    private void RenderQuickControls()
    {
        RefreshDesktopCapabilities();
        var readFailed = _quickReadNotice.Length > 0;
        var notice = readFailed ? _quickReadNotice : _quickNotice;
        if (notice.Length == 0 && _quickScanning)
            notice = Loc.T("hashi.dialog.scanning");
        _quickWindow?.SetDiscoveredInstances(_discoveredInstances, _hashiReachable);
        _quickWindow?.Render(_quickSnapshot, CurrentHashiBinding(), _companionVisible,
            _quickChanging || _quickRead != null, QuickRouteBusy,
            notice, readFailed || _quickError,
            instanceSwitching: _quickChanging);
    }
    private async Task RefreshQuickControlsAsync()
    {
        if (_quickDisposed || _quickChanging || _quickRead != null || _quickWindow?.IsPicking == true) return;
        var binding = CurrentHashiBinding();
        if (!binding.IsConfigured)
        {
            _quickSnapshot = null; _hashiReachable = false; _quickReadNotice = "";
            _device.SetConnectionState("", false); RenderQuickControls();
            if ((DateTime.UtcNow - _lastAutoScanUtc).TotalSeconds >= 30)
                _ = ScanHashiInstancesAsync(autoConnectIfUnreachable: true, explicitScan: false);
            return;
        }
        var generation = _quickGeneration;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _quickRead = cancel; RenderQuickControls();
        try
        {
            var snapshot = await _quickClient.ReadAsync(binding, cancel.Token);
            if (generation != _quickGeneration || _quickDisposed) return;
            _quickSnapshot = snapshot;
            _hashiReachable = true;
            // A successful fresh read retires only the read failure. A failed
            // setting write remains visible until explicitly acknowledged.
            _quickReadNotice = "";
            UpdateDeviceConnectionDisplay(snapshot);
        }
        catch (Exception ex)
        {
            if (generation != _quickGeneration || _quickDisposed || _quickChanging) return;
            _quickSnapshot = null;
            var unavailable = IsUnavailableFailure(ex);
            _hashiReachable = !unavailable;
            _device.SetConnectionState(unavailable ? "" : Loc.T("hashi.status.connected"), !unavailable);
            _quickReadNotice = QuickFailure(ex);
            if (unavailable && (DateTime.UtcNow - _lastAutoScanUtc).TotalSeconds >= 30)
                _ = ScanHashiInstancesAsync(autoConnectIfUnreachable: true, explicitScan: false);
        }
        finally
        {
            if (ReferenceEquals(_quickRead, cancel)) _quickRead = null;
            if (!_quickDisposed) RenderQuickControls();
        }
    }
    private void UpdateDeviceConnectionDisplay(HashiQuickSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.AgentId))
            _device.SetConnectionState(Loc.T("quick.agent.none"), true);
        else if (!snapshot.Online)
            _device.SetConnectionState(snapshot.AgentName + " · " + Loc.T("hashi.status.agent_offline"), true);
        else
            _device.SetConnectionState(snapshot.AgentName, true);
    }
    private static bool IsUnavailableFailure(Exception ex) => ex switch
    {
        HashiIngressException hi => hi.Code is "hashi_unavailable" or "hashi_binding_required" or "hashi_instance_mismatch",
        HashiControlException hc => hc.Code is "hashi_unavailable" or "hashi_instance_mismatch",
        _ => false
    };
    private async Task ScanHashiInstancesAsync(bool autoConnectIfUnreachable, bool explicitScan)
    {
        if (_quickDisposed || _quickScanning) return;
        if (!explicitScan && (DateTime.UtcNow - _lastAutoScanUtc).TotalSeconds < 30 && _discoveredInstances.Count > 0)
            return;
        _quickScanning = true;
        _lastAutoScanUtc = DateTime.UtcNow;
        var scanGeneration = _quickGeneration;
        var initialBinding = CurrentHashiBinding();
        if (explicitScan) { _quickNotice = ""; _quickError = false; }
        RenderQuickControls();
        _quickScan?.Cancel();
        _quickScan?.Dispose();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        _quickScan = cancel;
        try
        {
            var found = await _hashiDiscovery.ScanAsync(initialBinding.BaseUrl, EffectiveApiPort, cancel.Token);
            if (_quickDisposed) return;
            _discoveredInstances = found;
            if (found.Count == 0 && explicitScan)
            {
                _quickNotice = Loc.T("hashi.scan.none");
                _quickError = false;
            }
            // User's manual selection while a scan is in flight always wins.
            if (autoConnectIfUnreachable && !QuickRouteBusy && !_quickChanging &&
                scanGeneration == _quickGeneration && CurrentHashiBinding() == initialBinding)
            {
                var target = HashiInstanceDiscovery.SelectAutoConnectTarget(found, initialBinding);
                if (target != null)
                {
                    _quickInstanceCommit = true;
                    try { SetHashiInstanceBinding(target.InstanceId, target.BaseUrl); }
                    finally { _quickInstanceCommit = false; }
                    if (explicitScan)
                    {
                        _quickNotice = Loc.T("hashi.scan.connected", target.InstanceId);
                        _quickError = false;
                    }
                    return;
                }
            }
            if (explicitScan && found.Count > 0)
            {
                _quickNotice = Loc.T("hashi.scan.found", found.Count);
                _quickError = false;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn($"hashi scan failed: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_quickScan, cancel)) _quickScan = null;
            _quickScanning = false;
            if (!_quickDisposed) RenderQuickControls();
        }
    }
    private async Task SwitchQuickInstanceAsync(QuickChoice choice)
    {
        if (_quickChanging || QuickRouteBusy) { RenderQuickControls(); return; }
        _quickRead?.Cancel();
        _quickGeneration++;
        _quickChanging = true; _quickNotice = ""; _quickError = false; RenderQuickControls();
        try
        {
            var binding = HashiInstanceBindingSnapshot.Create(choice.Value, choice.BaseUrl);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await _quickClient.VerifyAsync(binding, cancel.Token);
            _quickInstanceCommit = true;
            try { SetHashiInstanceBinding(binding.InstanceId, binding.BaseUrl); }
            finally { _quickInstanceCommit = false; }
        }
        catch (Exception ex) { _quickNotice = QuickFailure(ex); _quickError = true; }
        finally { _quickChanging = false; await RefreshQuickControlsAsync(); RenderQuickControls(); }
    }
    private async Task ApplyQuickSettingAsync(string setting, QuickChoice choice)
    {
        if (_quickChanging || _quickSnapshot == null || (setting == "agent" && QuickRouteBusy))
        { RenderQuickControls(); return; }
        _quickRead?.Cancel();
        var generation = _quickGeneration;
        var binding = CurrentHashiBinding();
        var snapshot = _quickSnapshot;
        _quickChanging = true; _quickNotice = ""; _quickError = false; RenderQuickControls();
        try
        {
            // No retry: an interrupted write may already have committed in HASHI.
            var next = await _quickClient.ApplyAsync(binding, snapshot, setting,
                setting == "backend" ? choice.Engine : choice.Value, choice.Provider);
            if (_quickDisposed || generation != _quickGeneration) return;
            _quickSnapshot = next; _hashiReachable = true; UpdateDeviceConnectionDisplay(next);
            _quickError = false;
            _quickNotice = Loc.T("quick.applied");
        }
        catch (Exception ex)
        {
            if (generation == _quickGeneration)
            { _quickNotice = QuickFailure(ex); _quickError = true; }
        }
        finally
        {
            _quickChanging = false;
            if (!_quickDisposed && generation == _quickGeneration) await RefreshQuickControlsAsync();
            if (!_quickDisposed) RenderQuickControls();
        }
    }
    private static string QuickFailure(Exception ex)
    {
        var code = ex is HashiControlException c ? c.Code :
            ex is HashiIngressException i ? i.Code : "control_update_unconfirmed";
        var key = "quick.error." + code;
        var translated = Loc.T(key);
        if (translated != key) return translated;
        if (ex is HashiControlException && ex.Message.Length > 0 && ex.Message != code) return ex.Message;
        return Loc.T("quick.error.generic");
    }
    private void QuickBindingChanged()
    {
        _quickGeneration++; _quickRead?.Cancel(); _quickSnapshot = null; _hashiReachable = false;
        _device.SetConnectionState("", false); _quickNotice = ""; _quickReadNotice = ""; _quickError = false;
        RenderQuickControls();
        _ = RefreshQuickControlsAsync();
    }
    public void SetCompanionVisible(bool visible)
    {
        if (visible && _context == null) { _device.ShowStatus(Loc.T("device.pack_missing"), autoRestore: false); return; }
        if (_companionVisible == visible) return;
        _companionVisible = visible;
        _window.Engine.SetPresentationVisible(visible);
        _device.SetCompanionVisible(visible);
        Reconcile(); UpdateTray(); RenderQuickControls();
        PushBus.Push("presence.changed", PresencePayload());
    }
    private void TickQuickControls()
    {
        _device.ReassertTopmost();
        if (_quickWindow != null)
        {
            _quickWindow.PlaceBeside();
            RenderQuickControls();
        }
        if (_healthTick % (_quickWindow != null ? 3 : 15) == 0) _ = RefreshQuickControlsAsync();
    }
    private void DisposeQuickControls()
    {
        _quickDisposed = true; _quickRead?.Cancel(); _quickScan?.Cancel();
        _quickWindow?.Close(); _quickClient.Dispose(); _hashiDiscovery.Dispose();
    }
}
