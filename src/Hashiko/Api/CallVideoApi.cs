using System.IO;
using System.Net;
using System.Text.Json;
using Hashiko.Presence;

namespace Hashiko.Api;

public interface ICallVideoHost
{
    object StartVideoCall(string callId, string instanceId);
    object VideoCallStatus(string callId, string contextId);
    byte[] VideoCallReference(string callId, string contextId);
    object SubmitVideoCallMedia(string callId, string contextId, string utteranceId, int generation, byte[] data);
    object CommitVideoCallMedia(string callId, string contextId, string utteranceId, int generation);
    object InterruptVideoCall(string callId, string contextId, int generation);
    object EndVideoCall(string callId, string contextId);
}

public sealed partial class ApiServer
{
    private bool RouteVideoCall(HttpListenerContext ctx, string method, string path)
    {
        if (!path.StartsWith("/v1/call/video/", StringComparison.Ordinal)) return false;
        if (_host is not ICallVideoHost host) throw new ApiException("unavailable", "Video calls are unavailable", 409);
        var query = ctx.Request.QueryString;
        string Q(string key) => query[key] ?? "";
        int Generation(string value)
        {
            if (!int.TryParse(value, out var n) || n < 0) throw new ApiException("bad_generation", "generation is required", 400);
            return n;
        }
        if (method == "GET" && path == "/v1/call/video/reference")
        {
            var bytes = Run(() => host.VideoCallReference(Q("call_id"), Q("context_id")));
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "image/png";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes);
            return true;
        }
        if (method == "GET" && path == "/v1/call/video/status")
        {
            WriteJson(ctx, 200, Run(() => host.VideoCallStatus(Q("call_id"), Q("context_id"))));
            return true;
        }
        if (method == "POST" && path == "/v1/call/video/media")
        {
            if (!string.Equals(ctx.Request.ContentType?.Split(';')[0], "video/mp4", StringComparison.OrdinalIgnoreCase))
                throw new ApiException("unsupported_media", "Send a video/mp4 body", 415);
            // Reject stale ownership before receiving/staging a large media body.
            Run(() => host.VideoCallReference(Q("call_id"), Q("context_id")));
            using var memory = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = ctx.Request.InputStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (memory.Length + count > CallVideoMp4.MaxBytes) throw new ApiException("media_too_large", "Video exceeds 64 MiB", 413);
                memory.Write(buffer, 0, count);
            }
            var bytes = memory.ToArray();
            try { CallVideoMp4.Validate(bytes); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            { throw new ApiException("unsupported_media", ex.Message, 400); }
            WriteJson(ctx, 202, Run(() => host.SubmitVideoCallMedia(Q("call_id"), Q("context_id"),
                Q("utterance_id"), Generation(Q("generation")), bytes)));
            return true;
        }
        if (method != "POST") throw new ApiException("not_found", "Unknown video call endpoint", 404);
        if (ctx.Request.ContentLength64 is < 0 or > 16384)
            throw new ApiException("request_too_large", "Use a bounded JSON request", 413);
        using var body = ReadJson(ctx.Request);
        var call = GetString(body, "call_id") ?? "";
        var context = GetString(body, "context_id") ?? "";
        object response = path switch
        {
            "/v1/call/video/start" => Run(() => host.StartVideoCall(call, GetString(body, "instance_id") ?? "")),
            "/v1/call/video/commit" => Run(() => host.CommitVideoCallMedia(call, context,
                GetString(body, "utterance_id") ?? "", Generation(body?.RootElement.TryGetProperty("generation", out var gen) == true ? gen.ToString() : ""))),
            "/v1/call/video/interrupt" => Run(() => host.InterruptVideoCall(call, context,
                Generation(body?.RootElement.TryGetProperty("generation", out var gen2) == true ? gen2.ToString() : ""))),
            "/v1/call/video/end" => Run(() => host.EndVideoCall(call, context)),
            _ => throw new ApiException("not_found", "Unknown video call endpoint", 404)
        };
        WriteJson(ctx, 200, response);
        return true;
    }
}
