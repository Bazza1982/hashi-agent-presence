using System.Globalization;

namespace Hashiko.Presence;

public sealed record CaptionSnapshot(
    DesktopTarget Target, string CaptionId, long Sequence, string Speaker,
    string Phase, string Text, string Source = "text", string CallId = "", string SpeechId = "");

/// <summary>One disposable public caption. Canonical text and playback remain with their owners.</summary>
public sealed class CaptionProjection
{
    public const int MaxTextLength = 262144;
    private readonly Dictionary<string, long> _sequences = new();
    private string _dismissed = "";
    private DesktopTarget? _target;
    public string Producer { get; private set; } = "";
    public bool WorkbenchOwned { get; private set; }
    public CaptionSnapshot? Current { get; private set; }
    public bool Visible { get; private set; }
    public bool Following { get; private set; } = true;
    public int PageIndex { get; private set; }
    public string[] Pages { get; private set; } = Array.Empty<string>();
    public string PageText => Pages.Length == 0 ? "" : Pages[Math.Clamp(PageIndex, 0, Pages.Length - 1)];
    public string FullText => Current?.Text ?? "";

    public static bool SameTarget(DesktopTarget? a, DesktopTarget? b) =>
        a != null && b != null &&
        string.Equals(a.InstanceId, b.InstanceId, StringComparison.OrdinalIgnoreCase) &&
        a.AgentId == b.AgentId && a.SessionId == b.SessionId &&
        a.ContextGeneration == b.ContextGeneration && a.RouteRevision == b.RouteRevision;

    public static void Validate(CaptionSnapshot value)
    {
        static bool Id(string? text, bool optional = false) =>
            optional && string.IsNullOrEmpty(text) ||
            text is { Length: > 0 and <= 160 } &&
            text.All(c => char.IsAsciiLetterOrDigit(c) || "_.:-".Contains(c));
        if (value == null) throw new ArgumentException("caption_required");
        var t = value.Target;
        if (t == null || !Id(t.InstanceId) || !Id(t.AgentId) || !Id(t.SessionId) ||
            t.ContextGeneration < 1 || t.RouteRevision < 0 ||
            !Id(value.CaptionId) || value.Sequence < 1 ||
            value.Speaker is not ("user" or "assistant") ||
            value.Phase is not ("draft" or "preparing" or "playing" or "final" or "ended" or "interrupted") ||
            value.Source is not ("text" or "phone" or "call" or "voice") ||
            value.Text == null || value.Text.Length > MaxTextLength ||
            !Id(value.CallId, true) || !Id(value.SpeechId, true) ||
            value.Source is "phone" or "call" && string.IsNullOrEmpty(value.CallId))
            throw new ArgumentException("caption_invalid");
    }

    public void Bind(DesktopTarget expected)
    {
        if (SameTarget(_target, expected)) return;
        _target = expected;
        // Sequences belong to the authenticated target, not the producer's lifetime.
        _sequences.Clear();
        Current = null; Producer = ""; WorkbenchOwned = false; Visible = false;
        _dismissed = ""; Following = true; PageIndex = 0; Pages = Array.Empty<string>();
    }

    public bool Apply(string producer, CaptionSnapshot value, DesktopTarget expected, bool desktop = false)
    {
        Validate(value);
        if (string.IsNullOrEmpty(producer) || !SameTarget(value.Target, expected)) return false;
        Bind(expected);
        if (_sequences.TryGetValue(producer, out var sequence) && value.Sequence <= sequence) return false;
        _sequences[producer] = value.Sequence;
        // Bound producer count: a new authenticated desktop replaces an expired one.
        if (_sequences.Count > 32)
            foreach (var key in _sequences.Keys.Where(k => k != producer).Take(_sequences.Count - 32).ToArray())
                _sequences.Remove(key);
        var sameCaption = Producer == producer && Current?.CaptionId == value.CaptionId;
        if (value.Phase is "ended" or "interrupted" && !sameCaption) return false;
        if (!sameCaption) { if (Current?.CaptionId != value.CaptionId) _dismissed = ""; Following = true; PageIndex = 0; }
        Current = value; Producer = producer; WorkbenchOwned = desktop;
        Pages = Paginate(value.Text);
        if (Following) PageIndex = Math.Max(0, Pages.Length - 1);
        else PageIndex = Math.Clamp(PageIndex, 0, Math.Max(0, Pages.Length - 1));
        Visible = value.Phase is not ("ended" or "interrupted") &&
            value.Text.Length > 0 && _dismissed != value.CaptionId;
        return true;
    }

    public void BindSpeech(string producer, string captionId, string speechId)
    {
        if (Producer == producer && Current?.CaptionId == captionId && Current.Source == "voice")
            Current = Current with { SpeechId = speechId };
    }
    public void SpeechState(string speechId, bool playing)
    {
        if (Current?.Source != "voice" || Current.SpeechId != speechId || speechId.Length == 0) return;
        Current = Current with { Phase = playing ? "playing" : "final" };
    }

    public void Close()
    {
        if (Current != null) _dismissed = Current.CaptionId;
        Visible = false;
    }

    public void ProducerLost(string producer)
    {
        if (Producer != producer) return;
        Close();
    }

    public void Review(int direction)
    {
        Following = false;
        PageIndex = Math.Clamp(PageIndex + Math.Sign(direction), 0, Math.Max(0, Pages.Length - 1));
    }

    public void Follow()
    {
        Following = true; PageIndex = Math.Max(0, Pages.Length - 1);
    }

    public static string[] Paginate(string text, int pageElements = 420)
    {
        if (pageElements < 1) throw new ArgumentOutOfRangeException(nameof(pageElements));
        if (text.Length == 0) return Array.Empty<string>();
        var indices = StringInfo.ParseCombiningCharacters(text);
        var pages = new List<string>();
        for (var index = 0; index < indices.Length; index += pageElements)
        {
            var start = indices[index];
            var end = index + pageElements < indices.Length ? indices[index + pageElements] : text.Length;
            pages.Add(text[start..end]);
        }
        return pages.ToArray();
    }
}
