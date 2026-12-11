using Hashiko.Presence;
using System.Text.Json.Nodes;
var root = Path.GetFullPath(args[0]);
int checks = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); checks++; }
void Reject(Action action, string name) { try { action(); } catch (InvalidDataException) { checks++; return; } throw new Exception(name); }
foreach (var phase in new[] { "day", "night" })
{
    var assets = CallVideoAssets.Load(Path.Combine(root,"packs","hashiko"), phase);
    Check(assets.Phase == phase && assets.Reference.Length > 1000, "Phase reference");
    foreach (var clip in new[] { assets.Enter, assets.Idle, assets.Exit })
        Check(CallVideoMp4.Validate(File.ReadAllBytes(clip)) > 0, "Both AV tracks");
}
Reject(() => CallVideoAssets.Load(Path.Combine(root,"packs","hashiko"),"sunset"), "Invalid call phase");
Reject(() => CallVideoMp4.Validate(new byte[32]), "Invalid MP4");
var source = File.ReadAllBytes(Path.Combine(root,"packs","hashiko","call","clips","hashiko_call_idle_day.mp4"));
Reject(() => CallVideoMp4.Validate(source[..(source.Length/2)]), "Truncated MP4");
var preview = Path.Combine(root,"tmp","verification_20261023","call_transitions","day_call_sequence_preview.mp4");
Reject(() => CallVideoMp4.Validate(File.ReadAllBytes(preview)), "Video-only provider response");
var temporary = Path.Combine(root,"tmp","verification_20261023","call_video_media_test");
Directory.CreateDirectory(Path.Combine(temporary,"call"));
foreach(var name in new[]{"manifest.json","transitions.json"})
    File.Copy(Path.Combine(root,"packs","hashiko","call",name),Path.Combine(temporary,"call",name),true);
var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(temporary,"call","manifest.json")))!;
manifest["phases"]!["day"]!["videotts_reference"] = "../escape.png";
File.WriteAllText(Path.Combine(temporary,"call","manifest.json"),manifest.ToJsonString());
Reject(() => CallVideoAssets.Load(temporary,"day"), "Reference path escape");
Console.WriteLine($"Call assets/MP4 validation: {checks} assertions passed.");
