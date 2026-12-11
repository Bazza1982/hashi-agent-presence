using System.Net;

namespace Hashiko.Api;

public interface IPhoneCallHost
{
    object StartPhoneCall(string callId, string instanceId);
    object EndPhoneCall(string callId, string instanceId);
}

public sealed partial class ApiServer
{
    private bool RoutePhoneCall(HttpListenerContext ctx, string method, string path)
    {
        if (path is not ("/v1/phone/start" or "/v1/phone/end")) return false;
        if (method != "POST") throw new ApiException("method_not_allowed", "Use POST", 405);
        if (_host is not IPhoneCallHost host)
            throw new ApiException("unavailable", "Phone animation is unavailable", 409);
        var body = ReadJson(ctx.Request);
        var call = GetString(body, "call_id") ?? "";
        var instance = GetString(body, "instance_id") ?? "";
        WriteJson(ctx, 200, Run(() => path == "/v1/phone/start"
            ? host.StartPhoneCall(call, instance) : host.EndPhoneCall(call, instance)));
        return true;
    }
}
