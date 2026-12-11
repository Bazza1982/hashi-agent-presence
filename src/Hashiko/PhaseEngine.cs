using System;

namespace Hashiko;

public enum Phase { Day, Night, Sunset, Sunrise, Simple }

public class PhaseEngine
{
    public Phase Current { get; set; } = Phase.Day;
    public bool SimpleMode { get; set; }
    private Phase? _override;

    public bool HasOverride => _override.HasValue;
    public Phase OverridePhase => _override ?? Phase.Day;
    public Phase Effective => SimpleMode ? Phase.Simple : _override ?? Current;

    /// <summary>
    /// True while the user is watching a manual preview (tray › preview).
    /// A preview is a sticky, explicit choice: the one-second schedule tick
    /// must never cancel it. Only "back to auto" (EndPreview) leaves it.
    /// </summary>
    public bool IsPreviewing { get; private set; }

    public void SetOverride(Phase? p)
    {
        CheckMode(p);
        _override = p;
    }

    private void CheckMode(Phase? p)
    {
        if (p.HasValue && (SimpleMode != (p == Phase.Simple)))
            throw new InvalidOperationException("The scene does not belong to this pack mode");
    }

    /// <summary>Start (or move) a sticky manual preview.</summary>
    public void BeginPreview(Phase p)
    {
        CheckMode(p);
        _override = p;
        IsPreviewing = true;
    }

    /// <summary>Leave preview mode; the day/night schedule takes over again.</summary>
    public void EndPreview()
    {
        _override = null;
        IsPreviewing = false;
    }

    public Phase InitialFor(DateTime now, TimeSpan dayStart, TimeSpan nightStart)
    {
        if (SimpleMode) return Phase.Simple;
        var t = now.TimeOfDay;
        if (t >= nightStart) return Phase.Night;
        if (t >= dayStart) return Phase.Day;
        return Phase.Night;
    }

    public void Tick(DateTime now, TimeSpan dayStart, TimeSpan nightStart, out bool changed)
    {
        changed = false;
        if (SimpleMode)
        {
            changed = Current != Phase.Simple;
            Current = Phase.Simple;
            return;
        }

        // A manual preview holds the scene (day / night / sunset) until the
        // user picks "back to auto". The old code re-derived the natural
        // phase here and cleared the override on the very next tick, which is
        // why every preview lasted a fraction of a second.
        if (IsPreviewing) return;

        if (_override.HasValue)
        {
            var natural = InitialFor(now, dayStart, nightStart);
            if (natural != _override.Value)
            {
                _override = null;
                Current = natural;
                changed = true;
            }
            return;
        }

        var t = now.TimeOfDay;
        if (t >= nightStart)
        {
            if (Current == Phase.Day)
            {
                Current = Phase.Sunset;
                changed = true;
            }
        }
        else if (t >= dayStart)
        {
            if (Current == Phase.Night || Current == Phase.Sunset)
            {
                Current = Current == Phase.Night ? Phase.Sunrise : Phase.Day;
                changed = true;
            }
        }
        else
        {
            if (Current != Phase.Night)
            {
                Current = Phase.Night;
                changed = true;
            }
        }
    }

    public void SunriseCompleted()
    {
        if (IsPreviewing) return;
        if (!_override.HasValue && Current == Phase.Sunrise) Current = Phase.Day;
    }

    public void SunsetCompleted()
    {
        if (IsPreviewing) return;
        if (!_override.HasValue && Current == Phase.Sunset) Current = Phase.Night;
    }
}
