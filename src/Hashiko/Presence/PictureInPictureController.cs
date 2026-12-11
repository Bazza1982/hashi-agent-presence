using Hashiko.Pipeline;

namespace Hashiko.Presence;

/// <summary>A selectable, implemented content stream, independent of its calibrated display.</summary>
public sealed record PictureInPictureStream(string Id, string LabelKey);

/// <summary>User preference and stream selection shared by all PiP menu entry points.</summary>
public sealed class PictureInPictureController
{
    public const string CalendarWeatherStream = "calendar-weather";
    public const string SystemResourcesStream = "system-resources";
    private static readonly PictureInPictureStream[] Streams =
        { new(CalendarWeatherStream, "menu.pip.calendar_weather"), new(SystemResourcesStream, "menu.pip.system_resources") };
    private readonly AppSettings _settings;
    private readonly PlaybackEngine _engine;
    private readonly Action _save;

    public bool Enabled => _settings.PictureInPictureEnabled;
    public string SelectedStream => _settings.PictureInPictureStream;
    public IReadOnlyList<PictureInPictureStream> AvailableStreams => _engine.LiveSurfaceWidgetAvailable
        ? Streams : Array.Empty<PictureInPictureStream>();

    public static string NormalizeStream(string? id) =>
        Streams.Any(s => s.Id == id) ? id! : CalendarWeatherStream;

    public PictureInPictureController(AppSettings settings, PlaybackEngine engine, Action save)
    {
        _settings = settings; _engine = engine; _save = save;
        _engine.ConfigureGenericPictureInPicture(settings, save);
        _settings.PictureInPictureStream = NormalizeStream(_settings.PictureInPictureStream);
        Apply();
    }

    /// <summary>Reapply the saved preference after changing identity/calibration.</summary>
    public void Apply()
    {
        var available = AvailableStreams.Any(s => s.Id == SelectedStream);
        // Remember the selected stream before the first calibration/player document.
        _engine.SetLiveSurfaceWidget(SelectedStream);
        _engine.SetLiveSurfaceEnabled(Enabled && available);
    }

    public bool TryHandleCommand(string command)
    {
        if (command == "pip-toggle")
        {
            if (AvailableStreams.Count == 0) return true;
            _settings.PictureInPictureEnabled = !Enabled;
            Apply(); _save();
            return true;
        }
        if (command.StartsWith("pip-style:", StringComparison.Ordinal))
        {
            if (!_engine.UsesGenericPictureInPicture) return true;
            var style = command["pip-style:".Length..];
            if (style is not ("solid" or "transparent")) return true;
            if (_settings.PictureInPictureStyle != style)
            { _settings.PictureInPictureStyle = style; _engine.RefreshGenericPictureInPictureStyle(); _save(); }
            return true;
        }
        if (command == "pip-reset-position")
        {
            if (!_engine.UsesGenericPictureInPicture) return true;
            _settings.PictureInPicturePositioned = false;
            _engine.ResetGenericPictureInPicturePosition(); _save();
            return true;
        }
        const string prefix = "pip-stream:";
        if (!command.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var id = command[prefix.Length..];
        if (!AvailableStreams.Any(s => s.Id == id)) return true;
        var changed = !Enabled || SelectedStream != id;
        _settings.PictureInPictureStream = id;
        _settings.PictureInPictureEnabled = true;
        Apply();
        if (changed) _save();
        return true;
    }
}
