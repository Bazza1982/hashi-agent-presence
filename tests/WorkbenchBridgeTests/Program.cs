using Hashiko.Presence;
using System.Text.Json;

internal static class Program
{
    private static int count;
    private static void Expect(bool value, string why) { count++; if (!value) throw new Exception(why); }
    private static async Task Reject(Func<Task> run, string why)
    { try { await run(); } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { count++; return; } throw new Exception(why); }
    private static async Task Main(string[] args)
    {
        var clock = DateTimeOffset.UtcNow;
        var target = new DesktopTarget("TEST", "agent", "ses_primary", 2, 3);
        using var bridge = new WorkbenchBridge(() => clock);
        using var cancel = new CancellationTokenSource();
        var waiting = bridge.PollAsync(new("wb1", ["TEST"]), cancel.Token);
        Expect(bridge.Available("TEST") && !bridge.Available("OTHER"), "exact instance routing");
        var intent = new DesktopIntent("request1", "start_phone", target, clock.AddSeconds(20));
        var outcome = bridge.RequestAsync(intent);
        var duplicate = bridge.RequestAsync(intent);
        var delivered = await waiting;
        Expect(delivered == intent, "a waiting receiver gets the immutable intent");
        await Reject(async () => { await bridge.RequestAsync(intent with { Action = "start_call" }); }, "reused id must not change operations");
        await Reject(() => { bridge.Complete(new("request1", "other", "accepted")); return Task.CompletedTask; }, "other bridge cannot complete");
        var media = new DesktopMedia("TEST", "agent", "ses_primary", 2, "call1", "phone", "active", true, false);
        bridge.Complete(new("request1", "wb1", "accepted", Media: media));
        Expect((await outcome).Result == "accepted" && (await duplicate).Result == "accepted", "duplicates share one delivery result");
        Expect(bridge.MediaFor("TEST")?.Media.CallId == "call1", "receipt carries owner projection atomically");
        bridge.Complete(new("request1", "wb1", "accepted", Media: media));
        await Reject(() => { bridge.Complete(new("request1", "wb1", "accepted", Media: media with { Active = false })); return Task.CompletedTask; },
            "a conflicting duplicate receipt cannot rewrite completed media state");
        Expect(bridge.MediaFor("TEST")?.Media.Active == true, "duplicate conflict leaves original media intact");
        var anotherWait = bridge.PollAsync(new("wb1", ["TEST"], media), cancel.Token);
        Expect(!anotherWait.IsCompleted, "completed delivery is never replayed on next poll");
        bridge.Update(new("wb1", ["TEST"], media with { Active = false, Phase = "ended" }));
        Expect(bridge.MediaFor("TEST")?.Media.Active == false, "only owner projection ends media occupancy");
        var second = bridge.PollAsync(new("wb2", ["TEST"]), cancel.Token);
        Expect(!bridge.Available("TEST"), "two profiles are ambiguous, never pick one");
        await Reject(async () => { await bridge.RequestAsync(intent with { RequestId = "r2" }); }, "ambiguous profiles reject new work");
        await Reject(async () => { await bridge.RequestAsync(intent with { RequestId = "r3", ExpiresAt = clock }); }, "expired work never dispatches");
        await Reject(async () => { await bridge.RequestAsync(intent with { RequestId = "r4", Action = "hangup" }); }, "hangup requires exact call identity");
        clock = clock.AddSeconds(26);
        Expect(!bridge.Available("TEST"), "missing heartbeat disables capabilities");
        Expect(await anotherWait == null && await second == null, "expired leases release their held polls");
        using var cancelledCold = new WorkbenchBridge(() => clock);
        var cancelledIntent = intent with { RequestId = "cancel-before-claim", ExpiresAt = clock.AddSeconds(20) };
        var cancelledResult = cancelledCold.RequestAsync(cancelledIntent, waitForBridge: true);
        Expect(cancelledCold.CanCancelUnclaimed(cancelledIntent.RequestId) && cancelledCold.CancelUnclaimed(cancelledIntent.RequestId), "unclaimed cold intent can cancel before media admission");
        Expect((await cancelledResult).ErrorCode == "desktop_intent_cancelled", "cancel is a known no-admission receipt");
        var cancelledPoll = cancelledCold.PollAsync(new("cancelled-late", ["TEST"]));
        Expect(!cancelledPoll.IsCompleted, "later desktop startup cannot receive cancelled cold work");
        Expect((await cancelledCold.RequestAsync(cancelledIntent, waitForBridge: true)).ErrorCode == "desktop_intent_cancelled", "duplicate request cannot revive cancelled work");
        cancelledCold.Dispose(); await cancelledPoll;
        using var cold = new WorkbenchBridge(() => clock);
        var queuedIntent = intent with { RequestId = "cold", ExpiresAt = clock.AddSeconds(20) };
        var queued = cold.RequestAsync(queuedIntent, waitForBridge: true);
        Expect(!queued.IsCompleted, "explicit cold launch may wait for the chosen app");
        var coldPoll = cold.PollAsync(new("cold-wb", ["TEST"]));
        Expect(await coldPoll == queuedIntent, "cold app receives the same intent after registration");
        Expect(!cold.CanCancelUnclaimed(queuedIntent.RequestId) && !cold.CancelUnclaimed(queuedIntent.RequestId), "claimed work cannot be falsely acknowledged as cancelled");
        cold.Complete(new("cold", "cold-wb", "opened"));
        Expect((await queued).Result == "opened", "cold delivery completes only from the real receiver");
        var view = new DesktopMediaView { NavigationTarget = target, DialTarget = target };
        view.Update([new("owner", media)], _ => "owner");
        Expect(view.CallTarget == target && view.ControlBridgeId == "owner", "call controls pin their admitted target and profile");
        view.NavigationTarget = target with { SessionId = "different_primary" };
        view.Update([new("owner", media)], _ => "owner");
        Expect(view.CallTarget == target, "opening another conversation must not retarget hangup");
        view.Update([], _ => "");
        Expect(view.CaptureBusy && view.Call?.Active == true, "lost telemetry cannot claim released media");
        view.Update([new("replacement", media with { Active = false, Phase = "ended" })], _ => "replacement");
        Expect(!view.CaptureBusy && view.Call == null, "a confirmed same-call terminal projection releases occupancy");
        var foreign = new DesktopMediaView { NavigationTarget = target };
        foreign.Update([new("foreign", media with { AgentId = "other" })], _ => "foreign");
        Expect(foreign.CaptureBusy && foreign.Call == null, "foreign microphone use blocks capture without granting call controls");
        foreign.Update([new("foreign", media with { AgentId = "other", Active = false, Phase = "ended" })], _ => "foreign");
        Expect(!foreign.CaptureBusy, "the foreign owner can confirm release without changing the AP target");
        using var pinned = new WorkbenchBridge(() => clock);
        var ownerPoll = pinned.PollAsync(new("pinned", ["TEST"], media));
        var otherPoll = pinned.PollAsync(new("second", ["TEST"]));
        var hangupIntent = intent with { RequestId = "pinned-end", Action = "hangup", CallId = "call1", ExpiresAt = clock.AddSeconds(20) };
        var ending = pinned.RequestAsync(hangupIntent, bridgeId: "pinned");
        Expect((await ownerPoll)?.CallId == "call1" && !otherPoll.IsCompleted, "ambiguous discovery cannot reroute a known call control");
        pinned.Complete(new("pinned-end", "pinned", "accepted"));
        Expect((await ending).Result == "accepted", "the original profile alone acknowledges its pinned control");
        pinned.Dispose(); await otherPoll;
        var encoded = JsonSerializer.Serialize(intent, WorkbenchBridge.Json);
        Expect(encoded.Contains("\"request_id\"") && encoded.Contains("\"context_generation\""), "wire uses the cross-client typed schema");
        var decoded = JsonSerializer.Deserialize<DesktopIntent>(encoded, WorkbenchBridge.Json);
        Expect(decoded == intent, "C# wire target is lossless");
        var receiptClock = DateTimeOffset.UtcNow;
        using var receipts = new WorkbenchBridge(() => receiptClock);
        var receiptPoll = receipts.PollAsync(new("receipt-wb", ["TEST"]));
        var receiptIntent = intent with { RequestId = "late-safe", ExpiresAt = receiptClock.AddSeconds(20) };
        var receiptPending = receipts.RequestAsync(receiptIntent);
        await receiptPoll;
        receiptClock = receiptClock.AddMilliseconds(20500);
        receipts.Complete(new("late-safe", "receipt-wb", "failed", "desktop_intent_expired"));
        Expect((await receiptPending).ErrorCode == "desktop_intent_expired",
            "a bound no-admission receipt just after dispatch expiry remains a known failure");
        using var neverDispatch = new WorkbenchBridge(() => receiptClock);
        var coldExpired = neverDispatch.RequestAsync(intent with { RequestId = "late-cold",
            ExpiresAt = receiptClock.AddSeconds(20) }, waitForBridge: true);
        receiptClock = receiptClock.AddSeconds(21);
        var latePoll = neverDispatch.PollAsync(new("late-arrival", ["TEST"]));
        Expect(!latePoll.IsCompleted, "receipt grace must never dispatch an expired cold intent");
        neverDispatch.Dispose();
        await latePoll;
        try { await coldExpired; } catch (OperationCanceledException) { }
        using var recovery = new WorkbenchBridge(() => clock);
        var poll = recovery.PollAsync(new("wb3", ["TEST"]));
        var pending = recovery.RequestAsync(intent with { RequestId = "r5", ExpiresAt = clock.AddSeconds(10) });
        await poll;
        clock = clock.AddSeconds(14);
        _ = recovery.Available("TEST");
        Expect((await pending).ErrorCode == "desktop_outcome_unknown", "dispatched timeout never becomes successful dialing");
        using var unclaimed = new WorkbenchBridge(() => clock);
        var noReceiver = unclaimed.RequestAsync(intent with { RequestId = "no-receiver",
            ExpiresAt = clock.AddSeconds(5) }, waitForBridge: true);
        clock = clock.AddSeconds(9); _ = unclaimed.Available("TEST");
        var notDelivered = await noReceiver;
        Expect(notDelivered.ErrorCode == "desktop_intent_expired" && notDelivered.BridgeId.Length == 0,
            "a missing desktop is a known no-admission failure");
        var uncertainReceipt = await pending;
        foreach (var language in new[] { "zh", "en", "ja" })
        {
            Hashiko.Loc.Initialize(language);
            var missing = DesktopActionFeedback.Message(notDelivered.ErrorCode);
            var unknown = DesktopActionFeedback.Message(uncertainReceipt.ErrorCode);
            Expect(DesktopActionFeedback.Message("desktop_intent_expired", dispatched: true) != missing,
                "a bound readiness expiry must not be misreported as an absent Workbench: " + language);
            Expect(missing != unknown && missing.Contains("Workbench"),
                "a missing desktop must explain the receiver failure instead of uncertain call admission: " + language);
            Expect(!missing.StartsWith("device.") && !unknown.StartsWith("device."),
                "both failure states must be localized: " + language);
            Expect(DesktopActionFeedback.Message("private_secret=do-not-show").Contains("do-not-show") == false,
                "unknown errors must never echo raw private diagnostics");
        }
        Hashiko.Loc.Initialize("zh");
        Expect(DesktopActionFeedback.Message(notDelivered.ErrorCode).Contains("未发起"),
            "the known missing receiver must tell the user that no call was started");
        using var unavailableService = new WorkbenchBridge(() => clock);
        var unavailablePoll = unavailableService.PollAsync(new("service-wb", ["TEST"]));
        var serviceIntent = intent with { RequestId = "expired-service", ExpiresAt = clock.AddSeconds(20) };
        var serviceOutcome = unavailableService.RequestAsync(serviceIntent);
        await unavailablePoll;
        unavailableService.Complete(new("expired-service", "service-wb", "failed", "live_provider_key_expired"));
        var serviceReceipt = await serviceOutcome;
        Expect(serviceReceipt.ErrorCode == "live_provider_key_expired",
            "the typed provider cause must survive the real desktop delivery receipt");
        foreach (var language in new[] { "zh", "en", "ja" })
        {
            Hashiko.Loc.Initialize(language);
            var expired = DesktopActionFeedback.Message(serviceReceipt.ErrorCode, dispatched: true);
            Expect(DesktopActionFeedback.SafeCode(serviceReceipt.ErrorCode) == serviceReceipt.ErrorCode,
                "known safe Phone causes must not be replaced by desktop_operation_failed");
            Expect(expired != DesktopActionFeedback.Message("desktop_operation_failed"),
                "the user must see a specific cause instead of an unexplained generic failure");
            Expect(expired != DesktopActionFeedback.Message("live_credential_unavailable"),
                "expired credentials and missing credentials have different explanations");
            Expect(DesktopActionFeedback.SafeCode("live_private_secret_do_not_echo") == "desktop_operation_failed",
                "unrecognised live codes must not leak raw diagnostic fields into logs");
        }
        Hashiko.Loc.Initialize("zh");
        Expect(DesktopActionFeedback.Message("live_provider_key_expired").Contains("过期"),
            "Chinese Phone feedback must explain that the key expired");
        // F29: opening Workbench is local. While HASHI is unreachable the only target
        // available is the last one this instance used, and it must never be reused for
        // another instance or presented as a verified read.
        var cachedTarget = new DesktopTarget("TEST", "agent", "ses_primary", 2, 3);
        Expect(WorkbenchBridge.ReusableOpenTarget(cachedTarget, "test") == cachedTarget,
            "an offline open reuses the cached target of the same instance");
        Expect(WorkbenchBridge.ReusableOpenTarget(cachedTarget, "OTHER") == null,
            "another instance's conversation is never navigated from a cached target");
        Expect(WorkbenchBridge.ReusableOpenTarget(null, "TEST") == null,
            "no cached target means the app opens without a navigation claim");
        using var offlineOpen = new WorkbenchBridge(() => clock);
        var offlinePoll = offlineOpen.PollAsync(new("offline-wb", ["TEST"]));
        var offlineIntent = new DesktopIntent("offline-open", "open_workbench",
            WorkbenchBridge.ReusableOpenTarget(cachedTarget, "TEST")!, clock.AddSeconds(20));
        var offlineOutcome = offlineOpen.RequestAsync(offlineIntent, waitForBridge: true);
        Expect(await offlinePoll == offlineIntent, "a running offline Workbench receives the local open");
        offlineOpen.Complete(new("offline-open", "offline-wb", "opened"));
        Expect((await offlineOutcome).Result == "opened", "the local open is acknowledged without remote verification");
        count += DesktopCallPresentationChecks.Run();
        Console.WriteLine($"PASS: {count} Workbench delivery/fence/expiry/presentation assertions");
        if (args.Length == 2 && args[0] == "--wire") await WireProbe.Run(args[1]);
    }
}
