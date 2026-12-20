using System.Windows;
using MathGraph.PortSkeleton.Lib;

namespace MathGraph.PortSkeleton.Wpf;

internal sealed class ChannelLayout
{
    internal const double Radius = 17;
    private const double Padding = 16;
    private const double Header = 38;
    private const double RowGap = 12;
    private const double ChannelWidth = 112;
    private const double Outside = 76;

    private sealed class Slot(string path, Column[] columns)
    {
        internal string Path { get; } = path;
        internal Column[] Columns { get; } = columns;
        internal Rect Box { get; set; } = new(0, 0, 64, 46);
    }

    private sealed class Column(Slot[] slots)
    {
        internal Slot[] Slots { get; } = slots;
        internal double Width { get; } = slots.Max(slot => slot.Box.Width);
        internal double Height { get; } = slots.Sum(slot => slot.Box.Height) + (slots.Length - 1) * RowGap;
    }

    internal readonly record struct Route(Edge Edge, Point Start, Point Exit, Point Entry, Point End);

    internal Dictionary<string, Point> Nodes { get; } = new(StringComparer.Ordinal);
    internal List<(Module Module, Rect Box)> Frames { get; } = [];
    internal Route[] Routes { get; }
    internal Size Extent { get; }

    internal ChannelLayout(PortGraph graph)
    {
        var bands = new Dictionary<string, (double Left, double Right)>(StringComparer.Ordinal);
        var root = Measure(PortGraph.Root);
        Place(root, Outside, Padding);
        Extent = new(root.Box.Width + 2 * Outside, root.Box.Height + 2 * Padding);
        Routes = graph.Edges.Select(RouteEdge).ToArray();

        Slot Measure(string path)
        {
            if (!graph.Modules.TryGetValue(path, out var module)) return new(path, []);
            var columns = module.Layers.Select(layer => new Column(layer.Select(Measure).ToArray())).ToArray();
            return new(path, columns)
            {
                Box = new(0, 0, columns.Sum(column => column.Width) + 2 * (Padding + ChannelWidth),
                    Header + columns.Max(column => column.Height) + Padding)
            };
        }

        void Place(Slot slot, double left, double top)
        {
            slot.Box = new(left, top, slot.Box.Width, slot.Box.Height);
            if (slot.Columns.Length == 0)
            {
                Nodes.Add(slot.Path, Center(slot.Box));
                return;
            }

            Frames.Add((graph.Modules[slot.Path], slot.Box));
            double x = left + Padding;
            foreach (var column in slot.Columns)
            {
                double y = top + Header + (slot.Box.Height - Header - Padding - column.Height) / 2;
                foreach (var child in column.Slots)
                {
                    bands.Add(child.Path, (x, x + column.Width));
                    Place(child, x + (column.Width - child.Box.Width) / 2, y);
                    y += child.Box.Height + RowGap;
                }
                x += column.Width + ChannelWidth;
            }
        }

        Route RouteEdge(Edge edge)
        {
            if (edge.Owner is { } owner)
            {
                var start = Contact(edge.Source, false);
                var end = Contact(edge.Target, true);
                var source = bands[ImmediateSlot(edge.Source.Vertex, owner)];
                var target = bands[ImmediateSlot(edge.Target.Vertex, owner)];
                // Resolved endpoints are on their slot's outer layer through every nested boundary.
                // Leads stay horizontal until the channel between the owner's two adjacent layers.
                return new(edge, start, new(source.Right + 8, start.Y), new(target.Left - 8, end.Y), end);
            }

            if (graph.Vertices[edge.Source.Vertex].Role == VertexRole.Source)
            {
                var end = Contact(edge.Target, true);
                Nodes.Add(edge.Source.Vertex, new(Outside / 2, end.Y));
                return new(edge, Contact(edge.Source, false), new(root.Box.Left - 14, end.Y),
                    new(root.Box.Left, end.Y), end);
            }

            var from = Contact(edge.Source, false);
            Nodes.Add(edge.Target.Vertex, new(Extent.Width - Outside / 2, from.Y));
            return new(edge, from, new(root.Box.Right, from.Y), new(root.Box.Right + 14, from.Y), Contact(edge.Target, true));
        }

        Point Contact(Port port, bool input)
        {
            var center = Nodes[port.Vertex];
            var degree = graph.Vertices[port.Vertex].Degree;
            int count = input ? degree.Incoming : degree.Outgoing;
            double y = (port.Index - (count - 1) / 2.0) * 7;
            double x = Math.Sqrt(Radius * Radius - y * y);
            return center + new Vector(input ? -x : x, y);
        }
    }

    internal static Point Center(Rect box) => new(box.Left + box.Width / 2, box.Top + box.Height / 2);

    private static string ImmediateSlot(string path, string owner)
    {
        int end = path.IndexOf('/', owner.Length + 1);
        return end < 0 ? path : path[..end];
    }
}
