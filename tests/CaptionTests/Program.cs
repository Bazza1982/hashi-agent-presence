using Hashiko.Presence;

var count = 0;
void Check(bool condition, string reason) { if (!condition) throw new Exception(reason); count++; }
var target = new DesktopTarget("HASHI6", "test_agent", "session_main", 3, 7);
CaptionSnapshot Event(string id, long sequence, string text, string phase = "final") =>
    new(target, id, sequence, "assistant", phase, text);
var state = new CaptionProjection();
Check(state.Apply("desktop1", Event("reply1", 1, "draft", "draft"), target), "first draft accepted");
Check(state.Visible && state.FullText == "draft", "draft visible as draft");
Check(state.Apply("desktop1", Event("reply1", 2, "corrected"), target), "final replaces draft");
Check(state.FullText == "corrected", "snapshot is not appended as a delta");
Check(!state.Apply("desktop1", Event("reply1", 1, "stale"), target), "old sequence ignored");
state.Close();
Check(!state.Visible && state.FullText == "corrected", "close hides without destroying content");
state.Apply("desktop1", Event("reply1", 3, "later draft"), target);
Check(!state.Visible, "close suppresses later deltas for same reply");
state.Apply("desktop1", Event("reply2", 4, "new reply", "preparing"), target);
Check(state.Visible && state.Current?.Phase == "preparing", "new reply visible without claiming playback");
Check(!state.Apply("desktop1", Event("reply1", 5, "", "ended"), target), "old end must not hide a different reply");
Check(state.Visible && state.Current?.CaptionId == "reply2", "old terminal event leaves current reply alone");
state.Apply("desktop1", Event("reply2", 6, "spoken", "playing"), target);
Check(state.Current?.Phase == "playing", "actual playing receipt is projected");
state.Apply("desktop1", Event("reply2", 7, "", "ended"), target);
Check(!state.Visible, "matching end hides caption");
var stale = target with { ContextGeneration = 2 };
Check(!state.Apply("desktop1", new(stale,"old",8,"assistant","final","wrong"), target), "old generation rejected");
Check(!state.Apply("desktop1", Event("reply3",8,"wrong"), target with { SessionId = "other" }), "other Session rejected");
var longText = string.Concat(Enumerable.Repeat("中🙂e\u0301日本語\n", 10000));
Check(state.Apply("desktop1", Event("long",9,longText),target), "long multilingual reply accepted");
Check(state.Pages.Length > 50 && string.Concat(state.Pages) == longText, "paging retains complete reply");
Check(state.Pages.All(p => !char.IsHighSurrogate(p[^1])), "page does not split surrogate pair");
state.Review(-1); var reviewedPage = state.PageIndex;
state.Apply("desktop1", Event("long",10,longText + "追加"),target);
Check(!state.Following && state.PageIndex == reviewedPage, "new text does not steal review position");
state.Follow();
Check(state.Following && state.PageIndex == state.Pages.Length - 1, "back to current follows new content");
state.ProducerLost("other");
Check(state.Visible, "another producer disconnect does not hide this caption");
state.ProducerLost("desktop1");
Check(!state.Visible, "producer loss hides current caption");
state.Apply("desktop1",Event("long",11,longText),target);
Check(!state.Visible, "reconnect cannot resurrect dismissed current caption");
var newer = target with { ContextGeneration = 4 };
state.Bind(newer);
Check(!state.Visible && state.Current == null, "new generation clears old presentation");
var invalidRejected = false;
try { CaptionProjection.Validate(new(target,"private",12,"system","final","private")); }
catch (ArgumentException) { invalidRejected = true; }
Check(invalidRejected, "private/non-public speaker is refused");
Console.WriteLine($"PASS: {count} caption state assertions");
var voice = new CaptionProjection();
voice.Apply("hashi:one",new(target,"speech:one",1,"assistant","preparing","spoken text","voice"),target);
voice.BindSpeech("hashi:one","speech:wrong","speak#old");
Check(voice.Current?.SpeechId == "", "wrong caption cannot bind current output");
voice.BindSpeech("hashi:one","speech:one","speak#1");
voice.SpeechState("speak#old",true);
Check(voice.Current?.Phase == "preparing", "late audio cannot claim current playback");
voice.SpeechState("speak#1",true);
Check(voice.Current?.Phase == "playing", "actual matching player clock advances caption");
voice.Close();voice.SpeechState("speak#1",false);
Check(!voice.Visible && voice.FullText == "spoken text", "stop retains text and does not reopen closed captions");
Console.WriteLine($"PASS: {count} total caption state assertions");
var scopes = new CaptionProjection();
Check(scopes.Apply("same-producer", new(target,"before-switch",400,"assistant","final","old scope"), target),
    "old primary establishes a high sequence");
var primary = target with { SessionId = "new_primary", ContextGeneration = 1 };
Check(scopes.Apply("same-producer", new(primary,"after-switch",1,"assistant","final","new primary"), primary),
    "new primary accepts a lower producer sequence");
Check(!scopes.Apply("same-producer", new(primary,"after-switch",1,"assistant","final","duplicate"), primary),
    "same-scope duplicates remain rejected");
Check(!scopes.Apply("same-producer", new(target,"late-old",900,"assistant","final","stale"), primary),
    "old primary cannot overwrite the current authenticated scope");
Check(scopes.Apply("same-producer", new(primary,"after-switch",2,"assistant","final","next"), primary),
    "a rejected old scope cannot poison the new sequence");
var generation = primary with { ContextGeneration = 2 };
Check(scopes.Apply("same-producer", new(generation,"new-context",1,"assistant","final","new context"), generation),
    "new context generation accepts a lower producer sequence");
Check(!scopes.Apply("same-producer", new(primary,"late-context",999,"assistant","final","stale"), generation),
    "old context is still rejected after a sequence reset");
Check(scopes.Apply("same-producer", new(generation,"new-context",2,"assistant","final","current"), generation),
    "current context continues after rejecting a late old event");
var route = generation with { RouteRevision = 8 };
Check(scopes.Apply("same-producer", new(route,"new-route",1,"assistant","final","new route"), route),
    "a new authenticated route has its own sequence scope");

// Exercise the actual host refresh with the real bridge lease model, without
// starting unrelated windows, media, or the separately tested context reader.
var clock = DateTimeOffset.UtcNow;
using var bridge = new WorkbenchBridge(() => clock);
var projection = new CaptionProjection();
var host = (CompanionCore)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CompanionCore));
const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
typeof(CompanionCore).GetField("_captions", fields)!.SetValue(host, projection);
typeof(CompanionCore).GetField("_captionDisposed", fields)!.SetValue(host, true);
typeof(CompanionCore).GetField("<DesktopBridge>k__BackingField", fields)!.SetValue(host, bridge);
var refresh = typeof(CompanionCore).GetMethod("RefreshCaptionProducer", fields)!;
long nativeSequence = 0;
foreach (var producer in new[] { "native:HASHI6", "hashi:standalone" })
{
    _ = bridge.PollAsync(new("wb-owner", ["HASHI6"]));
    Check(projection.Apply(producer, new(target,"native-reply",++nativeSequence,"assistant","final","native text"), target),
        "native reply is admitted independently of Workbench");
    refresh.Invoke(host, null);
    Check(projection.Visible, "Workbench refresh must not close native Presence captions");
    clock = clock.AddSeconds(26);
    refresh.Invoke(host, null);
    Check(projection.Visible, "Workbench disconnection must not close native Presence captions");
}
_ = bridge.PollAsync(new("wb-owner", ["HASHI6"]));
Check(projection.Apply("wb-owner", new(target,"desktop-reply",1,"assistant","final","desktop text"), target, desktop: true),
    "Workbench-owned reply records its authenticated bridge dependency");
refresh.Invoke(host, null);
Check(projection.Visible, "a live matching Workbench bridge preserves its captions");
clock = clock.AddSeconds(26);
refresh.Invoke(host, null);
Check(!projection.Visible, "losing the owning Workbench bridge closes only its own captions");
projection.Apply("wb-owner", new(target,"desktop-next",2,"assistant","final","current"), target, desktop: true);
_ = bridge.PollAsync(new("replacement", ["HASHI6"]));
refresh.Invoke(host, null);
Check(!projection.Visible, "a different Workbench profile cannot keep the previous owner's captions alive");
Console.WriteLine($"PASS: {count} total scoped caption and host-refresh assertions");
