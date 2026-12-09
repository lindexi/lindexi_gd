using System.Windows;

namespace GraphStudio;

internal sealed class GraphProjection
{
    private readonly Dictionary<Guid, Vertex> _proxies = [];
    internal Vertex[] Visible { get; }

    internal GraphProjection(GraphDocument document)
    {
        var layers = new List<(Vertex Vertex, int Depth)>();
        foreach (var vertex in document.Vertices.Values)
        {
            var visible = vertex;
            int depth = 0;
            foreach (var parent in document.Ancestors(vertex))
            {
                depth++;
                if (document.Vertices[parent].Container is { Collapsed: true }) visible = document.Vertices[parent];
            }
            _proxies.Add(vertex.Id, visible);
            if (visible.Id == vertex.Id) layers.Add((vertex, depth));
        }
        Visible = layers.OrderBy(item => item.Depth).Select(item => item.Vertex).ToArray();
    }

    internal bool IsVisible(Guid id) => _proxies[id].Id == id;
    internal Vertex Endpoint(Guid id) => _proxies[id];

    internal Guid? Target(Point center, IReadOnlyDictionary<Guid, Vertex> moving)
    {
        for (int i = Visible.Length - 1; i >= 0; i--)
        {
            var vertex = Visible[i];
            if (!moving.ContainsKey(vertex.Id) && GraphGeometry.IsExpanded(vertex) && GraphGeometry.Content(vertex).Contains(center))
                return vertex.Id;
        }
        return null;
    }

    internal static HashSet<Guid> Roots(GraphDocument document, HashSet<Guid> selection) =>
        selection.Where(id => document.Vertices.TryGetValue(id, out var vertex) && !document.Ancestors(vertex).Any(selection.Contains)).ToHashSet();
}
