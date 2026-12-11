using System.Text.Json;
using Hashiko.Packs;

var checks = 0;
void Expect(double actual, double expected, string label)
{
    checks++;
    if (actual != expected) throw new Exception(label + ": " + actual + " != " + expected);
}
var context = new AgentContext();
Expect(context.SpeakAudioLeadForPhase("day"), 0, "missing voice");
context.Voice = JsonSerializer.Deserialize<VoiceFile>(
    """{"speak":{"day":{"loop_from":5.75,"audio_lead_seconds":3},"night":{"loop_from":3.75}}}""")!;
Expect(context.SpeakAudioLeadForPhase("day"), 3, "declared day lead");
Expect(context.SpeakAudioLeadForPhase("DAY"), 3, "case-insensitive phase");
Expect(context.SpeakAudioLeadForPhase("night"), 0, "old pack/default gate");
Expect(context.SpeakAudioLeadForPhase("absent"), 0, "unknown phase");
var day = context.Voice.Speak!["day"];
foreach (var invalid in new[] { -1.0, double.NaN, double.PositiveInfinity })
{
    day.AudioLeadSeconds = invalid;
    Expect(context.SpeakAudioLeadForPhase("day"), 0, "unsafe cue");
}
day.AudioLeadSeconds = 10;
Expect(context.SpeakAudioLeadForPhase("day"), 5.75, "clamp to intro");
day.LoopFrom = double.NaN;
Expect(context.SpeakAudioLeadForPhase("day"), 0, "unknown intro");
Console.WriteLine("Voice cue declaration: " + checks + " assertions passed.");
