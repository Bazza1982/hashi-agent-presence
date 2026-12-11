using System.IO;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Hashiko.Pipeline;

public sealed partial class PlaybackEngine
{
    private readonly ConcurrentDictionary<string, string> _callVideoMedia = new();
    public event Action<string, string>? CallVideoMessage;

    // A queued ExecuteScriptAsync call is not a renderer acknowledgement.
    // Observe script failures instead of leaving a call permanently "entering".
    private async void SendCallVideo(string context, string operation, string script)
    {
        try
        {
            if (!_ready || _disposed || _view.CoreWebView2 == null)
                throw new InvalidOperationException("renderer_not_ready");
            var result = await _view.CoreWebView2.ExecuteScriptAsync(
                "(function(){try{" + script + ";return {ok:true};}catch(e){return {ok:false," +
                "name:String(e.name||''),message:String(e.message||'').slice(0,200)};}})()");
            using var json = JsonDocument.Parse(result);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return;
            Logger.Warn($"call video {operation} script failed: {result}");
            CallVideoMessage?.Invoke(context, JsonSerializer.Serialize(new
            {
                @event = "visual_failed", stage = "failed", reason = "renderer_command_failed",
                command = operation, renderer_error = json.RootElement.Clone()
            }));
        }
        catch (Exception ex)
        {
            Logger.Warn($"call video {operation} dispatch failed: {ex.Message}");
            CallVideoMessage?.Invoke(context, JsonSerializer.Serialize(new
            { @event = "visual_failed", stage = "failed", reason = "renderer_dispatch_failed", command = operation }));
        }
    }

    public void BeginCallVideo(string context, string enter, string idle, string exit) =>
        SendCallVideo(context, "begin", "hashiko.callVideoBegin(" + JsonSerializer.Serialize(new
        { context_id = context, enter = ToUrl(enter), idle = ToUrl(idle), exit = ToUrl(exit) }) + ")");
    public void BeginCallPreview(string context, string enter, string idle, string exit, string part) =>
        SendCallVideo(context, "preview", "hashiko.callVideoBegin(" + JsonSerializer.Serialize(new
        { context_id = context, enter = ToUrl(enter), idle = ToUrl(idle), exit = ToUrl(exit), preview_part = part }) + ")");
    public void PrepareCallVideo(string context, string path, string utterance, int generation)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        _callVideoMedia[name] = path;
        SendCallVideo(context, "prepare", "hashiko.callVideoPrepare(" + JsonSerializer.Serialize(new
        { context_id = context, url = "https://assets.local/__call/" + name, utterance_id = utterance, generation }) + ")");
    }
    public void ForgetCallVideoMedia(string path) => _callVideoMedia.TryRemove(Path.GetFileNameWithoutExtension(path), out _);
    public void CommitCallVideo(string context, string utterance, int generation) =>
        SendCallVideo(context, "commit", "hashiko.callVideoCommit(" + JsonSerializer.Serialize(new { context_id = context, utterance_id = utterance, generation }) + ")");
    public void InterruptCallVideo(string context, int generation) =>
        SendCallVideo(context, "interrupt", "hashiko.callVideoInterrupt(" + JsonSerializer.Serialize(new { context_id = context, generation }) + ")");
    public void EndCallVideo(string context) =>
        SendCallVideo(context, "end", "hashiko.callVideoEnd(" + JsonSerializer.Serialize(context) + ")");
    public void AbortCallVideo(string context) =>
        SendCallVideo(context, "abort", "hashiko.callVideoAbort(" + JsonSerializer.Serialize(context) + ")");
}
