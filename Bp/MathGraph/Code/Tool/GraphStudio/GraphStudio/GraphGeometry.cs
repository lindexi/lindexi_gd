using System.Windows;
using System.Windows.Media;

namespace GraphStudio;

internal sealed record EdgePath(Geometry Line, Geometry? Arrow, Point Label);

internal static class GraphGeometry
{
    internal const double Radius = 22;
    internal const double HeaderHeight = 30;

    internal static bool IsExpanded(Vertex vertex) => vertex.Container is { Collapsed: false };
    internal static Rect Frame(Vertex vertex) => vertex.Container is { Collapsed: false } c
        ? new Rect(vertex.X - c.Width / 2, vertex.Y - c.Height / 2, c.Width, c.Height)
        : new Rect(vertex.X - Radius, vertex.Y - Radius, Radius * 2, Radius * 2);

    internal static Rect Content(Vertex vertex)
    {
        var frame = Frame(vertex);
        return new Rect(frame.Left, frame.Top + HeaderHeight, frame.Width, frame.Height - HeaderHeight);
    }

    internal static Geometry SelectableOutline(Vertex vertex)
    {
        var outline = Outline(vertex);
        if (!IsExpanded(vertex)) return outline;
        var interior = Content(vertex);
        double inset = Math.Max(1, vertex.HasBorder ? vertex.BorderWidth / 2 : 0);
        if (interior.Width <= 2 * inset || interior.Height <= inset) return outline;
        interior = new Rect(interior.X + inset, interior.Y, interior.Width - 2 * inset, interior.Height - inset);
        return new CombinedGeometry(GeometryCombineMode.Exclude, outline, new RectangleGeometry(interior));
    }

    internal static bool IsPort(Vertex vertex, Point point, double tolerance)
    {
        if (!IsExpanded(vertex)) return Outline(vertex).FillContains(point);
        var frame = Frame(vertex);
        double border = (vertex.HasBorder ? vertex.BorderWidth / 2 : 0) + tolerance;
        frame.Inflate(border, border);
        if (!frame.Contains(point)) return false;
        var body = Content(vertex);
        return point.Y <= body.Top || point.X <= body.Left + border || point.X >= body.Right - border || point.Y >= body.Bottom - border;
    }

    internal static Rect Resize(Rect original, Rect members, int corner, Vector shift)
    {
        bool left = (corner & 1) == 0, top = (corner & 2) == 0;
        double x1 = original.Left, x2 = original.Right, y1 = original.Top, y2 = original.Bottom;
        if (left) x1 = Math.Min(x1 + shift.X, Math.Min(x2 - 64, members.IsEmpty ? double.PositiveInfinity : Math.Max(x1, members.Left)));
        else x2 = Math.Max(x2 + shift.X, Math.Max(x1 + 64, members.IsEmpty ? double.NegativeInfinity : Math.Min(x2, members.Right)));
        if (top) y1 = Math.Min(y1 + shift.Y, Math.Min(y2 - 56, members.IsEmpty ? double.PositiveInfinity : Math.Max(y1, members.Top - HeaderHeight)));
        else y2 = Math.Max(y2 + shift.Y, Math.Max(y1 + 56, members.IsEmpty ? double.NegativeInfinity : Math.Min(y2, members.Bottom)));
        return new Rect(new Point(x1, y1), new Point(x2, y2));
    }

    internal static Geometry Outline(Vertex vertex)
    {
        double border = vertex.HasBorder ? vertex.BorderWidth / 2 : 0;
        if (!IsExpanded(vertex)) return new EllipseGeometry(vertex.Position, Radius + border, Radius + border);
        var bounds = Frame(vertex);
        bounds.Inflate(border, border);
        return new RectangleGeometry(bounds);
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
        double r1 = Extent(first, axis);
        double r2 = Extent(second, -axis);
        double gap = width / 2;
        double bend = distance > r1 + r2 + 2 * gap ? lane :
            Math.CopySign(Math.Max(r1, r2) * 2 + 2 * gap + Math.Abs(lane), lane == 0 ? 1 : lane);
        var c1 = a + axis * Math.Max(distance / 3, r1 + gap) + normal * bend;
        var c2 = b - axis * Math.Max(distance / 3, r2 + gap) + normal * bend;
        var u1 = Unit(c1 - a);
        var u2 = Unit(c2 - b);
        r1 = Extent(first, u1);
        r2 = Extent(second, u2);
        var start = a + u1 * (r1 + gap);
        var end = b + u2 * (r2 + gap);
        c1 = a + u1 * Math.Max((c1 - a).Length, r1 + gap + 9 + width);
        c2 = b + u2 * Math.Max((c2 - b).Length, r2 + gap + 9 + width);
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

    private static double Extent(Vertex vertex, Vector direction)
    {
        double border = vertex.HasBorder ? vertex.BorderWidth / 2 : 0;
        if (vertex.Container is not { Collapsed: false } c) return Radius + border;
        return Math.Min((c.Width / 2 + border) / Math.Abs(direction.X), (c.Height / 2 + border) / Math.Abs(direction.Y));
    }

    private static Vector Unit(Vector vector) => vector / vector.Length;

    internal static bool Intersects(Geometry shape, Geometry area) => shape.FillContainsWithDetail(area) != IntersectionDetail.Empty;
}
