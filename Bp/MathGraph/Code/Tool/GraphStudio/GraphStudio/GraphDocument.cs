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

internal sealed record Container(double Width, double Height, bool Collapsed = false);

internal sealed record Vertex(Guid Id, double X, double Y, string Text, double FontSize, uint Fill, bool HasBorder, uint Border, double BorderWidth,
    Guid? Parent = null, Container? Container = null, bool Dashed = false)
{
    internal Point Position => new(X, Y);
}

internal sealed record Edge(Guid Id, Guid From, Guid To, bool Directed, string Text, double FontSize, uint Color, double Width, bool Dashed = false);

internal sealed record CanvasText(Guid Id, double X, double Y, string Text, double FontSize, uint Color)
{
    internal Point Position => new(X, Y);
}

internal sealed record GraphData(int Version, Naming Naming, Vertex[] Vertices, Edge[] Edges, CanvasText[]? Texts = null);

internal sealed class GraphDocument
{
    private readonly Dictionary<Guid, Vertex> _vertices = [];
    private readonly Dictionary<Guid, Edge> _edges = [];

    internal IReadOnlyDictionary<Guid, Vertex> Vertices => _vertices;
    internal IReadOnlyDictionary<Guid, Edge> Edges => _edges;
    private readonly Dictionary<Guid, CanvasText> _texts = [];
    internal IReadOnlyDictionary<Guid, CanvasText> Texts => _texts;
    internal Naming Naming { get; private set; } = Naming.Default;

    internal CanvasText AddText(Point position, string value)
    {
        var text = new CanvasText(Guid.NewGuid(), position.X, position.Y, value, 16, 0xFF142439);
        _texts.Add(text.Id, text);
        return text;
    }

    internal bool Replace(CanvasText text)
    {
        if (_texts[text.Id] == text) return false;
        _texts[text.Id] = text;
        return true;
    }

    internal IEnumerable<Guid> Ancestors(Vertex vertex)
    {
        for (var parent = vertex.Parent; parent is Guid id; parent = _vertices[id].Parent) yield return id;
    }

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
        var removed = _vertices.Values.Where(v => ids.Contains(v.Id) || Ancestors(v).Any(ids.Contains)).Select(v => v.Id).ToHashSet();
        bool changed = false;
        foreach (var edge in _edges.Values)
            if (ids.Contains(edge.Id) || removed.Contains(edge.From) || removed.Contains(edge.To))
                changed |= _edges.Remove(edge.Id);
        foreach (var id in removed) changed |= _vertices.Remove(id);
        foreach (var id in ids) changed |= _texts.Remove(id);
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

    internal GraphData Snapshot() => new(2, Naming, _vertices.Values.ToArray(), _edges.Values.ToArray(), _texts.Values.ToArray());

    internal static GraphDocument Restore(GraphData? data)
    {
        if (data is null || data.Version is not (1 or 2) || data.Naming is null || !data.Naming.TryRead(out _, out _) || data.Vertices is null || data.Edges is null)
            throw new InvalidDataException(Strings.Get("InvalidDocument"));

        var document = new GraphDocument { Naming = data.Naming };
        foreach (var vertex in data.Vertices)
        {
            if (vertex is null || vertex.Id == Guid.Empty || !ValidPosition(vertex.Position) ||
                vertex.Text is null || (vertex.Container is Container c && (!ValidSize(c.Width, c.Height))) || !ValidFont(vertex.FontSize) || !ValidWidth(vertex.BorderWidth) || !document._vertices.TryAdd(vertex.Id, vertex))
                throw new InvalidDataException(Strings.Format("InvalidVertex", vertex?.Id));
        }

        var validated = new HashSet<Guid>();
        foreach (var vertex in data.Vertices)
        {
            var chain = new HashSet<Guid>();
            for (var current = vertex; !validated.Contains(current.Id);)
            {
                if (!chain.Add(current.Id)) throw new InvalidDataException(Strings.Format("InvalidParent", vertex.Id));
                if (current.Parent is not Guid parent) break;
                if (!document._vertices.TryGetValue(parent, out var next) || next.Container is null)
                    throw new InvalidDataException(Strings.Format("InvalidParent", current.Id));
                current = next;
            }
            validated.UnionWith(chain);
        }

        foreach (var edge in data.Edges)
        {
            if (edge is null || edge.Id == Guid.Empty || edge.From == edge.To || !document._vertices.ContainsKey(edge.From) ||
                !document._vertices.ContainsKey(edge.To) || document._vertices.ContainsKey(edge.Id) || edge.Text is null ||
                !ValidFont(edge.FontSize) || !ValidWidth(edge.Width) || !document._edges.TryAdd(edge.Id, edge))
                throw new InvalidDataException(Strings.Format("InvalidEdge", edge?.Id));
        }

        foreach (var text in data.Texts ?? [])
        {
            if (text is null || text.Id == Guid.Empty || !ValidPosition(text.Position) || string.IsNullOrWhiteSpace(text.Text) ||
                !ValidFont(text.FontSize) || document._vertices.ContainsKey(text.Id) || document._edges.ContainsKey(text.Id) ||
                !document._texts.TryAdd(text.Id, text)) throw new InvalidDataException(Strings.Format("InvalidText", text?.Id));
        }
        return document;
    }

    internal static bool ValidSize(double width, double height) => width >= 64 && height >= 56 &&
        ValidPosition(new Point(width, height));

    // The position must support one-unit geometry offsets on both axes.
    internal static bool ValidPosition(Point point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && point.X + 1 > point.X && point.Y + 1 > point.Y;

    internal static bool ValidFont(double value) => double.IsFinite(value) && value is >= 1 and <= 300;
    internal static bool ValidWidth(double value) => double.IsFinite(value) && value is > 0 and <= 100;
}
