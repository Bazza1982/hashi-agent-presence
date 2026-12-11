using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace Hashiko.Branding;

/// <summary>Localized presentation names; legacy file/protocol identifiers stay unchanged.</summary>
public static class ProductIdentity
{
    public const string InstallationFile = "hap-installation.json";
    public const string IconResource = "Hashiko.Assets.AgentPresence.ico";

    public static string InstallationLanguage(string directory)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, InstallationFile)));
            if (json.RootElement.TryGetProperty("language", out var language) &&
                language.GetString() is "zh" or "en" or "ja")
                return language.GetString()!;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { Logger.Error($"branding: installation identity unavailable: {ex.Message}"); }
        // Portable/unregistered builds use the OS language, independently of the
        // runtime menu setting. The install script freezes an explicit language.
        return Loc.Code(Loc.Detected);
    }

    public static string InstalledName(string directory) =>
        Loc.ForLanguage(InstallationLanguage(directory), "app.title");

    public static void InitializeShell()
    {
        try
        {
            ShellRegistration.SetProcessIdentity();
            ShellRegistration.Register(InstalledName(AppContext.BaseDirectory),
                Path.Combine(AppContext.BaseDirectory, "AgentPresence.ico"));
        }
        catch (Exception ex) { Logger.Error($"branding: shell identity unavailable: {ex.Message}"); }
    }

    public static Icon LoadIcon(Size size)
    {
        using var stream = typeof(ProductIdentity).Assembly.GetManifestResourceStream(IconResource)
            ?? throw new InvalidOperationException("Application icon resource is missing.");
        using var icon = new Icon(stream, size);
        return (Icon)icon.Clone();
    }

    public static BitmapFrame WindowIcon()
    {
        using var stream = typeof(ProductIdentity).Assembly.GetManifestResourceStream(IconResource)
            ?? throw new InvalidOperationException("Application icon resource is missing.");
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }
}
