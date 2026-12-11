using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Hashiko.Pipeline;

public sealed partial class PlaybackEngine
{
    private bool _presentationVisible = true;
    public void SetPresentationVisible(bool visible)
    {
        _presentationVisible = visible;
        if (!visible) _liveSurfaceVisible = false;
        ReconcileResourceMonitor();
        PushPresentationVisibility();
    }
    private void PushPresentationVisibility()
    {
        if (_ready) Send($"hashiko.setPresentationVisible({(_presentationVisible ? "true" : "false")})");
    }
    public bool BeginAudioOnly(string audioPath, string token)
    {
        if (!_ready || !File.Exists(audioPath)) return false;
        if (_speakPlaying) StopSpeak();
        SetSpeakPlaying(true); _speakToken = token; _speakCompleted = null;
        _voiceAudioPath = Path.GetFullPath(audioPath);
        var url = CacheBust("https://assets.local/__voice/audio", audioPath);
        Send($"hashiko.beginAudioOnly({JsonSerializer.Serialize(url)},{JsonSerializer.Serialize(token)})");
        return true;
    }
}
