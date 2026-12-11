using Hashiko.Presence;

static void Expect(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static CallAnimationLifecycle HeldCall()
{
    var lifecycle = new CallAnimationLifecycle();
    Expect(lifecycle.BeginIncoming("day"), "incoming Call was rejected from idle");
    Expect(!lifecycle.DepartureCompleted(), "active Call returned after departure");
    Expect(lifecycle.Stage == CallAnimationStage.Away, "departure did not reach Away");
    return lifecycle;
}

// Early hang-up cannot stop departure; it arms the return at the hold frame.
var early = new CallAnimationLifecycle();
Expect(early.BeginIncoming("day"), "early: incoming rejected");
Expect(early.EndCall() == CallEndDisposition.DeferredUntilDepartureCompletes,
    "early: hang-up was not deferred");
Expect(early.Stage == CallAnimationStage.Leaving, "early: departure was interrupted");
Expect(early.DepartureCompleted(), "early: return was not armed after departure");
Expect(early.Stage == CallAnimationStage.Returning, "early: return did not start");
Expect(early.FinishReturn() && early.Stage == CallAnimationStage.Idle,
    "early: return did not clean up");

// A normal held Call returns immediately after hang-up.
var normal = HeldCall();
Expect(normal.EndCall() == CallEndDisposition.StartReturn, "normal: return not requested");
Expect(normal.Stage == CallAnimationStage.Returning, "normal: return stage missing");
Expect(normal.FinishReturn(), "normal: return completion ignored");

// A newer Call may replace a return, but stale return completion must not end
// the new non-interruptible departure.
var reentry = HeldCall();
Expect(reentry.EndCall() == CallEndDisposition.StartReturn, "reentry: return not started");
Expect(reentry.BeginIncoming("day"), "reentry: incoming rejected during return");
Expect(reentry.Stage == CallAnimationStage.Leaving, "reentry: departure did not replace return");
Expect(!reentry.FinishReturn(), "reentry: stale return completion reset the new Call");
Expect(reentry.Stage == CallAnimationStage.Leaving, "reentry: new departure was interrupted");

// A voice-message reply may replace only the return presentation.
var voice = HeldCall();
Expect(voice.EndCall() == CallEndDisposition.StartReturn, "voice: return not started");
Expect(voice.FinishReturn(), "voice: return was not interruptible");
Expect(voice.Stage == CallAnimationStage.Idle, "voice: interrupted return left stale state");

// Duplicate Call starts remain blocked while leaving or away.
var busy = new CallAnimationLifecycle();
Expect(busy.BeginIncoming("night"), "busy: first incoming rejected");
Expect(!busy.BeginIncoming("night"), "busy: duplicate accepted while leaving");
busy.DepartureCompleted();
Expect(!busy.BeginIncoming("night"), "busy: duplicate accepted while away");

Console.WriteLine("Call animation state tests: PASS");
