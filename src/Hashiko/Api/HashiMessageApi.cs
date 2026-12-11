using System.Net;
using Hashiko.Presence;

namespace Hashiko.Api;

public interface IHashiMessageHost
{
    HashiMessageReceipt ReceiveHashiMessage(string instanceId, string requestId);
}

public sealed partial class ApiServer
{
    private bool RouteHashiMessage(HttpListenerContext ctx, string method, string path)
    {
        if (path != "/v1/hashi/message-received") return false;
        if (method != "POST") throw new ApiException("method_not_allowed", "Use POST", 405);
        if (_host is not IHashiMessageHost host)
            throw new ApiException("unavailable", "Message feedback is unavailable", 409);
        using var body = ReadJson(ctx.Request);
        var instance = GetString(body, "instance_id") ?? "";
        var request = GetString(body, "request_id") ?? "";
        WriteJson(ctx, 200, Run(() => (object)host.ReceiveHashiMessage(instance, request)));
        return true;
    }
}
