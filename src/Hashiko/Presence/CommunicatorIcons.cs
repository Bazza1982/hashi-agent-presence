using System.Windows;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace Hashiko.Presence;

/// <summary>Approved editable geometry; no platform font glyph or bitmap state dependencies.</summary>
internal static class CommunicatorIcons
{
    private static readonly ResourceDictionary Icons = new()
    {
        Source = new Uri("/AgentPresence;component/Presence/PresenceIcons.xaml", UriKind.Relative)
    };
    internal static ShapePath Create(string name, double size = 24) => new()
    {
        Data = Geometry(name), Width = size, Height = size, Stretch = Stretch.Uniform,
        Stroke = Brushes.White, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        IsHitTestVisible = false
    };
    internal static Geometry Geometry(string name) => (Geometry)Icons["Icon." + name];
}
