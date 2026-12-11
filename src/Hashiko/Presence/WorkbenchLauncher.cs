using System.Diagnostics;
using System.IO;

namespace Hashiko.Presence;

/// <summary>A user-chosen native executable/shortcut, never inferred from an instance name.</summary>
public static class WorkbenchLauncher
{
    public static bool IsConfigured(string? path) => !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path) && File.Exists(path)
        && (Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase));
    public static void Start(string path)
    {
        if (!IsConfigured(path)) throw new InvalidOperationException("workbench_launcher_required");
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })
            ?.Dispose();
    }
}
