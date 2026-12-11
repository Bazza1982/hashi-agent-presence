using System.Net;
using System.Net.Http;
using System.Text;
using Hashiko.Presence;

static class Program
{
    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task Main(string[] args)
    {
        if (args.Length == 5 && args[0] == "--cross-stack")
        {
            var target = HashiInstanceBindingSnapshot.Create("TEST", args[1]);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            using var client = new HashiIngressClient(http, () => "");
            var scope = new SafeVoiceDraftScope(target, args[3], int.Parse(args[4]));
            var kept = await client.DecideVoiceAsync(target,
                new HashiVoiceConfirmation(args[2], "synthetic transcript", args[3], int.Parse(args[4]), ""),
                "keep", "cross-stack");
            Expect(kept.Kept && kept.RequestId.Length == 0, "keep unexpectedly submitted a Run");
            using (var switched = await http.PostAsync(args[1] + "/fixture/switch", null))
                switched.EnsureSuccessStatusCode();
            try
            {
                await client.SendTextAsync(target, "edited draft", "cross-stack-draft", draftScope: scope);
                throw new InvalidOperationException("a changed session accepted the draft");
            }
            catch (HashiIngressException ex)
            {
                Expect(ex.Code == "agentpresence_draft_session_changed", "wrong changed-session result");
            }
            using (var restored = await http.PostAsync(args[1] + "/fixture/restore", null))
                restored.EnsureSuccessStatusCode();
            var sent = await client.SendTextAsync(target, "edited draft", "cross-stack-draft", draftScope: scope);
            Expect(sent.RequestId == "req-ap-text", "original session did not accept explicit send");
            Console.WriteLine("Cross-stack Safe Voice: keep, changed-session rejection, explicit send PASS");
            return;
        }
        if (args.Contains("--live-scan"))
        {
            var cands = HashiInstanceDiscovery.DefaultCandidateUrls("http://127.0.0.1:18804");
            Console.WriteLine("Candidates: " + string.Join(", ", cands));
            using var discovery = new HashiInstanceDiscovery();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var found = await discovery.ScanAsync("http://127.0.0.1:18804");
            sw.Stop();
            Console.WriteLine($"Scan elapsed: {sw.ElapsedMilliseconds} ms, found={found.Count}");
            foreach (var item in found)
                Console.WriteLine($"  {item.InstanceId} | {item.BaseUrl} | {item.Status} | agent={item.AgentName} | count={item.AgentsCount} | {item.FormatSummary()}");
            var pick = HashiInstanceDiscovery.SelectAutoConnectTarget(
                found, HashiInstanceBindingSnapshot.Create("HASHI3", "http://127.0.0.1:18804"));
            Console.WriteLine($"Auto-connect pick: {(pick == null ? "<none>" : pick.InstanceId + " -> " + pick.BaseUrl)}");
            return;
        }
        Expect(
            HashiInstanceBindingSnapshot.TryCreate(
                "hashi3", "http://127.0.0.1:18804", out var binding),
            "valid loopback binding was rejected");
        Expect(binding.InstanceId == "HASHI3", "instance id was not canonicalized");
        Expect(
            !HashiInstanceBindingSnapshot.TryCreate(
                "HASHI3", "https://example.com", out _),
            "remote/non-HTTP binding was accepted");
        Expect(
            !HashiInstanceBindingSnapshot.TryCreate("HASHI3", "", out _),
            "partial binding was accepted");

        var handler = new RecordingHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"instance_id\":\"HASHI3\",\"agents\":[\"agent1\"]}",
                    Encoding.UTF8,
                    "application/json")
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"request_id\":\"req-1\",\"session_id\":\"ses-1\",\"run_id\":\"run-1\"}",
                    Encoding.UTF8,
                    "application/json")
            });
        using (var http = new HttpClient(handler))
        using (var client = new HashiIngressClient(http, () => new string('a', 32)))
        {
            var receipt = await client.SendTextAsync(binding, "hello", "interaction-1");
            Expect(receipt.RequestId == "req-1", "request receipt was not parsed");
            Expect(handler.Requests.Count == 2, "health and one write were not the only requests");
            Expect(handler.Requests[0].Method == HttpMethod.Get, "health was not checked first");
            Expect(handler.Requests[1].Method == HttpMethod.Post, "message was not posted");
            Expect(handler.Requests.All(r => r.Token == new string('a', 32)),
                "AP token header was missing");
            Expect(handler.Requests[1].Body.Contains("\"source\":\"agentpresence\""),
                "reserved source was not declared");
            Expect(handler.Requests[1].Body.Contains("\"instance_id\":\"HASHI3\""),
                "instance binding was not sent");
            Expect(!handler.Requests[1].Body.Contains("\"agent\":"),
                "AP attempted to select the HASHI Agent");
        }

        var voiceHandler = new RecordingHandler(
            Health("HASHI3"),
            Json(HttpStatusCode.OK,
                "{\"ok\":true,\"accepted\":false,\"confirmation_required\":true," +
                "\"voice_confirmation\":{\"version\":1,\"pending_id\":\"voice-ap-1\"," +
                "\"state\":\"pending_confirmation\",\"transcript\":\"review these words\"," +
                "\"session_id\":\"ses-ap\",\"context_generation\":2," +
                "\"expires_at\":\"2026-10-21T06:00:00Z\"}}"),
            Health("HASHI3"),
            Json(HttpStatusCode.OK,
                "{\"ok\":true,\"accepted\":true,\"state\":\"confirmed\"," +
                "\"request_id\":\"req-ap-confirmed\",\"session_id\":\"ses-ap\"}"));
        using (var http = new HttpClient(voiceHandler))
        using (var client = new HashiIngressClient(http, () => new string('c', 32)))
        {
            var pending = await client.SendVoiceAsync(
                binding, new byte[64], "interaction-voice");
            Expect(pending.VoiceConfirmation?.PendingId == "voice-ap-1",
                "Safe Voice confirmation was not parsed");
            Expect(pending.VoiceConfirmation?.Transcript == "review these words",
                "Safe Voice transcript was not exposed for review");
            var confirmed = await client.DecideVoiceAsync(
                binding, pending.VoiceConfirmation!, "confirm", "interaction-voice");
            Expect(confirmed.RequestId == "req-ap-confirmed",
                "confirmed voice receipt was not parsed");
            Expect(voiceHandler.Requests.Count == 4,
                "voice confirmation did not use two exact health/write pairs");
            Expect(voiceHandler.Requests[3].Url.EndsWith(
                "/api/agentpresence/voice-decision", StringComparison.Ordinal),
                "voice decision used the wrong endpoint");
            Expect(voiceHandler.Requests[3].Body.Contains(
                "\"pending_id\":\"voice-ap-1\""),
                "voice decision omitted the pending id");
            Expect(voiceHandler.Requests[3].Body.Contains("\"decision\":\"confirm\""),
                "voice decision omitted the explicit decision");
            Expect(!voiceHandler.Requests[3].Body.Contains("\"agent\":"),
                "AP attempted to select the HASHI Agent during confirmation");
        }

        var keepHandler = new RecordingHandler(
            Health("HASHI3"),
            Json(HttpStatusCode.OK,
                "{\"ok\":true,\"accepted\":false,\"state\":\"draft\",\"session_id\":\"ses-ap\",\"context_generation\":2}"));
        using (var http = new HttpClient(keepHandler))
        using (var client = new HashiIngressClient(http, () => new string('c', 32)))
        {
            var pending = new HashiVoiceConfirmation("voice-ap-1", "review these words", "ses-ap", 2, "");
            var kept = await client.DecideVoiceAsync(binding, pending, "keep", "interaction-voice");
            Expect(kept.Kept && !kept.Discarded && kept.RequestId.Length == 0 && kept.SessionId == "ses-ap",
                "keeping a transcript must not be treated as sent or discarded");
            Expect(keepHandler.Requests.Count == 2 && keepHandler.Requests[1].Body.Contains("\"decision\":\"keep\""),
                "keep must be a single explicit Safe Voice decision");
        }

        var wrongDraftHandler = new RecordingHandler(
            Health("HASHI3"),
            Json(HttpStatusCode.OK,
                "{\"ok\":true,\"accepted\":false,\"state\":\"draft\",\"session_id\":\"other\",\"context_generation\":2}"));
        using (var http = new HttpClient(wrongDraftHandler))
        using (var client = new HashiIngressClient(http, () => new string('c', 32)))
        {
            try
            {
                await client.DecideVoiceAsync(binding,
                    new HashiVoiceConfirmation("voice-ap-1", "text", "ses-ap", 2, ""),
                    "keep", "interaction-voice");
                throw new InvalidOperationException("wrong session draft was accepted");
            }
            catch (HashiIngressException ex)
            {
                Expect(ex.Code == "voice_confirmation_receipt_invalid", "wrong draft receipt error");
            }
        }

        var scopedTextHandler = new RecordingHandler(
            Health("HASHI3"),
            Json(HttpStatusCode.OK, "{\"request_id\":\"req-scoped\",\"session_id\":\"ses-ap\"}"));
        using (var http = new HttpClient(scopedTextHandler))
        using (var client = new HashiIngressClient(http, () => new string('c', 32)))
        {
            var scope = new SafeVoiceDraftScope(binding, "ses-ap", 2);
            await client.SendTextAsync(binding, "edited draft", "draft-id", draftScope: scope);
            Expect(scopedTextHandler.Requests[1].Url.EndsWith("/api/agentpresence/draft", StringComparison.Ordinal) &&
                scopedTextHandler.Requests[1].Body.Contains("\"expected_session_id\":\"ses-ap\"") &&
                scopedTextHandler.Requests[1].Body.Contains("\"expected_context_generation\":2"),
                "sending a saved draft must use the scope-enforcing endpoint");
        }
        var oldServerHandler = new RecordingHandler(Health("HASHI3"), Json(HttpStatusCode.NotFound, "{}"));
        using (var http = new HttpClient(oldServerHandler))
        using (var client = new HashiIngressClient(http, () => new string('c', 32)))
        {
            try
            {
                await client.SendTextAsync(binding, "draft", "draft-id",
                    draftScope: new SafeVoiceDraftScope(binding, "ses-ap", 2));
                throw new InvalidOperationException("old server accepted a scoped draft");
            }
            catch (HashiIngressException ex)
            {
                Expect(ex.Code == "agentpresence_draft_not_supported",
                    "an older server must explain why the draft cannot be sent");
            }
            Expect(oldServerHandler.Requests.Count == 2 &&
                oldServerHandler.Requests[1].Url.EndsWith("/api/agentpresence/draft", StringComparison.Ordinal),
                "an unsupported server must not fall back to unscoped chat");
        }

        var rejectionHandler = new RecordingHandler(
            Health("HASHI3"),
            Json(HttpStatusCode.Conflict,
                "{\"ok\":false,\"accepted\":false," +
                "\"error_code\":\"voice_confirmation_registration_failed\"," +
                "\"error\":\"The transcript could not be registered\"}"));
        using (var http = new HttpClient(rejectionHandler))
        using (var client = new HashiIngressClient(http, () => new string('d', 32)))
        {
            try
            {
                await client.SendVoiceAsync(binding, new byte[64], "interaction-rejected");
                throw new InvalidOperationException("voice registration failure was accepted");
            }
            catch (HashiIngressException ex)
            {
                Expect(ex.Code == "voice_confirmation_registration_failed",
                    "specific HASHI voice error code was hidden");
                Expect(ex.Message == "The transcript could not be registered",
                    "specific HASHI voice error message was hidden");
                Expect(!ex.OutcomeUnknown,
                    "an explicit pre-admission rejection was marked uncertain");
            }
        }

        var mismatchHandler = new RecordingHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"instance_id\":\"HASHI4\",\"agents\":[\"agent1\"]}",
                    Encoding.UTF8,
                    "application/json")
            });
        using (var http = new HttpClient(mismatchHandler))
        using (var client = new HashiIngressClient(http, () => new string('b', 32)))
        {
            try
            {
                await client.SendTextAsync(binding, "must not send", "interaction-2");
                throw new InvalidOperationException("instance mismatch was accepted");
            }
            catch (HashiIngressException ex)
            {
                Expect(ex.Code == "hashi_instance_mismatch", "wrong mismatch error code");
            }
            Expect(mismatchHandler.Requests.Count == 1,
                "write occurred after the instance mismatch");
        }

        await DiscoveryAndControlErrorsAsync();

        Console.WriteLine("HASHI ingress tests: PASS");
    }

    private static async Task DiscoveryAndControlErrorsAsync()
    {
        var routedHandler = new RoutingHandler(request =>
        {
            var uri = request.RequestUri!.ToString();
            if (uri == "http://127.0.0.1:18810/api/health")
                return Json(HttpStatusCode.OK, "{\"instance_id\":\"HASHI6\",\"workbench_port\":18810,\"agents\":[\"hashiko\"],\"runtime\":{\"platform_abi\":\".cp312-win_amd64.pyd\"}}");
            if (uri == "http://127.0.0.1:18810/api/agentpresence/controls?instance_id=HASHI6")
                return Json(HttpStatusCode.OK, "{\"ok\":true,\"controls_version\":1,\"instance_id\":\"HASHI6\",\"agent_id\":\"hashiko\",\"online\":true,\"agents\":[{\"id\":\"hashiko\",\"name\":\"Hashiko\",\"available\":true}]}");
            if (uri == "http://127.0.0.1:18806/api/health")
                return Json(HttpStatusCode.OK, "{\"instance_id\":\"HASHI4\",\"workbench_port\":18806,\"agents\":[\"lily\"],\"runtime\":{\"platform_abi\":\".cp312-win_amd64.pyd\"}}");
            if (uri == "http://127.0.0.1:18806/api/agentpresence/controls?instance_id=HASHI4")
                return Json(HttpStatusCode.OK, "{\"ok\":true,\"controls_version\":1,\"instance_id\":\"HASHI4\",\"agent_id\":\"\",\"online\":false,\"agents\":[{\"id\":\"lily\",\"name\":\"Lily\",\"available\":true}]}");
            if (uri == "http://127.0.0.1:19555/api/health")
                return Json(HttpStatusCode.OK, "{\"instance_id\":\"HASHI1\",\"workbench_port\":19555,\"agents\":[\"sunny\"],\"runtime\":{\"platform_abi\":\"cpython-312-x86_64-linux-gnu\"}}");
            if (uri == "http://127.0.0.1:19555/api/agentpresence/controls?instance_id=HASHI1")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (uri == "http://127.0.0.1:18806/api/agentpresence/desktop-context?instance_id=HASHI4")
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            if (uri == "http://127.0.0.1:19555/api/chat")
                return Json(HttpStatusCode.OK, "{\"request_id\":\"req-wsl-1\",\"session_id\":\"ses-1\",\"run_id\":\"run-1\"}");
            if (uri == "http://127.0.0.1:18899/api/health")
                return Json(HttpStatusCode.OK, "{\"service\":\"other\"}");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using (var http = new HttpClient(routedHandler))
        using (var discovery = new HashiInstanceDiscovery(
            http,
            () => "",
            (_, _) => new[]
            {
                "http://127.0.0.1:19555",
                "http://127.0.0.1:18806",
                "http://127.0.0.1:18810",
                "http://127.0.0.1:18899"
            }))
        {
            var found = await discovery.ScanAsync();
            Expect(found.Count == 3, "discovery must find all HASHI instances including custom/WSL ports without AP token");
            Expect(found[0].InstanceId == "HASHI6" && found[0].Status == HashiDiscoveryStatus.Ready && found[0].Environment == "Windows",
                "Ready Windows instance must rank first");
            Expect(found[1].InstanceId == "HASHI4" && found[1].Status == HashiDiscoveryStatus.NeedsAgent && found[1].AgentsCount == 1,
                "Instance without AP default agent must stay listed as NeedsAgent");
            Expect(found[2].InstanceId == "HASHI1" && found[2].Status == HashiDiscoveryStatus.Reachable && found[2].Environment == "WSL" && found[2].Port == 19555,
                "WSL instance on custom port without controls must stay listed as Reachable");

            var deadSaved = HashiInstanceBindingSnapshot.Create("HASHI3", "http://127.0.0.1:18804");
            var picked = HashiInstanceDiscovery.SelectAutoConnectTarget(found, deadSaved);
            Expect(picked?.InstanceId == "HASHI6", "dead saved binding must auto-switch to best live instance");

            var liveSaved = HashiInstanceBindingSnapshot.Create("HASHI4", "http://127.0.0.1:18806");
            Expect(HashiInstanceDiscovery.SelectAutoConnectTarget(found, liveSaved) == null,
                "live current binding must not be overridden");

            var needsAgentOnly = HashiInstanceDiscovery.SelectAutoConnectTarget(new[] { found[1] }, HashiInstanceBindingSnapshot.Empty);
            Expect(needsAgentOnly?.InstanceId == "HASHI4",
                "instance without default agent must still auto-connect");

            var reachableOnly = HashiInstanceDiscovery.SelectAutoConnectTarget(new[] { found[2] }, HashiInstanceBindingSnapshot.Empty);
            Expect(reachableOnly?.InstanceId == "HASHI1",
                "healthy /api/health instance without controls must still auto-connect");

            var movedPort = HashiInstanceBindingSnapshot.Create("HASHI1", "http://127.0.0.1:18800");
            Expect(HashiInstanceDiscovery.SelectAutoConnectTarget(new[] { found[2] }, movedPort)?.BaseUrl == "http://127.0.0.1:19555",
                "same instance ID on a different loopback port must be treated as distinct target");
        }

        using (var http = new HttpClient(routedHandler))
        using (var client = new HashiIngressClient(http, () => ""))
        {
            var wslBinding = HashiInstanceBindingSnapshot.Create("HASHI1", "http://127.0.0.1:19555");
            var receipt = await client.SendTextAsync(wslBinding, "hello without token", "interaction-wsl-1");
            Expect(receipt.RequestId == "req-wsl-1", "loopback text submission must succeed without AP token");
        }

        using (var http = new HttpClient(routedHandler))
        using (var control = new HashiControlClient(http, () => ""))
        {
            try
            {
                await control.ReadAsync(HashiInstanceBindingSnapshot.Create("HASHI1", "http://127.0.0.1:19555"));
                throw new InvalidOperationException("404 controls succeeded");
            }
            catch (HashiControlException ex)
            {
                Expect(ex.Code == "agentpresence_controls_unavailable", "404 controls response must not masquerade as hashi_unavailable");
            }

            try
            {
                await control.ReadDesktopAsync(HashiInstanceBindingSnapshot.Create("HASHI4", "http://127.0.0.1:18806"));
                throw new InvalidOperationException("409 desktop context succeeded");
            }
            catch (HashiControlException ex)
            {
                Expect(ex.Code == "agentpresence_agent_unavailable", "empty 409 desktop-context response must preserve missing-agent error");
            }
        }
    }

    private static HttpResponseMessage Health(string instanceId) =>
        Json(HttpStatusCode.OK,
            $"{{\"instance_id\":\"{instanceId}\",\"agents\":[\"agent1\"]}}");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}

sealed record RecordedRequest(HttpMethod Method, string Url, string Token, string Body);

sealed class RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}

sealed class RecordingHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> _responses = new(responses);
    public List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content == null
            ? ""
            : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new RecordedRequest(
            request.Method,
            request.RequestUri?.ToString() ?? "",
            request.Headers.TryGetValues("X-AP-Token", out var values)
                ? values.SingleOrDefault() ?? "" : "",
            body));
        if (_responses.Count == 0)
            throw new InvalidOperationException("unexpected HTTP request");
        return _responses.Dequeue();
    }
}
