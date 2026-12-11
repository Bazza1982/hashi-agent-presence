using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Hashiko.Presence;

/// <summary>
/// Audio file duration probing for voice replies. ffprobe is preferred (fast,
/// no decode); the playback engine's in-player decode measurement is the
/// fallback when ffprobe is not installed.
/// </summary>
internal static class AudioProbe
{
    private static readonly string[] FfprobeCandidates =
    {
        // winget Gyan.FFmpeg install location used by the SOP tooling
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Packages",
            "Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe",
            "ffmpeg-9.0.2-full_build", "bin", "ffprobe.exe"),
        "ffprobe.exe"
    };

    /// <summary>Duration in seconds, or -1 when unavailable.</summary>
    public static double DurationSeconds(string path)
    {
        foreach (var candidate in FfprobeCandidates)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = candidate,
                    Arguments = "-v error -show_entries format=duration " +
                                "-of default=noprint_wrappers=1:nokey=1 \"" + path + "\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) continue;
                var outp = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(8000))
                {
                    try { p.Kill(); } catch { }
                    continue;
                }
                if (p.ExitCode != 0) continue;
                if (double.TryParse(outp.Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var d) && d > 0)
                    return d;
            }
            catch
            {
                // next candidate
            }
        }
        return -1;
    }
}
