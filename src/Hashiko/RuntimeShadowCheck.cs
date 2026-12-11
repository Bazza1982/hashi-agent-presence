using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using NAudio.Wave;

namespace Hashiko;

internal static class RuntimeShadowCheck
{
    internal static int Run(string receipt)
    {
        try
        {
            if (!Path.IsPathFullyQualified(receipt) || Environment.Version.Major != 10)
                return 2;

            var assembly = typeof(RuntimeShadowCheck).Assembly;
            using var player = assembly.GetManifestResourceStream("Hashiko.Pipeline.player.html");
            if (player == null || player.Length == 0)
                return 3;

            // Check the same preview dependency and PCM format used by Presence,
            // without creating a WebView user-data directory or opening audio.
            var webView = CoreWebView2Environment.GetAvailableBrowserVersionString();
            var pcm = new WaveFormat(16000, 16, 1);
            var inputCulture = CultureInfo.GetCultureInfo(2052).Name;
            if (string.IsNullOrEmpty(webView) || pcm.BlockAlign != 2 || inputCulture != "zh-CN")
                return 4;

            var result = new
            {
                process_id = Environment.ProcessId,
                framework = RuntimeInformation.FrameworkDescription,
                source = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                webview2 = webView,
                media_resource_bytes = player.Length,
                audio_sample_rate = pcm.SampleRate,
                input_culture = inputCulture,
            };
            using var output = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(output, result);
            return 0;
        }
        catch
        {
            return 5;
        }
    }
}
