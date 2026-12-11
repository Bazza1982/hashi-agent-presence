using System.Net;
using System.Text.Json;
using Hashiko.Presence;

namespace Hashiko.Api;

public interface ICaptionHost
{
    Task<bool> ProjectCaptionAsync(string producer, CaptionSnapshot caption, bool desktop);
    object CaptionStatus();
    void SetCaptionPreferences(bool? enabled, double? fontSize, bool? highContrast);
    void BindCaptionSpeech(string producer, string captionId, string speechId);
    bool CanStartCaptionSpeech(string producer, string captionId);
}
public sealed record CaptionEnvelope(string ProducerId, CaptionSnapshot Caption);
public sealed record DesktopCaptionEnvelope(string BridgeId, CaptionSnapshot Caption);

public sealed partial class ApiServer
{
    private async Task<bool> RouteCaptionAsync(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "";
        if (path is not ("/v1/captions" or "/v1/captions/project" or "/v1/workbench/caption")) return false;
        if (_host is not ICaptionHost host) throw new ApiException("unavailable", "", 409);
        if (path == "/v1/captions" && ctx.Request.HttpMethod == "GET")
        { WriteJson(ctx, 200, Run(host.CaptionStatus)); return true; }
        if (ctx.Request.ContentLength64 < 0 || ctx.Request.ContentLength64 > 2097152)
            throw new ApiException("caption_body_too_large", "", 413);
        using var body = ReadJson(ctx.Request);
        if (body == null) throw new ApiException("caption_body_required", "", 400);
        try
        {
            if (path == "/v1/captions" && ctx.Request.HttpMethod == "PUT")
            {
                var enabled = GetBool(body, "enabled");
                var font = GetDouble(body, "font_size");
                var contrast = GetBool(body, "high_contrast");
                Run(() => host.SetCaptionPreferences(enabled, font, contrast));
                WriteJson(ctx, 200, Run(host.CaptionStatus)); return true;
            }
            if (ctx.Request.HttpMethod != "POST") throw new ApiException("method_not_allowed", "Use POST", 405);
            string producer; CaptionSnapshot caption;
            var desktop = path == "/v1/workbench/caption";
            if (desktop)
            {
                var envelope = body.RootElement.Deserialize<DesktopCaptionEnvelope>(WorkbenchBridge.Json)
                    ?? throw new ArgumentException("caption_required");
                producer = envelope.BridgeId; caption = envelope.Caption;
            }
            else
            {
                var envelope = body.RootElement.Deserialize<CaptionEnvelope>(WorkbenchBridge.Json)
                    ?? throw new ArgumentException("caption_required");
                producer = envelope.ProducerId; caption = envelope.Caption;
            }
            CaptionProjection.Validate(caption);
            if (string.IsNullOrEmpty(producer) || producer.Length > 160 ||
                producer.Any(c => !char.IsAsciiLetterOrDigit(c) && !"_.:-".Contains(c)))
                throw new ArgumentException("caption_producer_invalid");
            var applied = await host.ProjectCaptionAsync(producer, caption, desktop);
            WriteJson(ctx, 200, new { ok = true, applied }); return true;
        }
        catch (JsonException) { throw new ApiException("caption_invalid", "", 400); }
        catch (ArgumentException) { throw new ApiException("caption_invalid", "", 400); }
    }
}
