namespace MathGraph.WideSixPlacement;

internal sealed record Leaf(string Id, int Inputs, int Outputs);
internal sealed record Port(string Vertex, int Index);
internal sealed record Edge(Port From, Port To);
internal sealed record Module(Leaf[] Leaves, Edge[] Edges, Port[][] Inputs, Port[] Outputs);

internal sealed class PlacementGraph
{
    private PlacementGraph(IEnumerable<Leaf> leaves, IEnumerable<Edge> edges)
    {
        Leaves = Array.AsReadOnly(leaves.OrderBy(l => l.Id, StringComparer.Ordinal).ToArray());
        Edges = Array.AsReadOnly(edges.ToArray());
    }

    internal IReadOnlyList<Leaf> Leaves { get; }
    internal IReadOnlyList<Edge> Edges { get; }

    internal static PlacementGraph Create() => new(
        [new("A", 1, 2), new("B", 1, 2), new("C", 2, 1), new("D", 2, 1), new("E", 2, 1)],
        [new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
         new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
         new(new("C", 0), new("E", 0)), new(new("D", 0), new("E", 1)),
         new(new("S0", 0), new("A", 0)), new(new("S1", 0), new("B", 0)), new(new("E", 0), new("T", 0))]);

    internal PlacementGraph Replace(string id, Module module)
    {
        var leaf = Leaves.Single(l => l.Id == id);
        if (leaf.Inputs != module.Inputs.Length || leaf.Outputs != module.Outputs.Length)
            throw new ArgumentException("The module must match the leaf's ordered boundary.", nameof(module));
        return new(Leaves.Where(l => l.Id != id).Concat(module.Leaves), Edges.SelectMany(Rewire).Concat(module.Edges));

        IEnumerable<Edge> Rewire(Edge edge)
        {
            var source = edge.From.Vertex == id ? module.Outputs[edge.From.Index] : edge.From;
            if (edge.To.Vertex == id)
            {
                foreach (var target in module.Inputs[edge.To.Index]) yield return new(source, target);
            }
            else
            {
                yield return new(source, edge.To);
            }
        }
    }

    internal static Module WideTemplate(string point)
    {
        string prefix = point + "/";
        string h1 = prefix + "H1", h2 = prefix + "H2", h3 = prefix + "H3";
        string m1 = prefix + "M1", m2 = prefix + "M2", o = prefix + "O";
        return new([new(h1, 2, 1), new(h2, 2, 1), new(h3, 2, 1), new(m1, 2, 1), new(m2, 2, 1), new(o, 2, 1)],
            [new(new(h1, 0), new(m1, 0)), new(new(h2, 0), new(m1, 1)),
             new(new(h2, 0), new(m2, 0)), new(new(h3, 0), new(m2, 1)),
             new(new(m1, 0), new(o, 0)), new(new(m2, 0), new(o, 1))],
            [[new(h1, 0), new(h2, 0), new(h3, 0)], [new(h1, 1), new(h2, 1), new(h3, 1)]], [new(o, 0)]);
    }
}
