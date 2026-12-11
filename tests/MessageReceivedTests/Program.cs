using Hashiko.Api;
using Hashiko.Presence;

var count = 0;
void Check(bool ok, string why) { if (!ok) throw new Exception(why); count++; }
void Reject(Action action, string code)
{
    try { action(); throw new Exception("Expected rejection: " + code); }
    catch (ApiException ex) { Check(ex.Code == code, code); }
}
var receiver = new HashiMessageReceiver();
var calls = 0;
HashiMessageResult Present() { calls++; return new("started", "message_received"); }
Reject(() => receiver.Receive("", "HASHI3", "r1", Present), "instance_mismatch");
Reject(() => receiver.Receive("HASHI3", "HASHI4", "r1", Present), "instance_mismatch");
Reject(() => receiver.Receive("HASHI3", "HASHI3", "", Present), "bad_request");
Reject(() => receiver.Receive("HASHI3", "HASHI3", "bad\nrequest", Present), "bad_request");
Reject(() => receiver.Receive("HASHI3", "HASHI3", new string('r', 257), Present), "bad_request");
Check(calls == 0, "Rejected notifications must not dispatch");
var first = receiver.Receive("HASHI3", "hashi3", "r1", Present);
Check(first.Action == "started" && first.EventId == "message_received", "First request dispatches");
Check(receiver.Receive("HASHI3", "HASHI3", "r1", Present).Action == "duplicate" && calls == 1,
    "Transport retry must not replay");
Check(receiver.Receive("HASHI2", "HASHI2", "r1", Present).Action == "started" && calls == 2,
    "Request identity is instance scoped");
var busy = receiver.Receive("HASHI3", "HASHI3", "r2", () => new("busy"));
Check(busy.Action == "busy", "Busy outcome recorded");
Check(receiver.Receive("HASHI3", "HASHI3", "r2", Present).Action == "duplicate" && calls == 2,
    "Busy notification must not become stale playback on retry");
for (var i = 0; i < HashiMessageReceiver.Capacity; i++)
    receiver.Receive("HASHI3", "HASHI3", "bounded-" + i, () => new("paused"));
Check(receiver.Receive("HASHI3", "HASHI3", "r1", Present).Action == "started",
    "Receipt memory is bounded");
Console.WriteLine($"Message received policy: {count} assertions passed");
