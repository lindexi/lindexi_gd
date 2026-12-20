using System.Windows;
using System.Windows.Media;
using MathGraph.ReversiblePortFractal.Lib;

namespace MathGraph.ReversiblePortFractal.Wpf;

internal sealed class GraphLayout
{
    internal readonly record struct Stroke(Edge Edge, StreamGeometry Geometry, Rect Bounds, Point ArrowTip,
        Vector Direction, double SlopeLength, double Fan);

    internal Dictionary<string, Point> Nodes { get; }
    internal (Module Module, Rect Box)[] Containers { get; }
    internal Stroke[] Strokes { get; }
    internal ILookup<string, Stroke> Incident { get; }
    internal Size Extent { get; }

    internal GraphLayout(ReversibleGraph graph)
    {
        var layout = new ChannelLayout(graph);
        Nodes = layout.Nodes.ToDictionary(node => node.Key, node => PointAt(node.Value), StringComparer.Ordinal);
        Containers = layout.Containers.Select(item => (item.Module,
            new Rect(item.Box.X, item.Box.Y, item.Box.Width, item.Box.Height))).ToArray();
        Strokes = layout.Routes.Select(CreateStroke).ToArray();
        Incident = Strokes.SelectMany(stroke => new[] { (stroke.Edge.Source.Vertex, Stroke: stroke),
            (stroke.Edge.Target.Vertex, Stroke: stroke) }).ToLookup(item => item.Vertex, item => item.Stroke, StringComparer.Ordinal);
        Extent = new(layout.Extent.X, layout.Extent.Y);
    }

    private static Stroke CreateStroke(EdgeRoute route)
    {
        var start = PointAt(route.Start);
        var from = PointAt(route.ChannelStart);
        var to = PointAt(route.ChannelEnd);
        var end = PointAt(route.End);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, false, false);
            context.LineTo(from, true, true);
            context.LineTo(to, true, true);
            context.LineTo(end, true, true);
        }
        geometry.Freeze();
        var delta = to - from;
        return new(route.Edge, geometry, new Rect(start, end), from + delta * 0.72, delta / delta.Length, delta.Length, route.Fan);
    }

    private static Point PointAt(LayoutPoint point) => new(point.X, point.Y);

    internal static Point Center(Rect box) => new(box.X + box.Width / 2, box.Y + box.Height / 2);
}
