using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows.Threading;
using Hashiko.Api;
using Hashiko.Presence;

public class ProbeHost : DispatchProxy, IWorkbenchBridgeHost
{
    public WorkbenchBridge DesktopBridge { get; } = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args)
        => method?.ReturnType == typeof(string) ? "probe"
            : method?.ReturnType.IsValueType == true ? Activator.CreateInstance(method.ReturnType) : null;
}

internal static class WireProbe
{
    public static async Task Run(string script)
    {
        if (!File.Exists(ApiServer.TokenFilePath))
            throw new InvalidOperationException("Wire probe requires the existing current-user AP token; it never creates or replaces credentials.");
        var host = DispatchProxy.Create<IApiHost, ProbeHost>();
        var broker = ((IWorkbenchBridgeHost)host).DesktopBridge;
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start(); var number = ((IPEndPoint)port.LocalEndpoint).Port; port.Stop();
        using var api = new ApiServer(host, Dispatcher.CurrentDispatcher, number);
        api.Start();
        using var http = new HttpClient();
        using var forwardedProbe = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{number}/v1/workbench/poll")
        {
            Content = new StringContent("{}")
        };
        forwardedProbe.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.10");
        var unauthorized = await http.SendAsync(forwardedProbe);
        if (unauthorized.StatusCode != HttpStatusCode.Unauthorized) throw new Exception("wire auth did not reject a forwarded untrusted client");
        var start = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(Path.GetFullPath(script));
        start.Environment["HASHI_WORKBENCH_PRESENCE_URL"] = $"http://127.0.0.1:{number}/";
        start.Environment["HASHI_WORKBENCH_PRESENCE_TOKEN_FILE"] = ApiServer.TokenFilePath;
        var cold = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new Exception("node probe unavailable");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!broker.Available("TEST")) await Task.Delay(10, deadline.Token);
            var target = new DesktopTarget("TEST", "agent", "ses_probe", 2, 1);
            var observations = new List<double>();
            foreach (var action in new[] { "open_workbench", "start_phone", "hangup" })
            {
                var timer = Stopwatch.StartNew();
                var intent = new DesktopIntent("probe-" + Guid.NewGuid().ToString("N"), action,
                    target, DateTimeOffset.UtcNow.AddSeconds(10), action == "hangup" ? "call_probe" : "");
                var result = await broker.RequestAsync(intent, deadline.Token);
                if (result.Result != (action == "open_workbench" ? "opened" : "accepted"))
                    throw new Exception("wire operation failed: " + result.ErrorCode);
                observations.Add(timer.Elapsed.TotalMilliseconds);
                if (action == "start_phone" && broker.MediaFor("TEST")?.Media.Active != true) throw new Exception("wire projection missing");
                if (action == "hangup" && broker.MediaFor("TEST")?.Media.Active != false) throw new Exception("wire hangup projection missing");
            }
            Console.WriteLine("WIRE PASS: real token-authenticated AP HTTP + Node transport; renderer/media fixtures only.");
            Console.WriteLine($"wire_startup_and_three_operations_ms={cold.Elapsed.TotalMilliseconds:F2}; warm_operations_ms={string.Join(",", observations.Select(v => v.ToString("F2")))}");
        }
        finally
        {
            await process.StandardInput.WriteLineAsync("stop"); process.StandardInput.Close();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { process.Kill(true); await process.WaitForExitAsync(); }
            broker.Dispose();
        }
    }
}
