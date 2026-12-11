using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Hashiko.Presence;

public enum HashiDiscoveryStatus
{
    Ready,
    AgentOffline,
    NeedsAgent,
    Reachable
}

public sealed record DiscoveredHashiInstance(
    string InstanceId,
    string BaseUrl,
    HashiDiscoveryStatus Status,
    string Environment = "",
    string AgentName = "",
    bool AgentOnline = false,
    int AgentsCount = 0)
{
    public int Port => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) ? uri.Port : 0;

    public string FormatSummary(bool connected = false)
    {
        var state = Loc.T(connected ? "hashi.status.connected" : "hashi.status.running");
        var detail = Status switch
        {
            HashiDiscoveryStatus.Ready or HashiDiscoveryStatus.AgentOffline when AgentName.Length > 0 =>
                Status == HashiDiscoveryStatus.Ready
                    ? $"{state} · {AgentName}"
                    : $"{state} · {AgentName} ({Loc.T("hashi.status.agent_offline")})",
            HashiDiscoveryStatus.NeedsAgent => $"{state} · {Loc.T("hashi.status.needs_agent")}",
            _ => state
        };

        var parts = new List<string>(4) { InstanceId };
        if (Environment.Length > 0) parts.Add(Environment);
        if (Port > 0) parts.Add($":{Port}");
        parts.Add(detail);
        return string.Join(" — ", parts);
    }
}

/// <summary>
/// Scans local loopback HASHI Workbench API endpoints without requiring
/// shared_token, AP token, or pre-selected Agent.
/// Agent Presence decides which HASHI instance to connect to; HASHI decides
/// which Agent is default.
/// </summary>
public sealed class HashiInstanceDiscovery : IDisposable
{
    private const int MinDynamicPort = 49152;
    private static readonly HashSet<int> IgnoredSystemPorts = [135, 445, 3389, 5357, 5432, 7680];

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string> _tokenProvider;
    private readonly Func<string?, int, IEnumerable<string>> _candidateProvider;

    public HashiInstanceDiscovery(
        HttpClient? httpClient = null,
        Func<string>? tokenProvider = null,
        Func<string?, int, IEnumerable<string>>? candidateProvider = null)
    {
        _ownsHttp = httpClient == null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };
        _tokenProvider = tokenProvider ?? HashiIngressClient.ReadToken;
        _candidateProvider = candidateProvider ?? DefaultCandidateUrls;
    }

    public HashiInstanceDiscovery(
        HttpClient? httpClient,
        Func<string>? tokenProvider,
        Func<string?, IEnumerable<string>> candidateProvider)
        : this(httpClient, tokenProvider, (current, _) => candidateProvider(current))
    {
    }

    public static IReadOnlyList<string> DefaultCandidateUrls(string? currentBaseUrl = null, int excludePort = 0)
    {
        var urls = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddUrl(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            if (!Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out var uri)) return;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) return;
            if (!IPAddress.TryParse(uri.Host, out var ip) || !IPAddress.IsLoopback(ip)) return;
            if (excludePort > 0 && uri.Port == excludePort) return;
            var normalized = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            if (seen.Add(normalized)) urls.Add(normalized);
        }

        void AddPort(int port)
        {
            if (port is >= 1024 and <= 65535 && port != excludePort)
                AddUrl($"http://127.0.0.1:{port}");
        }

        // 1. Saved / current binding URL (any loopback port).
        AddUrl(currentBaseUrl);

        // 2. Active local TCP listeners (Windows native + WSL localhost-forwarded + custom ports).
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            foreach (var ep in listeners.OrderBy(e => e.Port))
            {
                if (ep.Port < 1024 || ep.Port >= MinDynamicPort) continue;
                if (IgnoredSystemPorts.Contains(ep.Port) || ep.Port == excludePort) continue;
                if (!IPAddress.IsLoopback(ep.Address) &&
                    !ep.Address.Equals(IPAddress.Any) &&
                    !ep.Address.Equals(IPAddress.IPv6Any))
                    continue;
                AddPort(ep.Port);
            }
        }
        catch
        {
            // Ignore OS socket enumeration errors and rely on registry / fallback range.
        }

        // 3. Windows HASHI registry hints.
        foreach (var port in ReadWindowsRegistryPorts())
            AddPort(port);

        // 4. Fallback common HASHI Workbench port range (multi-instance defaults).
        for (var port = 18800; port <= 18830; port += 2)
            AddPort(port);

        return urls;
    }

    internal static IReadOnlyList<int> ReadWindowsRegistryPorts()
    {
        var ports = new List<int>();
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData)) return ports;
            var registryPath = Path.Combine(localAppData, "HASHI", "instances.json");
            if (!File.Exists(registryPath)) return ports;
            var root = JsonNode.Parse(File.ReadAllText(registryPath)) as JsonObject;
            if (root?["instances"] is not JsonObject instances) return ports;
            foreach (var (_, node) in instances)
            {
                if (node is JsonObject entry &&
                    entry["api_port"] is JsonValue portValue &&
                    portValue.TryGetValue<int>(out var port) &&
                    port is >= 1 and <= 65535)
                {
                    ports.Add(port);
                }
            }
        }
        catch
        {
            // Registry hints are best-effort; never block discovery.
        }
        return ports;
    }

    public async Task<IReadOnlyList<DiscoveredHashiInstance>> ScanAsync(
        string? currentBaseUrl = null,
        int excludePort = 0,
        CancellationToken cancellationToken = default)
    {
        var candidates = _candidateProvider(currentBaseUrl, excludePort)
            .Select(c => c?.Trim() ?? "")
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0) return [];

        using var gate = new SemaphoreSlim(16, 16);
        var tasks = candidates.Select(async url =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return await ProbeAsync(url, cancellationToken).ConfigureAwait(false); }
            finally { gate.Release(); }
        });

        var probed = await Task.WhenAll(tasks).ConfigureAwait(false);
        return probed
            .Where(item => item != null)
            .Select(item => item!)
            .GroupBy(item => item.InstanceId + "|" + item.BaseUrl, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(item => Rank(item.Status))
            .ThenBy(item => item.Port)
            .ThenBy(item => item.InstanceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public Task<IReadOnlyList<DiscoveredHashiInstance>> ScanAsync(
        string? currentBaseUrl,
        CancellationToken cancellationToken) =>
        ScanAsync(currentBaseUrl, 0, cancellationToken);

    private static int Rank(HashiDiscoveryStatus status) => status switch
    {
        HashiDiscoveryStatus.Ready => 0,
        HashiDiscoveryStatus.AgentOffline => 1,
        HashiDiscoveryStatus.NeedsAgent => 2,
        HashiDiscoveryStatus.Reachable => 3,
        _ => 4
    };

    private static string DetectEnvironment(JsonObject healthRoot)
    {
        var abi = HashiQuickSnapshot.Text(healthRoot["runtime"], "platform_abi");
        if (abi.Contains("linux", StringComparison.OrdinalIgnoreCase)) return "WSL";
        if (abi.Contains("win", StringComparison.OrdinalIgnoreCase)) return "Windows";
        return "";
    }

    public async Task<DiscoveredHashiInstance?> ProbeAsync(string candidateUrl, CancellationToken cancellationToken)
    {
        if (!HashiInstanceBindingSnapshot.TryCreate("HASHI", candidateUrl, out var normalized))
            return null;
        var baseUrl = normalized.BaseUrl;

        string instanceId;
        string environment;
        int agentsCount = 0;
        try
        {
            using var healthCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            healthCts.CancelAfter(TimeSpan.FromMilliseconds(900));
            using var healthRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/health");
            healthRequest.Headers.UserAgent.ParseAdd("agent-presence/1");
            using var healthResponse = await _http.SendAsync(healthRequest, healthCts.Token).ConfigureAwait(false);
            if (!healthResponse.IsSuccessStatusCode) return null;

            var raw = await healthResponse.Content.ReadAsStringAsync(healthCts.Token).ConfigureAwait(false);
            if (JsonNode.Parse(raw) is not JsonObject root) return null;

            instanceId = HashiQuickSnapshot.Text(root, "instance_id");
            if (!HashiInstanceBindingSnapshot.TryCreate(instanceId, baseUrl, out var verified) ||
                !verified.IsConfigured)
                return null;
            instanceId = verified.InstanceId;

            var hasWorkbenchMarker = root["workbench_port"] != null || root["agents"] is JsonArray ||
                                     root["workbench_endpoint"] is JsonObject;
            if (!hasWorkbenchMarker) return null;
            environment = DetectEnvironment(root);
            if (root["agents"] is JsonArray agentsArray) agentsCount = agentsArray.Count;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return null;
        }

        // Optional controls check: failure never hides a healthy HASHI instance.
        try
        {
            using var ctrlCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ctrlCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
            var ctrlUrl = baseUrl + "/api/agentpresence/controls?instance_id=" + Uri.EscapeDataString(instanceId);
            using var ctrlRequest = new HttpRequestMessage(HttpMethod.Get, ctrlUrl);
            var token = (_tokenProvider() ?? "").Trim();
            if (token.Length > 0) ctrlRequest.Headers.TryAddWithoutValidation("X-AP-Token", token);
            ctrlRequest.Headers.UserAgent.ParseAdd("agent-presence/1");

            using var ctrlResponse = await _http.SendAsync(ctrlRequest, ctrlCts.Token).ConfigureAwait(false);
            if (!ctrlResponse.IsSuccessStatusCode)
                return new DiscoveredHashiInstance(instanceId, baseUrl, HashiDiscoveryStatus.Reachable, environment, AgentsCount: agentsCount);

            var raw = await ctrlResponse.Content.ReadAsStringAsync(ctrlCts.Token).ConfigureAwait(false);
            if (JsonNode.Parse(raw) is not JsonObject ctrl || !HashiQuickSnapshot.Flag(ctrl, "ok"))
                return new DiscoveredHashiInstance(instanceId, baseUrl, HashiDiscoveryStatus.Reachable, environment, AgentsCount: agentsCount);

            var snapshot = new HashiQuickSnapshot(ctrl);
            var resolvedCount = snapshot.Agents.Count > 0 ? snapshot.Agents.Count : agentsCount;
            var hasSelectedAgent = !string.IsNullOrWhiteSpace(snapshot.AgentId);
            var status = !hasSelectedAgent
                ? HashiDiscoveryStatus.NeedsAgent
                : snapshot.Online ? HashiDiscoveryStatus.Ready : HashiDiscoveryStatus.AgentOffline;
            return new DiscoveredHashiInstance(
                instanceId,
                baseUrl,
                status,
                environment,
                hasSelectedAgent ? snapshot.AgentName : "",
                snapshot.Online,
                resolvedCount);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return new DiscoveredHashiInstance(instanceId, baseUrl, HashiDiscoveryStatus.Reachable, environment, AgentsCount: agentsCount);
        }
    }

    public static DiscoveredHashiInstance? SelectAutoConnectTarget(
        IReadOnlyList<DiscoveredHashiInstance> discovered,
        HashiInstanceBindingSnapshot current)
    {
        if (discovered == null || discovered.Count == 0) return null;

        if (current.IsConfigured && discovered.Any(item =>
                string.Equals(item.InstanceId, current.InstanceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.BaseUrl, current.BaseUrl, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return discovered[0];
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
