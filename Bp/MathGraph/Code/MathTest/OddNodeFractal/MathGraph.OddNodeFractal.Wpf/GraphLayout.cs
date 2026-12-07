using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MathGraph.OddNodeFractal.Wpf.Model;

namespace MathGraph.OddNodeFractal.Wpf;

internal sealed class GraphLayout
{
    private const double NodeWidth = 62;
    private const double NodeHeight = 36;
    private const double ColumnGap = 56;
    private const double RowGap = 42;
    private const double Padding = 24;
    private const double Header = 28;

    private readonly Dictionary<string, Item> items = new(StringComparer.Ordinal);
    private readonly List<Item> groups = [];
    private readonly List<Item> nodes = [];
    private readonly List<Connection> connections = [];

    internal IReadOnlyList<Item> Groups => groups;
    internal IReadOnlyList<Item> Nodes => nodes;
    internal IReadOnlyList<Connection> Connections => connections;
    internal Rect Bounds { get; }

    internal GraphLayout(OddGraph graph)
    {
        var root = new Item("root", null, true, false);
        items.Add(root.Path, root);
        // Expanded paths are emitted parent-first by the model.
        foreach (string path in graph.ExpandedPaths)
            groups.Add(AddItem(path, true, false));
        foreach (var vertex in graph.Vertices)
            AddItem(vertex.Id, false, vertex.IsBoundary).Degree = graph.GetDegree(vertex.Id);

        // Count only edges crossing a group's boundary; internal edges must not affect its direction.
        foreach (var edge in graph.Edges)
        {
            var source = items[edge.Source.VertexId];
            var target = items[edge.Target.VertexId];
            if (source.Parent != target.Parent)
                VisitCrossingGroups(source, target, CountExit, CountEntry);
        }

        for (int i = groups.Count - 1; i >= 0; i--)
            MeasureGroup(groups[i]);
        MeasureGroup(root);

        const double boundaryGap = 76;
        PlaceItem(root, new Point(NodeWidth + boundaryGap, 0));
        ArrangeChildren(root);
        foreach (var group in groups)
            ArrangeChildren(group);
        double outputX = root.Bounds.Right + boundaryGap;
        PlaceBoundary("S0", 0, root.Bounds.Height / 3);
        PlaceBoundary("S1", 0, root.Bounds.Height * 2 / 3);
        PlaceBoundary("T", outputX, root.Bounds.Height / 2);
        Bounds = new Rect(0, 0, outputX + NodeWidth, root.Bounds.Height);

        foreach (var edge in graph.Edges)
            connections.Add(Route(edge));

        static void CountExit(Item group) => group.Outgoing++;
        static void CountEntry(Item group) => group.Incoming++;
    }

    internal Rect GetBounds(string path) => items[path].Bounds;

    private Item AddItem(string path, bool isGroup, bool isBoundary)
    {
        int separator = path.LastIndexOf('/');
        var parent = separator < 0 ? null : items[path[..separator]];
        var item = new Item(path, parent, isGroup, isBoundary);
        items.Add(path, item);
        if (parent is not null)
        {
            int index = int.Parse(path.AsSpan(separator + 1), CultureInfo.InvariantCulture);
            parent.Children!.Add(index, item);
        }
        return item;
    }

    private static void VisitCrossingGroups(Item source, Item target, Action<Item> exit, Action<Item> enter)
    {
        var from = source.Parent;
        var to = target.Parent;
        while (from != to)
        {
            int fromDepth = from?.Depth ?? -1;
            int toDepth = to?.Depth ?? -1;
            if (from is not null && fromDepth >= toDepth)
            {
                exit(from);
                from = from.Parent;
            }
            if (to is not null && toDepth >= fromDepth)
            {
                enter(to);
                to = to.Parent;
            }
        }
    }

    private static void MeasureGroup(Item item)
    {
        var children = item.Children!;
        int columnCount = children.Count / 2 + 1;
        double width = (columnCount - 1) * ColumnGap + 2 * Padding;
        double height = 0;
        for (int i = 0; i < columnCount; i++)
        {
            var column = GetColumn(children, i);
            width += column.Width;
            height = Math.Max(height, column.Height);
        }
        item.Size = new Size(width, height + 2 * Padding + Header);
    }

    private void ArrangeChildren(Item item)
    {
        var children = item.Children!;
        int columnCount = children.Count / 2 + 1;
        double x = item.Bounds.X + Padding;
        for (int i = 0; i < columnCount; i++)
        {
            var column = GetColumn(children, item.IsReversed ? columnCount - 1 - i : i);
            double y = item.Bounds.Y + Header + (item.Size.Height - Header - column.Height) / 2;
            PlaceItem(column.First, new Point(x + (column.Width - column.First.Size.Width) / 2, y));
            if (column.Second is { } second)
                PlaceItem(second, new Point(x + (column.Width - second.Size.Width) / 2, y + column.First.Size.Height + RowGap));
            x += column.Width + ColumnGap;
        }
    }

    private static Column GetColumn(Dictionary<int, Item> children, int columnIndex)
    {
        // Each template column contains an indexed pair, except for the last single vertex.
        int first = columnIndex * 2;
        return new Column(children[first], children.GetValueOrDefault(first + 1));
    }

    private void PlaceItem(Item item, Point origin)
    {
        item.Bounds = new Rect(origin, item.Size);
        if (!item.IsGroup)
            nodes.Add(item);
    }

    private void PlaceBoundary(string path, double x, double centerY)
    {
        PlaceItem(items[path], new Point(x, centerY - NodeHeight / 2));
    }

    private Connection Route(Edge edge)
    {
        var source = items[edge.Source.VertexId];
        var target = items[edge.Target.VertexId];
        var start = new Point(source.Bounds.Right, PortY(source, edge.Source.Index, source.Degree.Outgoing));
        var end = new Point(target.Bounds.Left, PortY(target, edge.Target.Index, target.Degree.Incoming));
        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            context.BeginFigure(start, false, false);
            var previous = start;
            if (source.Parent != target.Parent)
            {
                var entries = new List<Point>();
                VisitCrossingGroups(source, target, group =>
                {
                    if (group.Parent is not null)
                        Connect(new Point(group.Bounds.Right, start.Y));
                }, group =>
                {
                    if (group.Parent is not null)
                        entries.Add(new Point(group.Bounds.Left, end.Y));
                });
                for (int i = entries.Count - 1; i >= 0; i--)
                    Connect(entries[i]);
            }
            Connect(end);

            void Connect(Point next)
            {
                double dx = next.X - previous.X;
                double bend = dx > 0 ? Math.Min(72, dx * 0.45) : 26;
                context.BezierTo(previous + new Vector(bend, 0), next - new Vector(bend, 0), next, true, false);
                previous = next;
            }
        }
        line.Freeze();
        return new Connection(line, end);
    }

    private static double PortY(Item item, int index, int count) =>
        item.Bounds.Top + NodeHeight * (index + 1) / (count + 1);

    internal sealed class Item(string path, Item? parent, bool isGroup, bool isBoundary)
    {
        internal string Path { get; } = path;
        internal string Label { get; } = path[(path.LastIndexOf('/') + 1)..];
        internal Item? Parent { get; } = parent;
        internal int Depth { get; } = parent is null ? 0 : parent.Depth + 1;
        internal bool IsGroup { get; } = isGroup;
        internal bool IsBoundary { get; } = isBoundary;
        internal bool IsReversed => Parent is not null && Incoming < Outgoing;
        internal int Incoming { get; set; }
        internal int Outgoing { get; set; }
        internal Degree Degree { get; set; }
        internal Dictionary<int, Item>? Children { get; } = isGroup ? [] : null;
        internal Size Size { get; set; } = isGroup ? default : new Size(NodeWidth, NodeHeight);
        internal Rect Bounds { get; set; }
    }

    private readonly record struct Column(Item First, Item? Second)
    {
        internal double Width => Math.Max(First.Size.Width, Second?.Size.Width ?? 0);
        internal double Height => First.Size.Height + (Second is null ? 0 : Second.Size.Height + RowGap);
    }

    internal sealed record Connection(StreamGeometry Line, Point Tip);
}
