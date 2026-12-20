using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;

namespace GraphStudio;

internal sealed record Naming(bool Enabled, string Start, string Index)
{
    internal static Naming Default { get; } = new(true, "A", "0");

    internal bool TryRead(out NameSequence sequence, out BigInteger index)
    {
        index = default;
        return NameSequence.TryParse(Start, out sequence) &&
            BigInteger.TryParse(Index, NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }
}

internal sealed record Vertex(Guid Id, double X, double Y, string Text, double FontSize, uint Fill, bool HasBorder, uint Border, double BorderWidth)
{
    internal Point Position => new(X, Y);
}

internal sealed record Edge(Guid Id, Guid From, Guid To, bool Directed, string Text, double FontSize, uint Color, double Width);

internal sealed record GraphData(int Version, Naming Naming, Vertex[] Vertices, Edge[] Edges);

internal sealed class GraphDocument
{
    private readonly Dictionary<Guid, Vertex> _vertices = [];
    private readonly Dictionary<Guid, Edge> _edges = [];

    internal IReadOnlyDictionary<Guid, Vertex> Vertices => _vertices;
    internal IReadOnlyDictionary<Guid, Edge> Edges => _edges;
    internal Naming Naming { get; private set; } = Naming.Default;

    internal Vertex AddVertex(Point position)
    {
        var text = string.Empty;
        if (Naming.Enabled && Naming.TryRead(out var sequence, out var index))
        {
            text = sequence.At(index);
            Naming = Naming with { Index = (index + 1).ToString(CultureInfo.InvariantCulture) };
        }

        var vertex = new Vertex(Guid.NewGuid(), position.X, position.Y, text, 14, 0xFFEAF3FF, true, 0xFF366598, 1.5);
        _vertices.Add(vertex.Id, vertex);
        return vertex;
    }

    internal Edge? AddEdge(Guid from, Guid to, bool directed)
    {
        if (from == to || !_vertices.ContainsKey(from) || !_vertices.ContainsKey(to)) return null;
        var edge = new Edge(Guid.NewGuid(), from, to, directed, string.Empty, 13, 0xFF415267, 2);
        _edges.Add(edge.Id, edge);
        return edge;
    }

    internal bool Delete(HashSet<Guid> ids)
    {
        bool changed = false;
        foreach (var edge in _edges.Values)
            if (ids.Contains(edge.Id) || ids.Contains(edge.From) || ids.Contains(edge.To))
                changed |= _edges.Remove(edge.Id);
        foreach (var id in ids) changed |= _vertices.Remove(id);
        return changed;
    }

    internal bool Replace(Vertex vertex)
    {
        if (_vertices[vertex.Id] == vertex) return false;
        _vertices[vertex.Id] = vertex;
        return true;
    }

    internal bool Replace(Edge edge)
    {
        if (_edges[edge.Id] == edge) return false;
        _edges[edge.Id] = edge;
        return true;
    }

    internal void EnableNaming(bool enabled) => Naming = Naming with { Enabled = enabled };

    internal bool RestartNaming(string start)
    {
        if (!NameSequence.TryParse(start, out _)) return false;
        Naming = new(Naming.Enabled, start, "0");
        return true;
    }

    internal GraphData Snapshot() => new(1, Naming, _vertices.Values.ToArray(), _edges.Values.ToArray());

    internal static GraphDocument Restore(GraphData? data)
    {
        if (data is null || data.Version != 1 || data.Naming is null || !data.Naming.TryRead(out _, out _) || data.Vertices is null || data.Edges is null)
            throw new InvalidDataException(Strings.Get("InvalidDocument"));

        var document = new GraphDocument { Naming = data.Naming };
        foreach (var vertex in data.Vertices)
        {
            if (vertex is null || vertex.Id == Guid.Empty || !ValidPosition(vertex.Position) ||
                vertex.Text is null || !ValidFont(vertex.FontSize) || !ValidWidth(vertex.BorderWidth) || !document._vertices.TryAdd(vertex.Id, vertex))
                throw new InvalidDataException(Strings.Format("InvalidVertex", vertex?.Id));
        }

        foreach (var edge in data.Edges)
        {
            if (edge is null || edge.Id == Guid.Empty || edge.From == edge.To || !document._vertices.ContainsKey(edge.From) ||
                !document._vertices.ContainsKey(edge.To) || document._vertices.ContainsKey(edge.Id) || edge.Text is null ||
                !ValidFont(edge.FontSize) || !ValidWidth(edge.Width) || !document._edges.TryAdd(edge.Id, edge))
                throw new InvalidDataException(Strings.Format("InvalidEdge", edge?.Id));
        }

        return document;
    }

    // The position must support one-unit geometry offsets on both axes.
    internal static bool ValidPosition(Point point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && point.X + 1 > point.X && point.Y + 1 > point.Y;

    internal static bool ValidFont(double value) => double.IsFinite(value) && value is >= 1 and <= 300;
    internal static bool ValidWidth(double value) => double.IsFinite(value) && value is > 0 and <= 100;
}
