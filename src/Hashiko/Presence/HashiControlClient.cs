using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace Hashiko.Presence;

public sealed record QuickChoice(string Value, string Label, bool Available = true,
    string Reason = "", string Engine = "", string Provider = "", string BaseUrl = "")
{
    public override string ToString() => Label;
}

public sealed class HashiQuickSnapshot(JsonObject data)
{
    public JsonObject Data { get; } = data;
    public string InstanceId => Text(Data, "instance_id");
    public string AgentId => Text(Data, "agent_id");
    public string AgentName => Agents.FirstOrDefault(x => x.Value == AgentId)?.Label ?? AgentId;
    public int RouteRevision => Data["route_revision"]?.GetValue<int>() ?? 0;
    public string ConfigurationVersion => Text(Data, "configuration_version");
    public JsonObject Configuration => Data["configuration"] as JsonObject ?? new();
    public string Engine => Text(Configuration, "engine");
    public string Provider => Text(Configuration, "provider");
    public string Model => Text(Configuration, "model");
    public string Effort => Text(Configuration, "effort");
    public bool Online => Flag(Data, "online");
    public bool Busy => Flag(Data, "busy");
    public string UnavailableReason => Text(Data, "unavailable_reason");
    public bool Can(string command) => Flag(Data["commands"], command);
    public JsonObject Backends => Data["backend_catalogue"]?["backends"] as JsonObject ?? new();
    public IReadOnlyList<QuickChoice> Agents => (Data["agents"] as JsonArray ?? new()).OfType<JsonObject>()
        .Select(a => new QuickChoice(Text(a, "id"), Text(a, "name"), Flag(a, "available"))).ToList();
    public IReadOnlyList<QuickChoice> Instances => (Data["instances"] as JsonArray ?? new()).OfType<JsonObject>()
        .Select(a => new QuickChoice(Text(a, "id"), Text(a, "name"), BaseUrl: Text(a, "base_url"))).ToList();
    public IReadOnlyList<QuickChoice> BackendChoices
    {
        get
        {
            var choices = new List<QuickChoice>();
            foreach (var (engine, node) in Backends)
            {
                if (node is not JsonObject row) continue;
                var label = Text(row, "label");
                if (row["providers"] is JsonObject providers)
                {
                    foreach (var (provider, option) in providers)
                        choices.Add(new(engine + "/" + provider, label + " · " + Text(option, "label"),
                            Flag(row, "available") && Flag(option, "available"), Text(option, "reason"), engine, provider));
                }
                else choices.Add(new(engine, label.Length > 0 ? label : engine,
                    Flag(row, "available"), Text(row, "reason"), engine));
            }
            return choices;
        }
    }
    private JsonNode? SelectedCatalogue => Backends[Engine]?["providers"] is JsonObject providers
        ? providers[Provider] : Backends[Engine];
    public IReadOnlyList<QuickChoice> Models => Values(SelectedCatalogue?["models"]);
    public IReadOnlyList<QuickChoice> Efforts => Values(SelectedCatalogue?["model_efforts"]?[Model]);
    private static IReadOnlyList<QuickChoice> Values(JsonNode? node) => node is JsonArray array
        ? array.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0)
            .Distinct().Select(x => new QuickChoice(x, x)).ToList() : [];
    public static string Text(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    public static bool Flag(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}

public sealed class HashiControlException(string code, string message, bool unknown = false)
    : Exception(message)
{
    public string Code { get; } = code;
    public bool OutcomeUnknown { get; } = unknown;
}

/// <summary>Only a client of HASHI's authenticated controls; never owns Agent settings.</summary>
public sealed class HashiControlClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string> _token;
    private readonly HashiIngressClient _identity;
    public HashiControlClient(HttpClient? http = null, Func<string>? token = null)
    {
        _ownsHttp = http == null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        _token = token ?? HashiIngressClient.ReadToken;
        _identity = new HashiIngressClient(_http, _token);
    }
    public async Task VerifyAsync(HashiInstanceBindingSnapshot binding, CancellationToken ct = default)
        => await _identity.VerifyTargetAsync(binding, ct);
    private static JsonObject? TryParseJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonNode.Parse(raw) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }
    private static string ErrorCodeForStatus(System.Net.HttpStatusCode status, JsonObject? data, string fallback)
    {
        var code = HashiQuickSnapshot.Text(data, "error_code");
        if (code.Length > 0) return code;
        return status switch
        {
            System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden => "agentpresence_auth_required",
            System.Net.HttpStatusCode.NotFound => "agentpresence_controls_unavailable",
            System.Net.HttpStatusCode.Conflict => "agentpresence_agent_unavailable",
            _ => fallback
        };
    }
    public async Task<DesktopTarget> ReadDesktopAsync(HashiInstanceBindingSnapshot binding, CancellationToken ct = default)
    {
        await VerifyAsync(binding, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, binding.BaseUrl
            + "/api/agentpresence/desktop-context?instance_id=" + Uri.EscapeDataString(binding.InstanceId));
        var token = (_token() ?? "").Trim();
        if (token.Length > 0) request.Headers.TryAddWithoutValidation("X-AP-Token", token);
        using var response = await _http.SendAsync(request, ct);
        var data = TryParseJsonObject(await response.Content.ReadAsStringAsync(ct));
        if (!response.IsSuccessStatusCode || data == null || !HashiQuickSnapshot.Flag(data, "ok")
            || data["desktop_context_version"]?.GetValue<int>() != 1
            || !string.Equals(HashiQuickSnapshot.Text(data, "instance_id"), binding.InstanceId, StringComparison.OrdinalIgnoreCase))
            throw new HashiControlException(
                ErrorCodeForStatus(response.StatusCode, data, "desktop_context_unavailable"),
                HashiQuickSnapshot.Text(data, "message"));
        return new(HashiQuickSnapshot.Text(data, "instance_id"), HashiQuickSnapshot.Text(data, "agent_id"),
            HashiQuickSnapshot.Text(data, "session_id"), data["context_generation"]!.GetValue<int>(), data["route_revision"]!.GetValue<int>());
    }
    public Task<HashiQuickSnapshot> ReadAsync(HashiInstanceBindingSnapshot binding, CancellationToken ct = default)
        => SendAsync(binding, null, ct);
    public async Task<HashiQuickSnapshot> ApplyAsync(HashiInstanceBindingSnapshot binding, HashiQuickSnapshot snapshot,
        string setting, string value, string provider = "", CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["instance_id"] = binding.InstanceId, ["agent_id"] = snapshot.AgentId,
            ["route_revision"] = snapshot.RouteRevision, ["configuration_version"] = snapshot.ConfigurationVersion,
            ["setting"] = setting, ["value"] = value, ["provider"] = provider,
            ["request_id"] = "hap-control-" + Guid.NewGuid().ToString("N"), ["ui_locale"] = Loc.Effective.ToString().ToLowerInvariant()
        };
        return await SendAsync(binding, body, ct);
    }
    private async Task<HashiQuickSnapshot> SendAsync(HashiInstanceBindingSnapshot binding, JsonObject? body, CancellationToken ct)
    {
        await VerifyAsync(binding, ct);
        var url = binding.BaseUrl + "/api/agentpresence/controls";
        if (body == null) url += "?instance_id=" + Uri.EscapeDataString(binding.InstanceId);
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
        var token = (_token() ?? "").Trim();
        if (token.Length > 0) request.Headers.TryAddWithoutValidation("X-AP-Token", token);
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var response = await _http.SendAsync(request, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new HashiControlException("agentpresence_controls_unavailable", "");
            var data = TryParseJsonObject(raw);
            if (!response.IsSuccessStatusCode || data == null || !HashiQuickSnapshot.Flag(data, "ok"))
            {
                var code = ErrorCodeForStatus(response.StatusCode, data,
                    body == null ? "hashi_unavailable" : "control_update_unconfirmed");
                throw new HashiControlException(code, HashiQuickSnapshot.Text(data, "message"));
            }
            if (data["controls_version"]?.GetValue<int>() != 1 ||
                !string.Equals(HashiQuickSnapshot.Text(data, "instance_id"), binding.InstanceId, StringComparison.OrdinalIgnoreCase))
                throw new HashiControlException("hashi_instance_mismatch", "");
            if (body != null && !HashiQuickSnapshot.Flag(data, "persisted"))
                throw new HashiControlException("control_persistence_unconfirmed", "", true);
            return new(data);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new HashiControlException(body == null ? "hashi_unavailable" : "control_outcome_unknown", "", body != null);
        }
    }
    public void Dispose() { _identity.Dispose(); if (_ownsHttp) _http.Dispose(); }
}
