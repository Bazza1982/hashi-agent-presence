using System.Text.Json;

namespace Hashiko.Pipeline;

public sealed partial class PlaybackEngine
{
    private object? FramePayload(Packs.ResolvedFrameSequence? sequence) => sequence == null ? null : new
    {
        id = sequence.Id, anchor = ToUrl(sequence.Anchor), width = sequence.Width, height = sequence.Height,
        playback = sequence.Playback, duration_ms = sequence.DurationMs,
        transition = sequence.Transition, transition_ms = sequence.TransitionMs,
        frames = sequence.Frames.Select(f => new { url = ToUrl(f.Path), hold_ms = f.HoldMs }).ToArray(),
        audio = sequence.AudioPath == null ? null : new { url = ToUrl(sequence.AudioPath), gain = sequence.AudioGain }
    };

    private void SendFrameEvent(Packs.ResolvedFrameSequence sequence, string token, double gain, bool duck)
    {
        Send($"hashiko.playImageEvent({JsonSerializer.Serialize(FramePayload(sequence))}," +
            $"{JsonSerializer.Serialize(token)},{gain.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"{(duck ? "true" : "false")})");
    }
}
