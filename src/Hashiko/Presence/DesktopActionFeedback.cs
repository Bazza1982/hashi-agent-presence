namespace Hashiko.Presence;

/// <summary>Presentation only; receipts retain their existing admission semantics.</summary>
public static class DesktopActionFeedback
{
    private static readonly Dictionary<string, string> ServiceErrors = new(StringComparer.Ordinal)
    {
        ["live_provider_key_expired"] = "device.phone_key_expired",
        ["live_provider_key_invalid"] = "device.phone_key_invalid",
        ["live_credential_unavailable"] = "device.phone_credential_missing",
        ["live_provider_access_denied"] = "device.phone_access_denied",
        ["live_provider_authentication_failed"] = "device.phone_authentication_failed",
        ["live_provider_quota_exceeded"] = "device.phone_quota_exceeded",
        ["live_provider_rate_limited"] = "device.phone_rate_limited",
        ["live_provider_unavailable"] = "device.phone_provider_unavailable",
        ["live_provider_request_rejected"] = "device.phone_configuration_rejected",
        ["live_not_enabled"] = "device.phone_not_enabled",
        ["live_phone_configuration_unavailable"] = "device.phone_configuration_unavailable",
        ["live_phone_configuration_invalid"] = "device.phone_configuration_unavailable",
        ["live_phone_configuration_changed"] = "device.phone_configuration_changed",
        ["live_read_failed"] = "device.phone_status_unavailable",
    };

    public static string SafeCode(string? code) => code is { Length: > 0 and <= 160 } &&
        (ServiceErrors.ContainsKey(code) || new[] { "desktop_", "workbench_", "phone_", "call_", "hashi_", "agentpresence_" }
            .Any(prefix => code.StartsWith(prefix, StringComparison.Ordinal))) &&
        code.All(c => char.IsAsciiLetterOrDigit(c) || "_.:-".Contains(c)) ? code : "desktop_operation_failed";

    public static string Message(string? code, bool dispatched = false)
    {
        var safe = SafeCode(code);
        return Loc.T(ServiceErrors.TryGetValue(safe, out var key) ? key : safe switch
        {
            "desktop_intent_expired" => dispatched ? "device.desktop_not_ready" : "device.desktop_no_receiver",
            "workbench_launcher_required" => "device.desktop_launcher_missing",
            "desktop_bridge_ambiguous" or "desktop_connection_ambiguous" => "device.desktop_ambiguous",
            "desktop_bridge_unavailable_or_ambiguous" => "device.desktop_no_receiver",
            "desktop_context_timeout" => "device.desktop_context_timeout",
            "desktop_target_changed" or "desktop_connection_changed" or "desktop_call_changed" => "device.desktop_target_changed",
            "desktop_call_unavailable" or "desktop_phone_unavailable" => "device.desktop_not_ready",
            "desktop_intent_cancelled" => "device.desktop_cancelled",
            "desktop_outcome_unknown" => "device.desktop_failed",
            "agentpresence_auth_required" => "quick.error.agentpresence_auth_required",
            "agentpresence_agent_unavailable" or "agentpresence_agent_unconfigured" => "quick.error.agentpresence_agent_unconfigured",
            "hashi_unavailable" => "quick.error.hashi_unavailable",
            "hashi_binding_required" => "quick.error.hashi_binding_required",
            _ => "device.desktop_error"
        });
    }
}
