using System.Net.Http;

namespace Hashiko.Api;

public sealed partial class ApiServer
{
    // Native diagnostic uses the API owner's credential in memory; it is never
    // exported to the test driver, files, logs, or a different server.
    internal async Task<(int Status, byte[] Body)> ProbeVideoCallAsync(string method, string path, byte[]? body = null, string mime = "application/json")
    {
        if (!path.StartsWith("/v1/call/video/", StringComparison.Ordinal)) throw new ArgumentException("Call-video diagnostics only");
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + Port()), Timeout = TimeSpan.FromSeconds(10) };
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("X-AP-Token", _token);
        if (body != null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mime);
        }
        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync());
    }
}
