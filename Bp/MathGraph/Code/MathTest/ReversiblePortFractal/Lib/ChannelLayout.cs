namespace MathGraph.ReversiblePortFractal.Lib;

/// <summary>A point in unscaled layout coordinates.</summary>
public readonly record struct LayoutPoint(double X, double Y);

/// <summary>A module box in unscaled layout coordinates.</summary>
public readonly record struct LayoutBox(double X, double Y, double Width, double Height)
{
    /// <summary>The right boundary.</summary>
    public double Right => X + Width;

    /// <summary>The bottom boundary.</summary>
    public double Bottom => Y + Height;

    /// <summary>The geometric center.</summary>
    public LayoutPoint Center => new(X + Width / 2, Y + Height / 2);
}

/// <summary>A real edge, with horizontal leads on either side of its channel segment.</summary>
public readonly record struct EdgeRoute(Edge Edge, LayoutPoint Start, LayoutPoint ChannelStart,
    LayoutPoint ChannelEnd, LayoutPoint End, double Fan);

/// <summary>Measures nested slots and routes actual edges through the channels of their owning modules.</summary>
public sealed class ChannelLayout
{
    /// <summary>World radius used for the visible leaf and its port contacts.</summary>
    public const double NodeRadius = 16;

    private const double LeafWidth = 64;
    private const double LeafHeight = 42;
    private const double RowGap = 14;
    private const double SidePadding = 22;
    private const double TitleSpace = 27;
    private const double BottomPadding = 16;
    private const double OutsideX = 80;
    private const double OutsideY = 12;

    private sealed class Slot(string path, Module? module, Slot? parent, int columnIndex)
    {
        internal string Path { get; } = path;
        internal Module? Module { get; } = module;
        internal Slot? Parent { get; } = parent;
        internal int ColumnIndex { get; } = columnIndex;
        internal Column[] Columns { get; set; } = [];
        internal LayoutBox Box { get; set; } = new(0, 0, LeafWidth, LeafHeight);
    }

    private sealed class Column(Slot[] slots)
    {
        internal Slot[] Slots { get; } = slots;
        internal double Left { get; set; }
        internal double Width { get; set; }
        internal double Height { get; set; }
        internal int EdgeCount { get; set; }
        internal double Fan { get; set; }
        internal double Gap { get; set; }
    }

    /// <summary>Centers of actual vertices, including external vertices.</summary>
    public IReadOnlyDictionary<string, LayoutPoint> Nodes { get; }

    /// <summary>Expanded slot boxes in parent-before-child order, excluding the root.</summary>
    public IReadOnlyList<(Module Module, LayoutBox Box)> Containers { get; }

    /// <summary>One route per real edge, in model edge order.</summary>
    public IReadOnlyList<EdgeRoute> Routes { get; }

    /// <summary>Size of the drawing, including external vertices.</summary>
    public LayoutPoint Extent { get; }

    /// <summary>Builds a geometry snapshot without changing the graph.</summary>
    public ChannelLayout(ReversibleGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var root = new Slot("root", graph.Modules["root"], null, 0);
        var modules = new List<Slot> { root };
        var leaves = new Dictionary<string, Slot>(StringComparer.Ordinal);
        var inputs = new Dictionary<Port, Slot>();
        var outputs = new Dictionary<Port, Slot>();
        for (int i = 0; i < modules.Count; i++)
        {
            var slot = modules[i];
            var module = graph.Modules[slot.Path];
            // A real port belongs to one boundary chain. Its outermost slot owns the lead.
            foreach (var port in module.Boundary.Inputs) inputs.TryAdd(port, slot);
            foreach (var port in module.Boundary.Outputs) outputs.TryAdd(port, slot);
            slot.Columns = module.Columns.Select((column, index) => new Column(column.Select(path =>
            {
                var child = new Slot(path, graph.Modules.GetValueOrDefault(path), slot, index);
                if (child.Module is null) leaves.Add(path, child);
                else modules.Add(child);
                return child;
            }).ToArray())).ToArray();
        }

        var owners = new (Slot? Source, Slot? Target)[graph.Edges.Count];
        for (int i = 0; i < graph.Edges.Count; i++)
        {
            var edge = graph.Edges[i];
            var source = outputs.GetValueOrDefault(edge.Source) ?? leaves.GetValueOrDefault(edge.Source.Vertex);
            var target = inputs.GetValueOrDefault(edge.Target) ?? leaves.GetValueOrDefault(edge.Target.Vertex);
            owners[i] = (source, target);
            if (source?.Parent is { } parent) parent.Columns[source.ColumnIndex].EdgeCount++;
        }

        for (int i = modules.Count - 1; i >= 0; i--) Measure(modules[i]);
        root.Box = root.Box with { X = OutsideX, Y = OutsideY };
        Extent = new(root.Box.Width + 2 * OutsideX, root.Box.Height + 2 * OutsideY);
        var containers = new List<(Module Module, LayoutBox Box)>();
        foreach (var slot in modules)
        {
            PlaceChildren(slot);
            if (slot.Parent is not null && slot.Module is { } module) containers.Add((module, slot.Box));
        }

        var nodes = leaves.ToDictionary(item => item.Key, item => item.Value.Box.Center, StringComparer.Ordinal);
        var routes = new EdgeRoute[owners.Length];
        for (int i = 0; i < routes.Length; i++)
        {
            var edge = graph.Edges[i];
            var (source, target) = owners[i];
            if (source is null)
            {
                var end = Contact(edge.Target, true, graph, nodes);
                var center = new LayoutPoint(26, end.Y);
                nodes.Add(edge.Source.Vertex, center);
                routes[i] = new(edge, center with { X = center.X + NodeRadius },
                    new(root.Box.X - 16, end.Y), new(root.Box.X, end.Y), end, 1);
            }
            else if (target is null)
            {
                var start = Contact(edge.Source, false, graph, nodes);
                var center = new LayoutPoint(Extent.X - 26, start.Y);
                nodes.Add(edge.Target.Vertex, center);
                routes[i] = new(edge, start, new(root.Box.Right, start.Y),
                    new(root.Box.Right + 16, start.Y), center with { X = center.X - NodeRadius }, 1);
            }
            else
            {
                var start = Contact(edge.Source, false, graph, nodes);
                var end = Contact(edge.Target, true, graph, nodes);
                var sourceColumn = source.Parent!.Columns[source.ColumnIndex];
                var targetColumn = target.Parent!.Columns[target.ColumnIndex];
                // Boundary leaves are in the first/last column at every level. Keeping each lead at
                // its port Y crosses those portals in order, without entering any sibling slot.
                routes[i] = new(edge, start, new(sourceColumn.Left + sourceColumn.Width, start.Y),
                    new(targetColumn.Left, end.Y), end, sourceColumn.Fan);
            }
        }

        Nodes = new System.Collections.ObjectModel.ReadOnlyDictionary<string, LayoutPoint>(nodes);
        Containers = containers.AsReadOnly();
        Routes = Array.AsReadOnly(routes);
    }

    private static LayoutPoint Contact(Port port, bool input, ReversibleGraph graph, Dictionary<string, LayoutPoint> nodes)
    {
        var center = nodes[port.Vertex];
        var degree = graph.Vertices[port.Vertex].Degree;
        int count = input ? degree.Incoming : degree.Outgoing;
        double dy = (port.Index - (count - 1) / 2.0) * Math.Min(6, 24.0 / Math.Max(1, count - 1));
        double dx = Math.Sqrt(NodeRadius * NodeRadius - dy * dy);
        return new(center.X + (input ? -dx : dx), center.Y + dy);
    }

    private static void Measure(Slot slot)
    {
        double width = 2 * SidePadding;
        double bodyHeight = 0;
        for (int i = 0; i < slot.Columns.Length; i++)
        {
            var column = slot.Columns[i];
            column.Width = column.Slots.Max(child => child.Box.Width);
            column.Height = column.Slots.Sum(child => child.Box.Height) + (column.Slots.Length - 1) * RowGap;
            if (i + 1 < slot.Columns.Length)
            {
                column.Fan = (double)column.EdgeCount / Math.Min(column.Slots.Length, slot.Columns[i + 1].Slots.Length);
                column.Gap = 54 + 22 * Math.Sqrt(column.Fan);
            }
            width += column.Width + column.Gap;
            bodyHeight = Math.Max(bodyHeight, column.Height);
        }
        slot.Box = new(0, 0, width, TitleSpace + bodyHeight + BottomPadding);
    }

    private static void PlaceChildren(Slot slot)
    {
        double x = slot.Box.X + SidePadding;
        double bodyHeight = slot.Box.Height - TitleSpace - BottomPadding;
        foreach (var column in slot.Columns)
        {
            column.Left = x;
            double y = slot.Box.Y + TitleSpace + (bodyHeight - column.Height) / 2;
            foreach (var child in column.Slots)
            {
                child.Box = child.Box with { X = x + (column.Width - child.Box.Width) / 2, Y = y };
                y += child.Box.Height + RowGap;
            }
            x += column.Width + column.Gap;
        }
    }
}
