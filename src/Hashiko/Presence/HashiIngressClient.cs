using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Hashiko.Api;

namespace Hashiko.Presence;

/// <summary>
/// One fail-closed AP ingress target. Agent Presence owns only the singular
/// HASHI instance choice; the selected HASHI instance owns Agent routing.
/// </summary>
public sealed record HashiInstanceBindingSnapshot(string InstanceId, string BaseUrl)
{
    private static readonly Regex InstancePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

    public static HashiInstanceBindingSnapshot Empty { get; } = new("", "");
    public bool IsConfigured => InstanceId.Length > 0 && BaseUrl.Length > 0;

    public static bool TryCreate(string? instanceId, string? baseUrl,
        out HashiInstanceBindingSnapshot binding)
    {
        var instance = (instanceId ?? "").Trim();
        var endpoint = (baseUrl ?? "").Trim();
        if (instance.Length == 0 && endpoint.Length == 0)
        {
            binding = Empty;
            return true;
        }
        if (!InstancePattern.IsMatch(instance) ||
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            !IPAddress.TryParse(uri.Host, out var address) || !IPAddress.IsLoopback(address) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            (uri.AbsolutePath != "/" && uri.AbsolutePath.Length > 0))
        {
            binding = Empty;
            return false;
        }
        binding = new HashiInstanceBindingSnapshot(
            instance.ToUpperInvariant(),
            uri.GetLeftPart(UriPartial.Authority).TrimEnd('/'));
        return true;
    }

    public static HashiInstanceBindingSnapshot Create(string? instanceId, string? baseUrl)
    {
        if (!TryCreate(instanceId, baseUrl, out var binding))
            throw new ArgumentException(
                "instance_id and base_url must form one loopback HASHI binding");
        return binding;
    }

    public static HashiInstanceBindingSnapshot FromSettings(AppSettings settings) =>
        TryCreate(settings.HashiInstanceId, settings.HashiBaseUrl, out var binding)
            ? binding : Empty;
}

public sealed record HashiIngressReceipt(
    string InteractionId,
    string RequestId,
    string SessionId,
    string RunId,
    HashiVoiceConfirmation? VoiceConfirmation = null,
    bool Discarded = false,
    bool Kept = false,
    int ContextGeneration = 0);

public sealed record HashiVoiceConfirmation(
    string PendingId,
    string Transcript,
    string SessionId,
    int ContextGeneration,
    string ExpiresAt);

public sealed class HashiIngressException : Exception
{
    public string Code { get; }
    public bool OutcomeUnknown { get; }

    public HashiIngressException(string code, string message, bool outcomeUnknown = false,
        Exception? inner = null) : base(message, inner)
    {
        Code = code;
        OutcomeUnknown = outcomeUnknown;
    }
}

/// <summary>
/// Typed AP -> HASHI Backend API client.  Every submission first verifies the
/// exact instance identity. HASHI resolves its own configured default Agent.
/// A write is attempted once; an ambiguous timeout is never replayed.
/// </summary>
public sealed class HashiIngressClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string> _tokenProvider;

    public HashiIngressClient(HttpClient? httpClient = null, Func<string>? tokenProvider = null)
    {
        _ownsHttp = httpClient == null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _tokenProvider = tokenProvider ?? ReadToken;
    }

    internal static string ReadToken()
    {
        try { return File.ReadAllText(ApiServer.TokenFilePath).Trim(); }
        catch { return ""; }
    }

    private HttpRequestMessage Request(HttpMethod method, string url)
    {
        var token = (_tokenProvider() ?? "").Trim();
        var request = new HttpRequestMessage(method, url);
        if (token.Length > 0)
            request.Headers.TryAddWithoutValidation("X-AP-Token", token);
        request.Headers.UserAgent.ParseAdd("agent-presence/1");
        return request;
    }

    internal async Task VerifyTargetAsync(HashiInstanceBindingSnapshot binding,
        CancellationToken cancellationToken)
    {
        if (!binding.IsConfigured)
            throw new HashiIngressException("hashi_binding_required",
                "No HASHI instance is configured");
        using var request = Request(HttpMethod.Get, binding.BaseUrl + "/api/health");
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new HashiIngressException("hashi_unavailable",
                "The bound HASHI instance is unavailable", false, ex);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new HashiIngressException("hashi_unavailable",
                    $"HASHI health returned HTTP {(int)response.StatusCode}");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            var actual = root.TryGetProperty("instance_id", out var instanceValue)
                ? instanceValue.GetString() ?? "" : "";
            if (!string.Equals(actual, binding.InstanceId, StringComparison.OrdinalIgnoreCase))
                throw new HashiIngressException("hashi_instance_mismatch",
                    $"Expected {binding.InstanceId}, received {actual}");
        }
    }

    public async Task<HashiIngressReceipt> SendTextAsync(HashiInstanceBindingSnapshot binding,
        string text, string interactionId, CancellationToken cancellationToken = default,
        SafeVoiceDraftScope? draftScope = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new HashiIngressException("message_empty", "Text message is empty");
        await VerifyTargetAsync(binding, cancellationToken);
        var endpoint = draftScope == null ? "/api/chat" : "/api/agentpresence/draft";
        using var request = Request(HttpMethod.Post, binding.BaseUrl + endpoint);
        var payload = new Dictionary<string, object?>
        {
            ["text"] = text.Trim(),
            ["source"] = "agentpresence",
            ["surface"] = "agentpresence",
            ["client_id"] = "default",
            ["instance_id"] = binding.InstanceId,
            ["idempotency_key"] = "agentpresence:" + interactionId
        };
        if (draftScope != null)
        {
            if (draftScope.Binding != binding)
                throw new HashiIngressException("agentpresence_draft_session_changed",
                    "The draft belongs to another HASHI instance");
            payload["expected_session_id"] = draftScope.SessionId;
            payload["expected_context_generation"] = draftScope.ContextGeneration;
        }
        request.Content = JsonContent.Create(payload);
        return await SendOnceAsync(request, interactionId, cancellationToken);
    }

    public async Task<HashiIngressReceipt> SendVoiceAsync(HashiInstanceBindingSnapshot binding,
        byte[] wavBytes, string interactionId, CancellationToken cancellationToken = default)
    {
        if (wavBytes == null || wavBytes.Length <= 44)
            throw new HashiIngressException("recording_empty", "Voice recording is empty");
        await VerifyTargetAsync(binding, cancellationToken);
        using var request = Request(HttpMethod.Post, binding.BaseUrl + "/api/chat");
        using var form = new MultipartFormDataContent();
        AddField(form, "source", "agentpresence");
        AddField(form, "surface", "agentpresence");
        AddField(form, "client_id", "default");
        AddField(form, "instance_id", binding.InstanceId);
        AddField(form, "media_type", "voice");
        AddField(form, "idempotency_key", "agentpresence:" + interactionId);
        var audio = new ByteArrayContent(wavBytes);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "files", "voice.wav");
        request.Content = form;
        return await SendOnceAsync(request, interactionId, cancellationToken);
    }

    public async Task<HashiIngressReceipt> DecideVoiceAsync(
        HashiInstanceBindingSnapshot binding,
        HashiVoiceConfirmation confirmation,
        string decision,
        string interactionId,
        CancellationToken cancellationToken = default)
    {
        if (confirmation == null || string.IsNullOrWhiteSpace(confirmation.PendingId) ||
            decision is not ("confirm" or "discard" or "keep"))
            throw new HashiIngressException("voice_confirmation_request_invalid",
                "The Safe Voice decision is invalid");
        await VerifyTargetAsync(binding, cancellationToken);
        using var request = Request(HttpMethod.Post,
            binding.BaseUrl + "/api/agentpresence/voice-decision");
        request.Content = JsonContent.Create(new Dictionary<string, object?>
        {
            ["source"] = "agentpresence",
            ["surface"] = "agentpresence",
            ["instance_id"] = binding.InstanceId,
            ["pending_id"] = confirmation.PendingId,
            ["decision"] = decision
        });
        var receipt = await SendOnceAsync(request, interactionId, cancellationToken, allowDraftReceipt: decision == "keep");
        if (decision == "keep" && (!receipt.Kept || receipt.SessionId != confirmation.SessionId ||
            receipt.ContextGeneration != confirmation.ContextGeneration))
            throw new HashiIngressException("voice_confirmation_receipt_invalid",
                "HASHI did not confirm the draft's original session", true);
        if (decision == "discard" && !receipt.Discarded)
            throw new HashiIngressException("voice_confirmation_receipt_invalid",
                "HASHI did not confirm the discard", true);
        if (decision == "confirm" && (receipt.Discarded || receipt.Kept || receipt.RequestId.Length == 0))
            throw new HashiIngressException("voice_confirmation_receipt_invalid",
                "HASHI did not confirm the submission", true);
        return receipt;
    }

    private static void AddField(MultipartFormDataContent form, string key, string value) =>
        form.Add(new StringContent(value), key);

    private async Task<HashiIngressReceipt> SendOnceAsync(HttpRequestMessage request,
        string interactionId, CancellationToken cancellationToken, bool allowDraftReceipt = false)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new HashiIngressException("request_outcome_unknown",
                "HASHI may have accepted the message; it will not be retried", true, ex);
        }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NotFound &&
                    request.RequestUri?.AbsolutePath == "/api/agentpresence/draft")
                    throw new HashiIngressException("agentpresence_draft_not_supported",
                        "This HASHI version cannot verify the draft destination");
                var failure = ErrorDetail(body);
                throw new HashiIngressException(failure.Code, failure.Message,
                    failure.OutcomeUnknown);
            }
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                var confirmation = ParseVoiceConfirmation(root);
                var state = Property(root, "state");
                var requestId = Property(root, "request_id");
                var kept = allowDraftReceipt && state == "draft" && requestId.Length == 0 &&
                    root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True &&
                    root.TryGetProperty("accepted", out var accepted) && accepted.ValueKind == JsonValueKind.False;
                if (confirmation == null && requestId.Length == 0 && state != "discarded" && !kept)
                    throw new HashiIngressException("hashi_response_invalid",
                        "HASHI returned no delivery or confirmation receipt", true);
                return new HashiIngressReceipt(
                    interactionId,
                    requestId,
                    Property(root, "session_id"),
                    Property(root, "run_id"),
                    confirmation,
                    state == "discarded",
                    kept,
                    root.TryGetProperty("context_generation", out var contextGeneration) &&
                        contextGeneration.TryGetInt32(out var generation) ? generation : 0);
            }
            catch (HashiIngressException) { throw; }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new HashiIngressException("hashi_response_invalid",
                    "HASHI returned an invalid delivery receipt", true, ex);
            }
        }
    }

    private static string Property(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static HashiVoiceConfirmation? ParseVoiceConfirmation(JsonElement root)
    {
        if (!root.TryGetProperty("voice_confirmation", out var value) ||
            value.ValueKind != JsonValueKind.Object)
            return null;
        var pendingId = Property(value, "pending_id");
        var transcript = Property(value, "transcript");
        var sessionId = Property(value, "session_id");
        var expiresAt = Property(value, "expires_at");
        if (pendingId.Length == 0 || transcript.Length == 0 || sessionId.Length == 0 ||
            !value.TryGetProperty("context_generation", out var generationValue) ||
            !generationValue.TryGetInt32(out var generation) || generation < 1)
            throw new HashiIngressException("hashi_response_invalid",
                "HASHI returned an invalid Safe Voice confirmation", true);
        return new HashiVoiceConfirmation(
            pendingId, transcript, sessionId, generation, expiresAt);
    }

    private static (string Code, string Message, bool OutcomeUnknown) ErrorDetail(string body)
    {
        var code = "hashi_rejected";
        var message = "HASHI rejected the message";
        var outcomeUnknown = false;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("error_code", out var codeValue) &&
                codeValue.ValueKind == JsonValueKind.String)
                code = codeValue.GetString() ?? code;
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String)
                    message = error.GetString() ?? message;
                else if (error.ValueKind == JsonValueKind.Object)
                {
                    if (error.TryGetProperty("code", out codeValue) &&
                        codeValue.ValueKind == JsonValueKind.String)
                        code = codeValue.GetString() ?? code;
                    if (error.TryGetProperty("message", out var messageValue) &&
                        messageValue.ValueKind == JsonValueKind.String)
                        message = messageValue.GetString() ?? message;
                }
            }
            if (root.TryGetProperty("accepted", out var accepted))
                outcomeUnknown = accepted.ValueKind != JsonValueKind.False;
        }
        catch { }
        outcomeUnknown |= code.EndsWith("outcome_unknown", StringComparison.Ordinal);
        return (code, message, outcomeUnknown);
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
