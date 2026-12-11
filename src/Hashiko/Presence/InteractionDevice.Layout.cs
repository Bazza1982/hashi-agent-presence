using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Hashiko.Presence;

public partial class InteractionDevice
{
    private const double CompactScale = 0.5;
    private double _layoutScale = CompactScale;
    private double DisplayedDesignHeight => DesignHeight;
    private int _layoutSizePercent = AppSettings.DefaultDeviceSizePercent;
    private string _layoutDensity = "compact";
    private double _layoutTextScale = 1;
    private void StartLayoutWatch()
    {
        SystemEvents.DisplaySettingsChanged += OnDeviceDisplayChanged;
        Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= OnDeviceDisplayChanged;
    }
    private void OnDeviceDisplayChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => SetLayoutPreferences(_layoutDensity, _layoutTextScale, _layoutSizePercent));
    }
    public void SetLayoutPreferences(string density, double textScale, int sizePercent = AppSettings.DefaultDeviceSizePercent)
    {
        if (density is not ("compact" or "touch") || !double.IsFinite(textScale) || textScale < 1 || textScale > 2)
            throw new ArgumentException("device_layout_invalid");
        _layoutDensity = density; _layoutTextScale = textScale;
        _layoutSizePercent = Math.Clamp(sizePercent, AppSettings.MinDeviceSizePercent, AppSettings.MaxDeviceSizePercent);
        double systemText = 1;
        try
        {
            var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", 100);
            systemText = Math.Clamp(Convert.ToDouble(value) / 100, 1, 2);
        }
        catch { }
        // Only compact density uses the half-size body; touch keeps full-size targets.
        var densityScale = density == "touch" ? 1.125 : CompactScale;
        var requested = densityScale * _layoutSizePercent / 100d * Math.Max(systemText, textScale);
        var rect = _physRect;
        var screen = rect.Width > 0 ? System.Windows.Forms.Screen.FromRectangle(rect) : System.Windows.Forms.Screen.PrimaryScreen!;
        var work = screen.WorkingArea;
        var dpi = Native.GetMonitorScaleAt(work.Left + work.Width / 2, work.Top + work.Height / 2);
        var available = Math.Min((work.Width - 12) / (DesignWidth * dpi), (work.Height - 12) / (DisplayedDesignHeight * dpi));
        _layoutScale = Math.Max(0.1, Math.Min(requested, available));
        ((FrameworkElement)Content).LayoutTransform = new ScaleTransform(_layoutScale, _layoutScale);
        if (WindowHwnd == IntPtr.Zero)
        {
            Width = DesignWidth * _layoutScale;
            Height = DisplayedDesignHeight * _layoutScale;
        }
        else
        {
            var x = rect.Width > 0 ? rect.Left : work.Right - (int)(DesignWidth * _layoutScale * dpi) - 12;
            var y = rect.Height > 0 ? rect.Top : work.Bottom - (int)(DisplayedDesignHeight * _layoutScale * dpi) - 12;
            Place(x, y, dpi);
        }
    }
}
