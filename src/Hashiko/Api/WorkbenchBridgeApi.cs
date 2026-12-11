using System.Net;
using System.Text.Json;
using Hashiko.Presence;

namespace Hashiko.Api;

public interface IWorkbenchBridgeHost
{
    WorkbenchBridge DesktopBridge { get; }
}

public sealed partial class ApiServer
{
    private async Task<bool> RouteWorkbenchBridgeAsync(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "";
        if (path is not ("/v1/workbench/poll" or "/v1/workbench/state" or "/v1/workbench/receipt")) return false;
        if (ctx.Request.HttpMethod != "POST") throw new ApiException("method_not_allowed", "Use POST", 405);
        if (_host is not IWorkbenchBridgeHost host) throw new ApiException("unavailable", "", 409);
        if (ctx.Request.ContentLength64 < 0 || ctx.Request.ContentLength64 > 16384)
            throw new ApiException("desktop_body_too_large", "", 413);
        using var body = ReadJson(ctx.Request);
        try
        {
            if (body == null) throw new ArgumentException("desktop_body_required");
            if (path.EndsWith("/state"))
            {
                var state = body.RootElement.Deserialize<DesktopPoll>(WorkbenchBridge.Json)
                    ?? throw new ArgumentException("desktop_state_required");
                host.DesktopBridge.Update(state); WriteJson(ctx, 200, new { ok = true });
            }
            else if (path.EndsWith("/poll"))
            {
                var poll = body.RootElement.Deserialize<DesktopPoll>(WorkbenchBridge.Json)
                    ?? throw new ArgumentException("desktop_poll_required");
                var intent = await host.DesktopBridge.PollAsync(poll);
                WriteJson(ctx, 200, new { intent });
            }
            else
            {
                var receipt = body.RootElement.Deserialize<DesktopReceipt>(WorkbenchBridge.Json)
                    ?? throw new ArgumentException("desktop_receipt_required");
                host.DesktopBridge.Complete(receipt); WriteJson(ctx, 200, new { ok = true });
            }
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException)
        { throw new ApiException("desktop_bridge_rejected", ex.Message, 409); }
        return true;
    }
}
