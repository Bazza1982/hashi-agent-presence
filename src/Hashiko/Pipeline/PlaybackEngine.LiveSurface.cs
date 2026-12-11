using System.IO;
using System.Text.Json;
using Hashiko.Presence;

namespace Hashiko.Pipeline;

public sealed partial class PlaybackEngine
{
    private LiveSurfaceDefinition? _liveSurface;
    private object? _liveSurfaceContent;
    private bool _liveSurfaceEnabled = true;
    private bool _liveSurfaceIsWidget;
    private WeatherLocationView? _weatherLocation;
    private string _liveSurfaceStream = PictureInPictureController.CalendarWeatherStream;
    private SystemResourceSession? _resourceSession;
    public bool SystemResourcesSampling => _resourceSession?.Active == true;
    private bool _liveSurfaceVisible;
    private bool _liveSurfacePaused;
    public bool LiveSurfaceWidgetVisible => !_disposed && _ready && _presentationVisible && !_liveSurfacePaused &&
        _liveSurfaceEnabled && (_genericWindow?.Active == true && UsesGenericPictureInPicture || _liveSurfaceVisible && _liveSurfaceIsWidget);
    public bool LiveSurfaceWidgetAvailable => _liveSurface?.Widget != null || UsesGenericPictureInPicture;

    /// <summary>Current pack's optional calibrated plane. Null disables and clears it.</summary>
    public void SetLiveSurface(LiveSurfaceDefinition? definition)
    {
        _liveSurface = definition;
        _liveSurfaceVisible = false;
        if (_ready && _genericWatching) Send("hashiko.observeGenericPictureInPicture(false)");
        _genericWatching = false;
        _genericStageVisible = false;
        ReconcileResourceMonitor();
        _liveSurfaceIsWidget = definition?.Widget != null || UsesGenericPictureInPicture;
        _liveSurfaceContent = definition == null ? UsesGenericPictureInPicture ? WidgetContent(null) : null : definition.Widget is { } widget
            ? WidgetContent(widget) : new
            {
                kind = "card", title = definition.Card.Title, body = definition.Card.Body, status = definition.Card.Status
            };
        PushLiveSurface();
    }

    private object WidgetContent(LiveSurfaceWidgetOptions? w) =>
        _liveSurfaceStream == PictureInPictureController.SystemResourcesStream
        ? new { kind = "widget", stream = _liveSurfaceStream } : (object)new
    {
        kind = "widget", stream = _liveSurfaceStream, options = new
        {
            city = _weatherLocation == null ? (w?.City ?? "") : _weatherLocation.Fix?.City ?? "",
            latitude = _weatherLocation == null ? (w?.Latitude ?? 0) : _weatherLocation.Fix?.Latitude ?? 0,
            longitude = _weatherLocation == null ? (w?.Longitude ?? 0) : _weatherLocation.Fix?.Longitude ?? 0,
            timeZone = _weatherLocation?.TimeZone ?? w?.TimeZone ?? WeatherLocationController.LocalTimeZone(),
            cityNames = _weatherLocation == null && w?.CityNames is { } names ? new { zh = names.Zh, en = names.En, ja = names.Ja } : null,
            locationSource = _weatherLocation?.Source ?? "pack", locationStatus = _weatherLocation?.Status ?? (w == null ? "unconfigured" : "ready"),
            accuracyMeters = _weatherLocation?.Fix?.AccuracyMeters, ipBased = _weatherLocation?.Fix?.IsIpBased ?? false,
            persistent = _weatherLocation == null && w != null, autoTimeZone = _weatherLocation != null
        }
    };

    /// <summary>Shared user location overrides pack defaults without persisting private coordinates.</summary>
    public void SetWeatherLocation(WeatherLocationView? location)
    {
        if (_weatherLocation == location) return;
        if (location?.Source != _weatherLocation?.Source || location?.Status != "ready")
        {
            if (_ready) Send("hashiko.liveSurface.clearPrivateWeatherCache()");
            _genericWindow?.ClearPrivateWeatherCache();
        }
        _weatherLocation = location;
        if (_liveSurfaceIsWidget && _liveSurfaceStream == PictureInPictureController.CalendarWeatherStream)
        {
            _liveSurfaceContent = WidgetContent(_liveSurface?.Widget);
            PushLiveSurfaceContent();
        }
    }

    // The normal SetAgentIdentity path runs on language changes and player reloads.
    // Updating labels never reconfigures the widget or resets its weather request/cache.
    private void PushLiveSurfaceLocale()
    {
        if (!_ready) return;
        var locale = new { language = Loc.Code(Loc.Effective), strings = Loc.WithPrefix("widget.") };
        var json = JsonSerializer.Serialize(locale);
        Send($"hashiko.liveSurface.setLocale({json})");
        _genericWindow?.SetLocale(json);
    }

    public bool SetLiveSurfaceWidget(string stream = PictureInPictureController.CalendarWeatherStream)
    {
        stream = PictureInPictureController.NormalizeStream(stream);
        bool same = _liveSurfaceStream == stream;
        _liveSurfaceStream = stream;
        if (_liveSurface?.Widget == null && !UsesGenericPictureInPicture) { ReconcileResourceMonitor(); return false; }
        if (_liveSurfaceIsWidget && same) return true;
        _liveSurfaceVisible = false;
        ReconcileResourceMonitor();
        _liveSurfaceIsWidget = true;
        _liveSurfaceContent = WidgetContent(_liveSurface?.Widget);
        PushLiveSurfaceContent();
        return true;
    }

    public bool SetLiveSurfaceCard(string title, string body, string status = "")
    {
        if (_liveSurface == null) return false;
        if (title.Length > 80 || body.Length > 280 || status.Length > 80)
            throw new ArgumentException("Live surface card text is too long");
        _liveSurfaceIsWidget = false;
        ReconcileResourceMonitor();
        _liveSurfaceContent = new { kind = "card", title, body, status };
        PushLiveSurfaceContent();
        return true;
    }

    /// <summary>Display an image or video from this pack's allowed local media roots.</summary>
    public bool SetLiveSurfaceMedia(string path, bool video, bool loop = false)
    {
        if (_liveSurface == null) return false;
        var full = Path.GetFullPath(path);
        var local = _roots.Any(r => full.StartsWith(
            Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase));
        var extension = Path.GetExtension(full).ToLowerInvariant();
        if (!local || !File.Exists(full) || (video ? extension != ".mp4" :
            extension is not (".png" or ".jpg" or ".jpeg" or ".webp")))
            throw new ArgumentException("Live surface media must be supported local pack media");
        _liveSurfaceIsWidget = false;
        ReconcileResourceMonitor();
        _liveSurfaceContent = new { kind = video ? "video" : "image", url = ToUrl(full), loop };
        PushLiveSurfaceContent();
        return true;
    }

    public void SetLiveSurfaceEnabled(bool enabled)
    {
        _liveSurfaceEnabled = enabled;
        if (!enabled) _liveSurfaceVisible = false;
        ReconcileResourceMonitor();
        if (_ready) Send($"hashiko.liveSurface.setEnabled({(enabled ? "true" : "false")})");
    }

    private void ReconcileResourceMonitor()
    {
        ReconcileGenericPictureInPicture();
        bool active = LiveSurfaceWidgetVisible && _liveSurfaceStream == PictureInPictureController.SystemResourcesStream;
        if (!active) { _resourceSession?.SetActive(false); return; }
        _resourceSession ??= new SystemResourceSession(
            action => _view.Dispatcher.BeginInvoke(action),
            sample => {
                if (LiveSurfaceWidgetVisible && _liveSurfaceStream == PictureInPictureController.SystemResourcesStream)
                {
                    var json = JsonSerializer.Serialize(sample, ResourceJson);
                    if (UsesGenericPictureInPicture) _genericWindow?.UpdateResources(json);
                    else Send($"hashiko.liveSurface.updateSystemResources({json})");
                }
            });
        _resourceSession.SetActive(true);
    }
    private static readonly JsonSerializerOptions ResourceJson = new(JsonSerializerDefaults.Web);

    private void PushLiveSurface()
    {
        if (!_ready) return;
        var s = _liveSurface;
        object? payload = s == null ? null : new
        {
            id = s.Id, enabled = _liveSurfaceEnabled, presentation = s.Presentation,
            scenes = s.Calibrations.Select(c => new
            {
                scene = ToUrl(c.ScenePath), sourceWidth = c.SourceWidth, sourceHeight = c.SourceHeight,
                contentWidth = c.ContentWidth, contentHeight = c.ContentHeight, corners = c.Corners, theme = c.Theme
            }).ToArray()
        };
        Send($"hashiko.liveSurface.configure({JsonSerializer.Serialize(payload)})");
        if (s != null || UsesGenericPictureInPicture) PushLiveSurfaceContent();
        ReconcileResourceMonitor();
        Send($"hashiko.liveSurface.setEnabled({(_liveSurfaceEnabled ? "true" : "false")})");
    }

    private void PushLiveSurfaceContent()
    {
        if (!_ready) return;
        if (UsesGenericPictureInPicture)
        {
            _genericWindow?.SetContent(JsonSerializer.Serialize(_liveSurfaceContent));
            ReconcileResourceMonitor();
        }
        else if (_liveSurface != null)
            Send($"hashiko.liveSurface.content({JsonSerializer.Serialize(_liveSurfaceContent)})");
    }
}
