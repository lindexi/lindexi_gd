using System.Windows;
using System.Windows.Media;

namespace GraphStudio;

internal sealed record EdgePath(Geometry Line, Geometry? Arrow, Point Label);

internal static class GraphGeometry
{
    internal const double Radius = 22;

    internal static Geometry Outline(Vertex vertex)
    {
        double radius = Radius + (vertex.HasBorder ? vertex.BorderWidth / 2 : 0);
        return new EllipseGeometry(vertex.Position, radius, radius);
    }

    internal static (Guid, Guid) Pair(Edge edge) => edge.From.CompareTo(edge.To) < 0 ? (edge.From, edge.To) : (edge.To, edge.From);

    internal static EdgePath Route(Vertex first, Vertex second, bool reverse, bool directed, double width, double lane)
    {
        var a = first.Position;
        var b = second.Position;
        var axis = b - a;
        var distance = axis.Length;
        axis = distance == 0 ? new Vector(1, 0) : axis / distance;
        var normal = new Vector(-axis.Y, axis.X);
        double r1 = Radius + (first.HasBorder ? first.BorderWidth / 2 : 0);
        double r2 = Radius + (second.HasBorder ? second.BorderWidth / 2 : 0);
        double gap = width / 2;
        double bend = distance > r1 + r2 + 2 * gap ? lane :
            Math.CopySign(Math.Max(r1, r2) * 2 + 2 * gap + Math.Abs(lane), lane == 0 ? 1 : lane);
        var c1 = a + axis * Math.Max(distance / 3, r1 + gap) + normal * bend;
        var c2 = b - axis * Math.Max(distance / 3, r2 + gap) + normal * bend;
        var u1 = Unit(c1 - a);
        var u2 = Unit(c2 - b);
        var start = a + u1 * (r1 + gap);
        var end = b + u2 * (r2 + gap);
        var label = start + ((c1 - start) * 3 + (c2 - start) * 3 + (end - start)) / 8;

        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            context.BeginFigure(start, false, false);
            context.BezierTo(c1, c2, end, true, false);
        }
        line.Freeze();

        Geometry? arrow = null;
        if (directed)
        {
            var tip = reverse ? a + u1 * r1 : b + u2 * r2;
            var back = reverse ? u1 : u2;
            double length = 9 + width;
            var wing = new Vector(-back.Y, back.X) * (length * 0.43);
            var root = tip + back * length;
            var triangle = new StreamGeometry();
            using (var context = triangle.Open())
            {
                context.BeginFigure(tip, true, true);
                context.LineTo(root + wing, true, false);
                context.LineTo(root - wing, true, false);
            }
            triangle.Freeze();
            arrow = triangle;
        }
        return new(line, arrow, label);
    }

    private static Vector Unit(Vector vector) => vector / vector.Length;

    internal static bool Intersects(Geometry shape, Geometry area) => shape.FillContainsWithDetail(area) != IntersectionDetail.Empty;
}
