using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hashiko;
using Hashiko.Api;
using Hashiko.Packs;
using Hashiko.Pipeline;

static class Program
{
    static int count;
    static void Check(bool value, string message)
    {
        count++;
        if (!value) throw new Exception(message);
    }

    static string CreatePack(string root, string id, bool images = false, bool isPrivate = false)
    {
        var path = Path.Combine(root, id);
        Directory.CreateDirectory(Path.Combine(path, "scenes"));
        Directory.CreateDirectory(Path.Combine(path, "events"));
        var manifest = new PackManifest
        {
            Schema = images ? "ap-pack/2" : "ap-pack/1.1",
            Id = id, Version = "1.0.0", ApVersionMin = "1.9.0", Kind = "simple",
            MediaMode = images ? "image_sequence" : "video",
            Name = new() { ["en"] = id, ["zh"] = id, ["ja"] = id }
        };
        if (images)
        {
            manifest.RequiredCapabilities.Add(FramePresentation.Capability);
            manifest.PresentationManifest = "frames.json";
            var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
                new byte[16], 8);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(path, "anchor.png"))) encoder.Save(stream);
            File.WriteAllText(Path.Combine(path, "frames.json"), """
                {"schema":"ap-frames/1","width":2,"height":2,"anchor":"anchor.png",
                 "scene":"idle","sequences":{"idle":{"playback":"loop","frames":[
                    {"file":"anchor.png","hold_ms":1000}]}}}
                """);
        }
        else
        {
            // Existence fixtures: media decoding is unchanged by distribution.
            File.WriteAllText(Path.Combine(path, "scenes/simple.mp4"), "fixture");
            File.WriteAllText(Path.Combine(path, "scenes/simple.png"), "fixture");
        }
        File.WriteAllText(Path.Combine(path, "pack.json"), JsonSerializer.Serialize(manifest));
        File.WriteAllText(Path.Combine(path, "events/manifest.json"),
            """{"schema_version":"ap-events/1.1","events":[]}""");
        if (isPrivate) File.WriteAllText(Path.Combine(path, PackLoader.PrivateMarkerName), "");
        return path;
    }

    [STAThread]
    static void Main(string[] args)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "hap-distribution-" + Guid.NewGuid().ToString("N"));
        try
        {
            var builtin = Path.Combine(scratch, "built-in");
            var users = Path.Combine(scratch, "user");
            CreatePack(builtin, "hashiko");
            var legacy = CreatePack(builtin, "legacy-video");
            CreatePack(builtin, "local-video", isPrivate: true);
            CreatePack(builtin, "local-images", images: true, isPrivate: true);
            CreatePack(builtin, "public-images", images: true);
            var user = CreatePack(users, "legacy-video", isPrivate: true);
            var loader = new PackLoader(builtin, null);
            Check(loader.Packs.Count == 5 && loader.Packs.All(p => p.Valid),
                "Both media types remain loadable, including private packs");
            Check(loader.Find("legacy-video")!.Visibility == "public", "Unmarked legacy pack defaults public");
            Check(loader.Find("public-images")!.Visibility == "public", "Unmarked image pack defaults public");
            foreach (var id in new[] { "local-video", "local-images" })
            {
                var context = AgentContext.Resolve(loader, id);
                Check(context.Pack.Visibility == "private", "Private classification: " + id);
                Check(context.Pack.Valid && context.IsSimple, "Private identity stays valid: " + id);
                Check(new PackSceneSource(context).GetScene(Phase.Simple)?.Exists == true,
                    "Private identity still supplies its local scene: " + id);
                Check(context.AllowedRoots.Single() == context.IdentityRoot, "Private pack keeps its own roots");
                var summary = new PackSummary { Id = id, Visibility = context.Pack.Visibility };
                var json = JsonSerializer.Serialize(summary, new JsonSerializerOptions {
                    IncludeFields = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
                Check(JsonDocument.Parse(json).RootElement.GetProperty("visibility").GetString() == "private",
                    "API serialization exposes the distribution state");
            }
            var overridden = new PackLoader(builtin, users).Find("legacy-video")!;
            Check(overridden.UserInstalled && overridden.Directory == user && overridden.Visibility == "private",
                "The effective user override supplies its own visibility");
            // Rebuilding generated JSON leaves the independent local-only marker intact.
            var imageManifest = Path.Combine(builtin, "local-images", "pack.json");
            var imageText = File.ReadAllText(imageManifest);
            File.WriteAllText(imageManifest, imageText + "\n");
            Check(new PackLoader(builtin, null).Find("local-images")!.Visibility == "private",
                "Regenerating manifest files does not reset privacy");
            File.WriteAllText(Path.Combine(legacy, PackLoader.PrivateMarkerName), "");
            Check(loader.Find("legacy-video")!.Visibility == "public", "Metadata scan remains a process snapshot");
            Check(new PackLoader(builtin, null).Find("legacy-video")!.Visibility == "private",
                "A fresh scan picks up the new marker");
            File.WriteAllText(Path.Combine(builtin, "local-video", "unsafe.ps1"), "fixture");
            Check(!new PackLoader(builtin, null).Find("local-video")!.Valid,
                "Private status does not bypass executable-content validation");

            if (args.Length > 0)
            {
                var installed = new PackLoader(Path.GetFullPath(args[0]), null);
                foreach (var id in new[] { "kasumi", "sunny" })
                {
                    var pack = installed.Find(id)!;
                    Check(pack.Valid && pack.Visibility == "private", "Installed private identity: " + id);
                    Check(new PackSceneSource(AgentContext.Resolve(installed, id)).GetScene(Phase.Simple)?.Exists == true,
                        "Installed private scene remains available: " + id);
                }
                Check(installed.Packs.Where(p => p.Visibility == "private").Select(p => p.Id)
                    .Order().SequenceEqual(new[] { "kasumi", "sunny" }),
                    "Only the requested installed packs are private");
            }
            Console.WriteLine($"Pack loading and distribution: {count} assertions passed.");
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }
}
