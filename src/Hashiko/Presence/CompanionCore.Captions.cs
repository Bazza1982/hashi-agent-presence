using Hashiko.Api;

namespace Hashiko.Presence;

public partial class CompanionCore : ICaptionHost
{
    private readonly CaptionProjection _captions = new();
    private long _nativeCaptionSequence;
    private string _stoppedCaptionSpeech = "";
    private bool _captionContextReading;
    private DateTime _captionContextDue;
    private async Task CheckCaptionContextAsync()
    {
        var sample = _captions.Current;
        if (_captionContextReading || !_captions.Visible || sample == null || _desktopCall?.Active == true ||
            DateTime.UtcNow < _captionContextDue) return;
        _captionContextReading = true; _captionContextDue = DateTime.UtcNow.AddSeconds(2);
        var binding = CurrentHashiBinding();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var expected = await _quickClient.ReadDesktopAsync(binding, timeout.Token);
            if (!_captionDisposed && _captions.Current == sample && CurrentHashiBinding() == binding &&
                !CaptionProjection.SameTarget(expected, sample.Target)) { _captions.Close(); RenderCaptions(); }
        }
        catch { if (!_captionDisposed && _captions.Current == sample) { _captions.Close(); RenderCaptions(); } }
        finally { _captionContextReading = false; }
    }
    public bool CanStartCaptionSpeech(string producer, string captionId) =>
        _captions.Producer == producer && _captions.Current?.CaptionId == captionId &&
        _captions.Current.Source == "voice" && _stoppedCaptionSpeech != producer + ":" + captionId;
    private async Task CaptionAcceptedInputAsync(HashiInstanceBindingSnapshot binding, HashiIngressReceipt receipt, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || receipt.Discarded) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var target = await _quickClient.ReadDesktopAsync(binding, timeout.Token);
            if (target.SessionId != receipt.SessionId || CurrentHashiBinding() != binding ||
                _captions.Current?.CaptionId == "assistant:" + receipt.RequestId) return;
            await ProjectCaptionAsync("native:" + binding.InstanceId,
                new CaptionSnapshot(target, "user:" + receipt.RequestId, ++_nativeCaptionSequence,
                    "user", "final", text), false);
        }
        catch { /* Optional presentation does not change accepted ingress. */ }
    }
    private CaptionWindow? _captionWindow;
    private bool _captionDisposed;
    private void StartCaptions()
    {
        _captionWindow = new CaptionWindow(_s.CaptionFontSize, _s.CaptionHighContrast);
        _captionWindow.CloseCaptionRequested += () => { _captions.Close(); RenderCaptions(); };
        _captionWindow.StopSpeechRequested += () => _ = StopCaptionSpeechAsync();
        _captionWindow.OpenConversationRequested += () => _ = RequestDesktopAsync("open_workbench");
        _captionWindow.PreferencesChanged += (size, contrast) => SetCaptionPreferences(null, size, contrast);
        _window.Engine.SpeakAudioProgress += (token, _) => { _captions.SpeechState(token, true); RenderCaptions(); };
    }
    private void RenderCaptions() => _captionWindow?.Render(_captions, _s.CaptionsEnabled);
    public async Task<bool> ProjectCaptionAsync(string producer, CaptionSnapshot caption, bool desktop)
    {
        CaptionProjection.Validate(caption);
        if (caption.Phase is "ended" or "interrupted")
            return await _dispatcher.InvokeAsync(() =>
            {
                if (_captionDisposed || _captions.Producer != producer ||
                    _captions.Current?.CaptionId != caption.CaptionId) return false;
                var accepted = _captions.Apply(producer, caption, _captions.Current.Target, desktop);
                RenderCaptions(); return accepted;
            }).Task;
        var initial = await _dispatcher.InvokeAsync(() =>
            (Binding: CurrentHashiBinding(), Call: _desktopCall, CallTarget: _desktopView.CallTarget)).Task;
        if (!initial.Binding.IsConfigured ||
            !string.Equals(initial.Binding.InstanceId, caption.Target.InstanceId, StringComparison.OrdinalIgnoreCase))
            return false;
        DesktopTarget expected;
        if (initial.Call?.Active == true)
        {
            if (caption.CallId != initial.Call.CallId || initial.CallTarget == null) return false;
            expected = initial.CallTarget;
        }
        else
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                expected = await _quickClient.ReadDesktopAsync(initial.Binding, timeout.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
        }
        return await _dispatcher.InvokeAsync(() =>
        {
            if (_captionDisposed || CurrentHashiBinding() != initial.Binding) return false;
            if (desktop && DesktopBridge.UniqueBridge(caption.Target.InstanceId) != producer) return false;
            if (_desktopCall?.Active == true && caption.CallId != _desktopCall.CallId) return false;
            if (!_captions.Apply(producer, caption, expected, desktop)) return false;
            RenderCaptions(); return true;
        }).Task;
    }

    public void BindCaptionSpeech(string producer, string captionId, string speechId)
    { _captions.BindSpeech(producer, captionId, speechId); RenderCaptions(); }

    public object CaptionStatus() => new
    {
        ok = true, protocol = "hap-caption/1", enabled = _s.CaptionsEnabled,
        font_size = _s.CaptionFontSize, high_contrast = _s.CaptionHighContrast,
        visible = _captions.Visible && _s.CaptionsEnabled, producer_id = _captions.Producer,
        caption = _captions.Current, page_index = _captions.PageIndex,
        page_count = _captions.Pages.Length, following = _captions.Following
    };
    public void SetCaptionPreferences(bool? enabled, double? fontSize, bool? highContrast)
    {
        if (fontSize is double size && (!double.IsFinite(size) || size < 18 || size > 44))
            throw new ArgumentException("caption_font_invalid");
        if (enabled.HasValue) _s.CaptionsEnabled = enabled.Value;
        if (fontSize.HasValue) _s.CaptionFontSize = fontSize.Value;
        if (highContrast.HasValue) _s.CaptionHighContrast = highContrast.Value;
        SaveSettings(); RenderCaptions();
    }
    private async Task StopCaptionSpeechAsync()
    {
        var current = _captions.Current;
        if (current?.Speaker != "assistant") return;
        if (current.Source == "voice")
        {
            _stoppedCaptionSpeech = _captions.Producer + ":" + current.CaptionId;
            _captions.SpeechState(current.SpeechId, false); RenderCaptions();
            if (current.SpeechId.Length == 0 || current.SpeechId != _window.Engine.CurrentSpeakId) return;
            _window.Engine.StopSpeak();
        }
        else await RequestDesktopAsync("stop_speech");
        // Stop only the output. Public text and the Agent's work remain intact.
    }
    private void RefreshCaptionProducer()
    {
        if (!_captionDisposed) _ = CheckCaptionContextAsync();
        if (_captions.WorkbenchOwned &&
            _captions.Current is { } caption && DesktopBridge.UniqueBridge(caption.Target.InstanceId) != _captions.Producer)
        { _captions.ProducerLost(_captions.Producer); RenderCaptions(); }
    }
    private void DisposeCaptions()
    {
        _captionDisposed = true; _captionWindow?.DisposeView(); _captionWindow = null;
    }
}
