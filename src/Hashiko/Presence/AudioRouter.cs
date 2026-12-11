using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Hashiko.Presence;

/// <summary>
/// Maps the display the companion currently occupies to an audio output
/// device, so a monitor with built-in speakers plays its own sound while a
/// monitor without speakers silently falls back to the system default.
///
/// Data sources (all read-only, no COM property stores):
///   · Render endpoints come from the MMDevices registry hive: key name →
///     endpoint id "{0.0.0.00000000}.{guid}", "DeviceState" (1 = active),
///     Properties\{a45c254e...},2 = friendly name, {1da5d803...},0 =
///     form factor (9 = DigitalAudioDisplayDevice).
///   · Display identity comes from EnumDisplayDevices → the monitor's EDID
///     block in the registry → the 0xFC monitor-name descriptor.
///   · The two are joined by token matching on the model name; the GPU
///     vendor token acts as a tie-breaker.
///   · The OS default device id is read through the minimal Core Audio
///     GetDefaultAudioEndpoint + GetId (no property reads); its display
///     name is resolved from the same registry table.
///
/// A display with no matching active endpoint (no speakers, or audio not
/// advertised) resolves to "" and the player keeps the OS default device.
/// Two layers apply the route: the system-default switch (AudioPolicy -
/// reliable on this OS build) plus the Web Audio setSinkId attempt kept
/// for runtimes that expose sink selection to the page.
/// </summary>
internal sealed class AudioRouter
{
    // ---------------- minimal Core Audio (default device only) ----------------

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCoClass { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    private const int EDataFlowRender = 0;    // eRender
    private const int ERoleMultimedia = 1;    // eMultimedia
    private const int DeviceStateActiveReg = 1;
    private const int FormFactorDigitalAudioDisplayDevice = 9;

    // ---------------- display identity (EnumDisplayDevices + EDID) ----------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint iDevNum, ref DISPLAY_DEVICE dd, uint flags);

    private const int DisplayDeviceAttachedToDesktop = 0x1;

    /// <summary>Identity of one physical display for audio matching.</summary>
    public sealed class DisplayAudioInfo
    {
        public string Display = "";   // \\.\DISPLAY1
        public string Model = "";     // EDID monitor name, e.g. "ASUS XG17A"
        public string Gpu = "";       // adapter string, e.g. "AMD Radeon ..."
    }

    private sealed class EndpointInfo
    {
        public string Id = "";
        public string Name = "";
        public int FormFactor = -1;
    }

    /// <summary>The audio destination resolved for one display.</summary>
    public sealed class AudioRoute
    {
        public string Mode = "auto";            // auto | default
        public string DisplayDevice = "";       // display the route follows
        public string DeviceId = "";            // endpoint id; "" = system default
        public string DeviceName = "";          // endpoint friendly name
        public bool FallbackToDefault;          // auto but no monitor speaker matched
        public string DefaultDeviceId = "";
        public string DefaultDeviceName = "";
    }

    private List<EndpointInfo> _endpointCache = new();
    private DateTime _endpointCachedAt = DateTime.MinValue;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(2);

    private string _defaultIdCache = "\u0001";
    private DateTime _defaultCachedAt = DateTime.MinValue;

    private const string RenderKeyPath =
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";

    /// <summary>
    /// Resolve where the companion's audio should go for the given display.
    /// mode = "default" pins the OS default; "auto" follows the display.
    /// </summary>
    public AudioRoute Resolve(string mode, string displayDevice)
    {
        var route = new AudioRoute
        {
            Mode = mode == "default" ? "default" : "auto",
            DisplayDevice = displayDevice ?? ""
        };

        RefreshEndpoints();
        var def = FindDefaultEndpoint();
        route.DefaultDeviceId = def.Id;
        route.DefaultDeviceName = def.Name;

        if (route.Mode == "default")
        {
            route.FallbackToDefault = true;
            route.DeviceId = "";
            route.DeviceName = def.Name;
            return route;
        }

        var info = DisplayInfoFor(route.DisplayDevice);
        if (info == null || string.IsNullOrWhiteSpace(info.Model))
        {
            route.FallbackToDefault = true;
            route.DeviceName = def.Name;
            return route;
        }

        var best = MatchEndpoint(info);
        if (best == null)
        {
            route.FallbackToDefault = true;
            route.DeviceName = def.Name;
            return route;
        }

        route.DeviceId = best.Id;
        route.DeviceName = best.Name;
        route.FallbackToDefault = false;
        return route;
    }

    /// <summary>True when endpointId is a currently active render endpoint.</summary>
    public bool IsActiveEndpoint(string endpointId)
    {
        if (string.IsNullOrEmpty(endpointId)) return false;
        RefreshEndpoints();
        foreach (var ep in _endpointCache)
            if (string.Equals(ep.Id, endpointId, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    // ---------------- endpoint enumeration (registry) ----------------

    private void RefreshEndpoints()
    {
        if (DateTime.UtcNow - _endpointCachedAt < CacheTtl) return;
        _endpointCachedAt = DateTime.UtcNow;
        _endpointCache.Clear();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render");
            if (key == null) return;

            foreach (var name in key.GetSubKeyNames())
            {
                try
                {
                    using var dev = key.OpenSubKey(name);
                    if (dev == null) continue;
                    var state = dev.GetValue("DeviceState");
                    if (state is not int deviceState || deviceState != DeviceStateActiveReg)
                        continue;

                    var ep = new EndpointInfo
                    {
                        Id = "{0.0.0.00000000}." + name,
                        Name = ReadString(dev, "{a45c254e-df1c-4efd-8020-67d146a850e0},2"),
                        FormFactor = ReadInt(dev, "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},0")
                    };
                    _endpointCache.Add(ep);
                }
                catch
                {
                    // keep scanning the other endpoints
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"audio router: endpoint enumeration failed: {ex.Message}");
        }
    }

    private static string ReadString(RegistryKey deviceKey, string valueName)
    {
        try
        {
            using var props = deviceKey.OpenSubKey("Properties");
            if (props == null) return "";
            var v = props.GetValue(valueName);
            return v as string ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static int ReadInt(RegistryKey deviceKey, string valueName)
    {
        try
        {
            using var props = deviceKey.OpenSubKey("Properties");
            if (props == null) return -1;
            var v = props.GetValue(valueName);
            return v is int i ? i : -1;
        }
        catch
        {
            return -1;
        }
    }

    private EndpointInfo FindDefaultEndpoint()
    {
        if (_defaultIdCache != "\u0001" && DateTime.UtcNow - _defaultCachedAt < CacheTtl)
        {
            return new EndpointInfo
            {
                Id = _defaultIdCache,
                Name = NameFor(_defaultIdCache)
            };
        }

        var result = new EndpointInfo();
        try
        {
            var enumerator = CreateEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out var device) == 0 &&
                device != null)
            {
                if (device.GetId(out var id) == 0) result.Id = id ?? "";
                Marshal.FinalReleaseComObject(device);
            }
            Marshal.FinalReleaseComObject(enumerator);
        }
        catch (Exception ex)
        {
            Logger.Warn($"audio router: default endpoint lookup failed: {ex.Message}");
        }

        _defaultIdCache = result.Id;
        _defaultCachedAt = DateTime.UtcNow;
        result.Name = NameFor(result.Id);
        return result;
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
        var obj = Activator.CreateInstance(type!) ??
                  throw new InvalidOperationException("MMDeviceEnumerator activation failed");
        return (IMMDeviceEnumerator)obj;
    }

    /// <summary>Friendly name of an endpoint id from the registry table.</summary>
    private string NameFor(string endpointId)
    {
        if (string.IsNullOrEmpty(endpointId)) return "";
        foreach (var ep in _endpointCache)
            if (string.Equals(ep.Id, endpointId, StringComparison.OrdinalIgnoreCase))
                return ep.Name;
        return "";
    }

    // ---------------- display identity ----------------

    private readonly Dictionary<string, DisplayAudioInfo> _displayCache =
        new(StringComparer.OrdinalIgnoreCase);
    private DateTime _displayCachedAt = DateTime.MinValue;
    private static readonly TimeSpan DisplayCacheTtl = TimeSpan.FromSeconds(30);

    /// <summary>Display → EDID model identity for every attached display.</summary>
    public List<DisplayAudioInfo> EnumerateDisplays()
    {
        if (DateTime.UtcNow - _displayCachedAt < DisplayCacheTtl && _displayCache.Count > 0)
            return new List<DisplayAudioInfo>(_displayCache.Values);

        _displayCachedAt = DateTime.UtcNow;
        _displayCache.Clear();

        for (uint i = 0; ; i++)
        {
            var adapter = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
            if (!EnumDisplayDevices(null, i, ref adapter, 0)) break;
            if ((adapter.StateFlags & DisplayDeviceAttachedToDesktop) == 0) continue;

            var info = new DisplayAudioInfo
            {
                Display = adapter.DeviceName?.TrimEnd('\0') ?? "",
                Gpu = (adapter.DeviceString ?? "").TrimEnd('\0')
            };

            // first child is the physical monitor (MST chains list several)
            for (uint j = 0; j < 2; j++)
            {
                var mon = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                if (!EnumDisplayDevices(adapter.DeviceName, j, ref mon, 0)) break;
                var id = (mon.DeviceID ?? "").TrimEnd('\0');
                if (string.IsNullOrEmpty(id)) continue;
                info.Model = EdidMonitorName(id);
                if (string.IsNullOrWhiteSpace(info.Model))
                    info.Model = (mon.DeviceString ?? "").TrimEnd('\0');
                break;
            }

            if (info.Display.Length > 0) _displayCache[info.Display] = info;
        }
        return new List<DisplayAudioInfo>(_displayCache.Values);
    }

    private DisplayAudioInfo? DisplayInfoFor(string displayDevice)
    {
        if (string.IsNullOrEmpty(displayDevice)) return null;
        foreach (var d in EnumerateDisplays())
            if (string.Equals(d.Display, displayDevice, StringComparison.OrdinalIgnoreCase))
                return d;
        return null;
    }

    /// <summary>Read the 0xFC monitor-name descriptor out of the monitor's
    /// registry EDID. EnumDisplayDevices hands over a class-GUID instance
    /// path that does not exist in Enum\DISPLAY, so the hardware id is used
    /// instead and every stored instance is tried (a monitor may keep
    /// phantom instances from earlier connections).</summary>
    private static string EdidMonitorName(string monitorDeviceId)
    {
        try
        {
            // "MONITOR\AUS17E0\{4d36e96e-...}\0013" -> "AUS17E0"
            var hwid = monitorDeviceId.Replace("MONITOR\\", "",
                StringComparison.OrdinalIgnoreCase);
            var sep = hwid.IndexOf('\\');
            if (sep > 0) hwid = hwid.Substring(0, sep);
            if (hwid.Length == 0) return "";

            var classRoot = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\DISPLAY\" + hwid;
            using var classKey = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + hwid);
            if (classKey == null) return "";

            foreach (var inst in classKey.GetSubKeyNames())
            {
                var edid = Registry.GetValue(
                    Path.Combine(classRoot, inst, "Device Parameters"), "EDID", null) as byte[];
                if (edid == null || edid.Length < 128) continue;
                var name = ParseEdidName(edid);
                if (name.Length > 0) return name;
            }
        }
        catch
        {
            // registry/EDID unreadable: fall back to token-less matching
        }
        return "";
    }

    private static string ParseEdidName(byte[] edid)
    {
        // 0xFC "Monitor Name" descriptor lives in one of the four 18-byte
        // detailed-timing slots of the base block (offsets 54/72/90/108).
        for (var off = 0x36; off <= 0x6C; off += 0x12)
        {
            if (off + 18 > edid.Length) break;
            if (edid[off] != 0 || edid[off + 1] != 0 || edid[off + 2] != 0 || edid[off + 3] != 0xFC)
                continue;
            var sb = new StringBuilder(13);
            for (var k = 5; k < 18; k++)
            {
                var c = edid[off + k];
                if (c == 0x0A || c == 0x00) break;
                sb.Append((char)c);
            }
            var name = sb.ToString().Trim();
            if (name.Length > 0) return name;
        }
        return "";
    }

    // ---------------- matching ----------------

    private EndpointInfo? MatchEndpoint(DisplayAudioInfo display)
    {
        EndpointInfo? best = null;
        var bestScore = 0;
        var bestTokens = 0;

        var tokens = Tokens(display.Model);
        var gpuToken = GpuToken(display.Gpu);

        foreach (var ep in _endpointCache)
        {
            if (ep.FormFactor != FormFactorDigitalAudioDisplayDevice) continue;
            var upperName = ep.Name.ToUpperInvariant();

            var score = 0;
            var tokenHits = 0;
            foreach (var t in tokens)
            {
                if (upperName.Contains(t, StringComparison.Ordinal))
                {
                    score += 2;
                    tokenHits++;
                }
            }
            // the driver name often carries the full model string
            var fullModel = display.Model.Trim().ToUpperInvariant();
            if (fullModel.Length >= 4 && upperName.Contains(fullModel, StringComparison.Ordinal))
                score += 3;
            if (gpuToken.Length > 0 && upperName.Contains(gpuToken, StringComparison.Ordinal))
                score += 1;

            if (score > bestScore ||
                (score == bestScore && score > 0 && tokenHits > bestTokens))
            {
                bestScore = score;
                bestTokens = tokenHits;
                best = ep;
            }
        }

        // require at least one model-name token hit; a bare GPU bonus never
        // selects an endpoint by itself
        return best != null && bestScore >= 2 ? best : null;
    }

    private static List<string> Tokens(string model)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        foreach (var c in model)
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(char.ToUpperInvariant(c)); continue; }
            Flush();
        }
        Flush();
        return result;

        void Flush()
        {
            if (sb.Length >= 3) result.Add(sb.ToString());
            sb.Clear();
        }
    }

    private static string GpuToken(string gpu)
    {
        var g = gpu.ToUpperInvariant();
        if (g.Contains("AMD")) return "AMD";
        if (g.Contains("NVIDIA")) return "NVIDIA";
        if (g.Contains("INTEL")) return "INTEL";
        return "";
    }

    // ---------------- diagnostics ----------------

    /// <summary>One text dump of displays, endpoints and the current match.</summary>
    public static string Diagnose()
    {
        var sb = new StringBuilder();
        var router = new AudioRouter();
        sb.AppendLine("== displays (EnumDisplayDevices + EDID) ==");
        foreach (var d in router.EnumerateDisplays())
            sb.AppendLine($"  {d.Display} | gpu={d.Gpu} | model={d.Model}");

        router.RefreshEndpoints();
        sb.AppendLine("== active render endpoints (registry) ==");
        foreach (var ep in router._endpointCache)
            sb.AppendLine($"  ff={ep.FormFactor} | {ep.Name} | {ep.Id}");

        var def = router.FindDefaultEndpoint();
        sb.AppendLine($"== default endpoint: {def.Name} | {def.Id}");

        sb.AppendLine("== auto routing per display ==");
        foreach (var d in router.EnumerateDisplays())
        {
            var r = router.Resolve("auto", d.Display);
            sb.AppendLine($"  {d.Display} ({d.Model}) -> " +
                          (r.DeviceId.Length > 0
                              ? $"{r.DeviceName} | {r.DeviceId}"
                              : $"system default ({def.Name}) [no monitor speaker / no match]"));
        }
        return sb.ToString();
    }
}
