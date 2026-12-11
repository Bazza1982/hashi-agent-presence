using System;

namespace Hashiko.Presence;

/// <summary>
/// The three Desktop Companion (DC) forms. They are mutually exclusive:
///   Full — the DC occupies the whole screen (behind the icon layer).
///   Half — the DC occupies the right majority of the screen, leaving the
///          left side as a normal, operable desktop.
///   Pet  — a small floating window that also acts as the interaction surface.
/// </summary>
public enum CompanionForm
{
    Full,
    Half,
    Pet
}

public static class CompanionFormInfo
{
    /// <summary>Localized short name (tray status, balloons).</summary>
    public static string Label(this CompanionForm f) => f switch
    {
        CompanionForm.Full => Loc.T("form.short.full"),
        CompanionForm.Half => Loc.T("form.short.half"),
        CompanionForm.Pet => Loc.T("form.short.pet"),
        _ => f.ToString()
    };

    public static CompanionForm Parse(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "full" => CompanionForm.Full,
        "half" => CompanionForm.Half,
        "pet" => CompanionForm.Pet,
        _ => CompanionForm.Full
    };
}
