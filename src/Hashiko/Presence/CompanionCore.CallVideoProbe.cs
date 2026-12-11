using System.IO;
using System.Text.Json;
using Hashiko.Api;

namespace Hashiko.Presence;

public partial class CompanionCore
{
    /// <summary>Bounded, native HTTP/renderer acceptance probe. It never calls a
    /// VideoTTS provider; the external test driver supplies the generated MP4.</summary>
    public async void RunCallVideoProbe(string directory, string phase)
    {
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        var observations = new List<JsonElement>();
        string call = "probe-" + Guid.NewGuid().ToString("N"), context = "";
        bool passed = false;
        string? error = null;
        async Task<JsonElement> Request(string route, object? body = null, int expected = 200)
        {
            var response = await _api!.ProbeVideoCallAsync(body == null ? "GET" : "POST", route,
                body == null ? null : JsonSerializer.SerializeToUtf8Bytes(body));
            using var json = JsonDocument.Parse(response.Body);
            if (response.Status != expected) throw new InvalidOperationException(route + ": " + response.Status + " " + json.RootElement);
            return json.RootElement.Clone();
        }
        string Query() => "?call_id=" + call + "&context_id=" + context;
        async Task<JsonElement> Status()
        {
            var status = await Request("/v1/call/video/status" + Query());
            observations.Add(status);
            return status;
        }
        static JsonElement Reply(JsonElement status, string id) =>
            status.GetProperty("replies").EnumerateArray().First(r => r.GetProperty("utterance_id").GetString() == id);
        async Task<JsonElement> Wait(Func<JsonElement, bool> predicate, int seconds = 30)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                var state = await Status();
                if (predicate(state)) return state;
                await Task.Delay(100);
            }
            throw new TimeoutException("AP playback did not reach the expected state");
        }
        async Task Upload(byte[] media, string id, int generation, int expected = 202)
        {
            var response = await _api!.ProbeVideoCallAsync("POST", "/v1/call/video/media" + Query() +
                "&utterance_id=" + id + "&generation=" + generation, media, "video/mp4");
            if (response.Status != expected) throw new InvalidOperationException("Upload: " + response.Status + " " + System.Text.Encoding.UTF8.GetString(response.Body));
        }
        try
        {
            if (phase is not ("day" or "night" or "simple")) throw new ArgumentException("Use a supported pack phase");
            PreviewPhase(phase);
            var readyDeadline = DateTime.UtcNow.AddSeconds(30);
            while ((_api == null || !_window.Engine.Ready) && DateTime.UtcNow < readyDeadline) await Task.Delay(200);
            if (_api == null || !_window.Engine.Ready) throw new TimeoutException("AP renderer was not ready");
            await Task.Delay(1000);
            var start = await Request("/v1/call/video/start", new { call_id = call, instance_id = _s.HashiInstanceId });
            context = start.GetProperty("context_id").GetString()!;
            var duplicate = await Request("/v1/call/video/start", new { call_id = call, instance_id = _s.HashiInstanceId });
            if (duplicate.GetProperty("context_id").GetString() != context) throw new Exception("Start retry changed context");
            var reference = await _api.ProbeVideoCallAsync("GET", "/v1/call/video/reference" + Query());
            if (reference.Status != 200) throw new Exception("Reference export failed");
            File.WriteAllBytes(Path.Combine(directory, "reference.png"), reference.Body);
            File.WriteAllText(Path.Combine(directory, "ready.json"), JsonSerializer.Serialize(new { phase, call_id = call, context_id = context }));
            var mediaPath = Path.Combine(directory, "reply.mp4");
            var mediaDeadline = DateTime.UtcNow.AddSeconds(180);
            while (!File.Exists(mediaPath) && DateTime.UtcNow < mediaDeadline)
            {
                if (File.Exists(Path.Combine(directory, "upstream_error.txt"))) throw new Exception(File.ReadAllText(Path.Combine(directory, "upstream_error.txt")));
                await Task.Delay(200);
            }
            if (!File.Exists(mediaPath)) throw new TimeoutException("No generated media arrived");
            var media = File.ReadAllBytes(mediaPath);
            await Wait(s => s.GetProperty("stage").GetString() == "idle");
            WallTest.CaptureRegion(TargetBounds, Path.Combine(directory, "idle.png"));
            await Upload(media, "reply", 0);
            await Upload(media, "reply", 0); // idempotent byte-for-byte retry
            var prepared = await Wait(s => Reply(s, "reply").GetProperty("state").GetString() == "prepared");
            if (prepared.GetProperty("playback").TryGetProperty("media_time", out var time) && time.GetDouble() != 0)
                throw new Exception("Media played before commit");
            await Request("/v1/call/video/commit", new { call_id = call, context_id = context, utterance_id = "reply", generation = 0 });
            await Request("/v1/call/video/commit", new { call_id = call, context_id = context, utterance_id = "reply", generation = 0 });
            bool captured = false, moving = false, audible = false;
            var playDeadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < playDeadline)
            {
                var s = await Status();
                var replyState = Reply(s, "reply").GetProperty("state").GetString();
                if (s.GetProperty("playback").ValueKind == JsonValueKind.Object)
                {
                    var report = s.GetProperty("playback");
                    if (report.TryGetProperty("media_time", out var mt) && mt.GetDouble() > .2)
                    {
                        moving = true;
                        if (!captured) { WallTest.CaptureRegion(TargetBounds, Path.Combine(directory, "speaking.png")); captured = true; }
                    }
                    if (report.TryGetProperty("audio", out var audio) && audio.ValueKind == JsonValueKind.Object &&
                        audio.TryGetProperty("peak", out var peak) && peak.GetDouble() > .001) audible = true;
                }
                if (replyState == "completed") break;
                if (replyState == "failed") throw new Exception("Video reply failed to decode/play");
                await Task.Delay(100);
            }
            if (!moving || !audible || Reply(await Status(), "reply").GetProperty("state").GetString() != "completed")
                throw new Exception("Missing frame advance, audio signal, or completion");
            await Upload(media, "reply", 0); // completed media must never restart
            if (Reply(await Status(), "reply").GetProperty("state").GetString() != "completed") throw new Exception("Completed upload replayed");
            await Upload(media, "interrupt", 0);
            await Wait(s => Reply(s, "interrupt").GetProperty("state").GetString() == "prepared");
            await Request("/v1/call/video/commit", new { call_id = call, context_id = context, utterance_id = "interrupt", generation = 0 });
            await Wait(s => Reply(s, "interrupt").GetProperty("state").GetString() == "playing");
            await Request("/v1/call/video/interrupt", new { call_id = call, context_id = context, generation = 0 });
            var retried = await Request("/v1/call/video/interrupt", new { call_id = call, context_id = context, generation = 0 });
            if (retried.GetProperty("generation").GetInt32() != 1) throw new Exception("Cancellation retry incremented twice");
            await Wait(s =>
            {
                var p = s.GetProperty("playback");
                return p.ValueKind == JsonValueKind.Object &&
                    p.GetProperty("generation").GetInt32() == 1 &&
                    p.GetProperty("audio_paused").GetBoolean() && p.GetProperty("audio_muted").GetBoolean();
            });
            await Upload(media, "stale", 0, expected: 409);
            await Request("/v1/call/video/commit", new { call_id = call, context_id = context, utterance_id = "interrupt", generation = 0 }, expected: 409);
            await Request("/v1/call/video/end", new { call_id = call, context_id = context });
            await Request("/v1/call/video/end", new { call_id = call, context_id = context });
            await Wait(s => s.GetProperty("stage").GetString() == "finished");
            var afterEnd = await _api.ProbeVideoCallAsync("GET", "/v1/call/video/reference" + Query());
            if (afterEnd.Status != 410) throw new Exception("Ended context still served a reference");
            var oldStart = await Request("/v1/call/video/start", new { call_id = call, instance_id = _s.HashiInstanceId });
            if (oldStart.GetProperty("call_active").GetBoolean() || oldStart.GetProperty("context_id").GetString() != context)
                throw new Exception("An ended start retry reopened the call");
            WallTest.CaptureRegion(TargetBounds, Path.Combine(directory, "returned.png"));
            passed = true;
        }
        catch (Exception ex) { error = ex.ToString(); Logger.Warn("call video probe: " + ex.Message); }
        finally
        {
            if (context.Length > 0)
            {
                try { await Request("/v1/call/video/end", new { call_id = call, context_id = context }); } catch { }
            }
            File.WriteAllText(Path.Combine(directory, "observations.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(directory, "result.json"), JsonSerializer.Serialize(new
            { passed, phase, error, validates = "AP HTTP, reference export, media prepare/commit, A/V presentation, interruption, idempotency, hang-up",
              hashi_call_function_tested = false, physical_speaker_acceptance = false }, new JsonSerializerOptions { WriteIndented = true }));
            Environment.ExitCode = passed ? 0 : 1;
            System.Windows.Application.Current.Shutdown();
        }
    }
}
