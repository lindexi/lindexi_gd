using System.Windows;
using MathGraph.LayeredFractal.Wpf.Model;

namespace MathGraph.LayeredFractal.Wpf;

internal sealed class GraphLayout
{
    private const double NodeWidth = 92;
    private const double NodeHeight = 48;
    private const double ColumnGap = 58;
    private const double RowGap = 32;
    private const double Inset = 14;
    private const double GroupPadding = 17;
    private const double GroupHeader = 38;
    private const double LayerHeader = 32;
    internal const double BoundaryWidth = 50;

    private static readonly string[][] TemplateLayers =
    [
        ["A", "B"], ["X", "Y", "Z"], ["P", "Q", "R"], ["U", "V"], ["W"],
    ];

    private readonly Dictionary<string, Item> items = new(StringComparer.Ordinal);
    private readonly List<Item> groups = [];
    private readonly List<Item> nodes = [];
    private readonly List<Layer> layers = [];
    private readonly List<Connection> connections = [];

    internal GraphLayout(LayeredGraph graph)
    {
        var expanded = graph.ExpandedPaths.ToHashSet(StringComparer.Ordinal);
        var root = Measure("root");
        const double boundaryGap = 54;
        Arrange(root, new Point(BoundaryWidth + boundaryGap, 0));

        double center = (root.Bounds.Bottom + GroupHeader + LayerHeader) / 2;
        AddBoundary("S0", 0, center - (NodeHeight + RowGap) / 2);
        AddBoundary("S1", 0, center + (NodeHeight + RowGap) / 2);
        AddBoundary("T", root.Bounds.Right + boundaryGap, center);
        Bounds = new Rect(0, 0, root.Bounds.Right + boundaryGap + BoundaryWidth, root.Bounds.Height);

        foreach (var edge in graph.Edges)
        {
            var source = items[edge.Source.VertexId];
            var target = items[edge.Target.VertexId];
            var from = source;
            var to = target;
            // Ascend only to the sibling columns that share the edge's routing gap.
            while (from.Parent != to.Parent)
            {
                if (from.Depth > to.Depth)
                    from = from.Parent!;
                else if (from.Depth < to.Depth)
                    to = to.Parent!;
                else
                {
                    from = from.Parent!;
                    to = to.Parent!;
                }
            }

            connections.Add(new Connection(
                GetPort(source, edge.Source.Index, outgoing: true), from.Column.Right,
                to.Column.Left, GetPort(target, edge.Target.Index, outgoing: false)));
        }

        Item Measure(string path, Item? parent = null)
        {
            var item = new Item(path, graph.GetDegree(path), parent, isBoundary: false);
            items.Add(path, item);
            if (parent is not null && !expanded.Contains(path))
            {
                nodes.Add(item);
                return item;
            }

            item.Orientation = graph.GetDirection(path);
            groups.Add(item);
            for (int index = 0; index < TemplateLayers.Length; index++)
            {
                int templateIndex = item.Orientation == Direction.Forward ? index : TemplateLayers.Length - 1 - index;
                var children = TemplateLayers[templateIndex].Select(name => Measure(path + "/" + name, item)).ToArray();
                item.Columns.Add(new Column(children));
            }

            item.Size = new Size(
                2 * GroupPadding + item.Columns.Sum(column => column.Width) + ColumnGap * (item.Columns.Count - 1),
                GroupHeader + LayerHeader + item.Columns.Max(column => column.Height) + GroupPadding);
            return item;
        }

        void AddBoundary(string path, double x, double centerY)
        {
            var item = new Item(path, graph.GetDegree(path), parent: null, isBoundary: true)
            {
                Bounds = new Rect(x, centerY - NodeHeight / 2, BoundaryWidth, NodeHeight),
            };
            item.Column = item.Bounds;
            items.Add(path, item);
            nodes.Add(item);
        }
    }

    internal Rect Bounds { get; }
    internal IReadOnlyList<Item> Groups => groups;
    internal IReadOnlyList<Item> Nodes => nodes;
    internal IReadOnlyList<Layer> Layers => layers;
    internal IReadOnlyList<Connection> Connections => connections;

    internal Item? Find(string path) => items.GetValueOrDefault(path);

    private void Arrange(Item group, Point origin)
    {
        group.Bounds = new Rect(origin, group.Size);
        if (group.Parent is null)
            group.Column = group.Bounds;

        double x = origin.X + GroupPadding;
        double top = origin.Y + GroupHeader;
        double contentHeight = group.Size.Height - GroupHeader - LayerHeader - GroupPadding;
        for (int i = 0; i < group.Columns.Count; i++)
        {
            var column = group.Columns[i];
            var band = new Rect(x, top, column.Width, LayerHeader + contentHeight + 6);
            layers.Add(new Layer(band, i + 1, column.Children.Length, group.Depth));
            double y = top + LayerHeader + (contentHeight - column.Height) / 2;
            foreach (var child in column.Children)
            {
                var position = new Point(x + (column.Width - child.Size.Width) / 2, y);
                child.Column = band;
                if (child.Orientation.HasValue)
                    Arrange(child, position);
                else
                    child.Bounds = new Rect(position, child.Size);
                y += child.Size.Height + RowGap;
            }

            x += column.Width + ColumnGap;
        }
    }

    internal static Point GetPort(Item item, int index, bool outgoing)
    {
        var bounds = item.Bounds;
        int count = outgoing ? item.Degree.Outgoing : item.Degree.Incoming;
        return new Point(outgoing ? bounds.Right : bounds.Left, bounds.Top + bounds.Height * (index + 1) / (count + 1));
    }

    internal sealed class Item(string path, Degree degree, Item? parent, bool isBoundary)
    {
        internal string Path { get; } = path;
        internal string Name { get; } = path[(path.LastIndexOf('/') + 1)..];
        internal Degree Degree { get; } = degree;
        internal Item? Parent { get; } = parent;
        internal bool IsBoundary { get; } = isBoundary;
        internal int Depth { get; } = parent is null ? 0 : parent.Depth + 1;
        internal Direction? Orientation { get; set; }
        internal List<Column> Columns { get; } = [];
        internal bool CanExpand => Degree is { Incoming: 1, Outgoing: 2 } or { Incoming: 2, Outgoing: 1 };
        internal Size Size { get; set; } = new(NodeWidth, NodeHeight);
        internal Rect Bounds { get; set; }
        internal Rect Column { get; set; }
    }

    internal sealed class Column(Item[] children)
    {
        internal Item[] Children { get; } = children;
        internal double Width { get; } = children.Max(child => child.Size.Width) + 2 * Inset;
        internal double Height { get; } = children.Sum(child => child.Size.Height) + RowGap * (children.Length - 1);
    }

    internal readonly record struct Layer(Rect Bounds, int Index, int Width, int Depth);
    internal readonly record struct Connection(Point Start, double Exit, double Entry, Point End);
}
