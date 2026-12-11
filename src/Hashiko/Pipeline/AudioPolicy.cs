using System;
using System.Runtime.InteropServices;

namespace Hashiko.Pipeline;

/// <summary>
/// Audio output switching through the system default device.
///
/// On this machine's Windows build (11 26H2) Microsoft has removed the
/// per-application audio routing APIs (IPolicyConfig10 / IAudioPolicyConfigFactory
/// are not registered), and WebView2/Chromium hides non-default output devices
/// from the web layer, so the only reliable knob left is the system-wide
/// default render endpoint (IPolicyConfig::SetDefaultEndpoint — the same
/// mechanism the Windows "Sound" control panel uses).
///
/// Rules enforced by the caller (PlaybackEngine):
///   · switch only when the DC sits on a monitor with speakers (auto mode);
///   · the user's original default is saved before the first switch and
///     restored on fallback (speaker-less monitor), pause, mode change to
///     "default", and app exit;
///   · the switch happens once per route change — the user's manual default
///     selection is never fought on a timer.
/// </summary>
internal static class AudioPolicy
{
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClientCoClass { }

    // Pointer-heavy parameters are passed as IntPtr so no WAVEFORMATEX /
    // DeviceShareMode definitions are needed — only the vtable layout matters.
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, out IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int isDefault, out IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int isDefault, out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref long period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr key, out IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visibility);
    }

    private const int ERoleMultimedia = 1;   // eMultimedia

    private static readonly object Lock = new();
    private static IPolicyConfig? _factory;
    private static bool _factoryTried;

    /// <summary>True when the system-default switching interface is available.</summary>
    public static bool Available => Factory() != null;

    private static IPolicyConfig? Factory()
    {
        if (_factoryTried) return _factory;
        _factoryTried = true;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"));
            var obj = Activator.CreateInstance(type!) ??
                      throw new InvalidOperationException("CPolicyConfigClient activation failed");
            _factory = (IPolicyConfig)obj;
        }
        catch (Exception ex)
        {
            Logger.Warn($"audio policy: factory unavailable: {ex.Message}");
            _factory = null;
        }
        return _factory;
    }

    /// <summary>Make endpointId the system default render device (eMultimedia
    /// role). Returns the HRESULT (0 = switched).</summary>
    public static int SetSystemDefault(string endpointId)
    {
        lock (Lock)
        {
            var factory = Factory();
            if (factory == null) return unchecked((int)0x80004001); // E_NOTIMPL
            return factory.SetDefaultEndpoint(endpointId, ERoleMultimedia);
        }
    }

    /// <summary>One-line diagnostics.</summary>
    public static string Describe() => Available
        ? "audio policy: system-default switching available"
        : "audio policy: unavailable on this OS build";
}
