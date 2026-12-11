using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Forms;
using Hashiko;
using Hashiko.Branding;

internal static class Program
{
    private static int assertions;
    private static void Check(bool ok, string message)
    {
        assertions++;
        if (!ok) throw new InvalidOperationException(message);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        string repo = args.Length > 0 ? Path.GetFullPath(args[0]) : Directory.GetCurrentDirectory();
        var names = new Dictionary<string,string>
        {
            ["zh"] = "HASHI 桌伴", ["en"] = "HASHI Agent Presence", ["ja"] = "ハシトモ"
        };
        var starting = new Dictionary<string,string>
        {
            ["zh"] = "启动中", ["en"] = "Starting", ["ja"] = "起動中"
        };
        Check(Loc.RunKeyAudit() == 0, "All languages must have the same keys");
        string scratch = Path.Combine(repo, "tmp", "verification_20261025", "hap_branding", "identity-test");
        Directory.CreateDirectory(scratch);
        foreach (var (lang, name) in names)
        {
            Loc.Initialize(lang);
            Check(Loc.T("app.title") == name, "Official product name in " + lang);
            Check(Loc.T("already.title") == name, "Already-running title in " + lang);
            Check(Loc.T("device.title").StartsWith(name), "Device name in " + lang);
            Check(Loc.T("balloon.ready", "test", 4).StartsWith(starting[lang]), "Startup must not claim ready");
            Check(Loc.T("balloon.ready", "test", 4).Contains("4"), "Keep startup display context");
            using (var tray = new TrayIcon())
            {
                tray.Build(new TrayState { PhaseText = Loc.T("phase.simple"), SimpleMode = true });
                var menu = (ContextMenuStrip)typeof(TrayIcon).GetField("_menu", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(tray)!;
                Check((menu.Items[0].Text ?? "").StartsWith(name + " — "), "Menu branding in " + lang);
            }
            File.WriteAllText(Path.Combine(scratch, ProductIdentity.InstallationFile),
                JsonSerializer.Serialize(new { language = lang }));
            foreach (var uiLang in names.Keys)
            {
                Loc.Initialize(uiLang);
                Check(ProductIdentity.InstallationLanguage(scratch) == lang, "UI must not change installation language");
                Check(ProductIdentity.InstalledName(scratch) == name, "Installed name must stay fixed");
                Check(Loc.T("app.title") == names[uiLang], "UI remains independently localized");
            }
            var linkPath = Path.Combine(scratch, name + ".lnk");
            var iconPath = Path.Combine(repo, "src", "Hashiko", "Assets", "AgentPresence.ico");
            var executable = Environment.ProcessPath!;
            ShellRegistration.WriteShortcut(linkPath, executable, "--example", scratch, name, iconPath, "\"" + executable + "\"");
            var shortcut = ShellRegistration.ReadShortcut(linkPath);
            Check(string.Equals(shortcut[0], executable, StringComparison.OrdinalIgnoreCase), "Native shortcut target round trip");
            Check(shortcut[1] == "--example", "Native shortcut arguments round trip");
            Check(shortcut[2] == iconPath, "Shortcut uses the shared icon");
            Check(shortcut[3] == ShellRegistration.AppId, "One stable shell app ID across languages");
            Check(shortcut[4] == name, "Fixed localized shell label");

            Loc.MergePackStrings(new() { [lang] = new() { ["app.title"] = "pack attempted rename", ["device.type"] = "custom input" } });
            Loc.Initialize(lang);
            Check(Loc.T("app.title") == name, "Character packages cannot rename the product");
            Check(Loc.T("device.type") == "custom input", "Character overrides remain supported");
            Loc.MergePackStrings(null);
        }
        foreach (int size in new[] { 16, 32, 48, 128 })
        {
            using var icon = ProductIdentity.LoadIcon(new Size(size,size));
            Check(icon.Width == size && icon.Height == size, "Icon contains native size " + size);
        }
        using var stream = typeof(ProductIdentity).Assembly.GetManifestResourceStream(ProductIdentity.IconResource)!;
        var embeddedHash = Convert.ToHexString(SHA256.HashData(stream));
        var sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(repo,"src","Hashiko","Assets","AgentPresence.ico"))));
        Check(embeddedHash == sourceHash, "Executable and tray embed the exact shared icon");
        Check(ProductIdentity.WindowIcon().IsFrozen, "Window icon loads before the stream closes");
        File.WriteAllText(Path.Combine(scratch,ProductIdentity.InstallationFile), "{\"language\":\"invalid\"}");
        Check(ProductIdentity.InstallationLanguage(scratch) == Loc.Code(Loc.Detected), "Invalid install language falls back independently of UI");
        Loc.MergePackStrings(null);
        Console.WriteLine("PASS: " + assertions + " branding assertions (including native shell-link round trips)");
    }
}
