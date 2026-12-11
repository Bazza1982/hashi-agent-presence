namespace Hashiko.Presence;

/// <summary>The visual stages owned by one semantic Call lifecycle.</summary>
internal enum CallAnimationStage
{
    Idle,
    Leaving,
    Away,
    Returning
}

/// <summary>What the host must do after accepting a semantic hang-up.</summary>
internal enum CallEndDisposition
{
    None,
    DeferredUntilDepartureCompletes,
    StartReturn
}

/// <summary>
/// Pure Call animation state.  Leaving is deliberately non-interruptible;
/// Returning is presentation-only and may be replaced by a newer Call or a
/// voice-message reply.
/// </summary>
internal sealed class CallAnimationLifecycle
{
    public CallAnimationStage Stage { get; private set; } = CallAnimationStage.Idle;
    public string? Phase { get; private set; }
    public bool CallActive { get; private set; }

    public bool DepartureLocked => Stage == CallAnimationStage.Leaving;
    public bool ReturnPlaying => Stage == CallAnimationStage.Returning;
    public bool VisualActive => Stage != CallAnimationStage.Idle;
    public bool CanAcceptIncoming => Stage is CallAnimationStage.Idle or CallAnimationStage.Returning;

    public bool BeginIncoming(string phase)
    {
        if (!CanAcceptIncoming || string.IsNullOrWhiteSpace(phase)) return false;
        Phase = phase;
        CallActive = true;
        Stage = CallAnimationStage.Leaving;
        return true;
    }

    public CallEndDisposition EndCall()
    {
        if (!CallActive) return CallEndDisposition.None;
        CallActive = false;
        if (Stage == CallAnimationStage.Leaving)
            return CallEndDisposition.DeferredUntilDepartureCompletes;
        if (Stage == CallAnimationStage.Away)
        {
            Stage = CallAnimationStage.Returning;
            return CallEndDisposition.StartReturn;
        }
        return CallEndDisposition.None;
    }

    /// <summary>
    /// Called only when the departure clip reaches its end-hold frame.  True
    /// means hang-up already arrived and the return must start now.
    /// </summary>
    public bool DepartureCompleted()
    {
        if (Stage != CallAnimationStage.Leaving) return false;
        if (CallActive)
        {
            Stage = CallAnimationStage.Away;
            return false;
        }
        Stage = CallAnimationStage.Returning;
        return true;
    }

    /// <summary>Force a held Call to return (tray/API/watchdog).</summary>
    public bool RequestReturn()
    {
        if (Stage == CallAnimationStage.Leaving)
        {
            CallActive = false;
            return false;
        }
        if (Stage != CallAnimationStage.Away) return false;
        CallActive = false;
        Stage = CallAnimationStage.Returning;
        return true;
    }

    /// <summary>
    /// Adopt an already-held legacy/generic Call event into the semantic
    /// lifecycle before its return clip starts.
    /// </summary>
    public bool BeginReturn(string phase)
    {
        if (Stage == CallAnimationStage.Returning) return true;
        if (Stage != CallAnimationStage.Idle || string.IsNullOrWhiteSpace(phase)) return false;
        Phase = phase;
        CallActive = false;
        Stage = CallAnimationStage.Returning;
        return true;
    }

    public bool FinishReturn()
    {
        if (Stage != CallAnimationStage.Returning) return false;
        Reset();
        return true;
    }

    public void Reset()
    {
        Stage = CallAnimationStage.Idle;
        Phase = null;
        CallActive = false;
    }
}
