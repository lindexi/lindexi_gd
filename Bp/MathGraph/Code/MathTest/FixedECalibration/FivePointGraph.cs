namespace MathGraph.FixedECalibration;

internal sealed record Leaf(string Id, int Inputs, int Outputs);
internal sealed record Port(string Vertex, int Index);
internal sealed record Edge(Port From, Port To);

internal sealed class FivePointGraph
{
    private const string Names = "ABCDE";
    private static readonly (char From, char To)[] Links =
        [('A', 'C'), ('A', 'D'), ('B', 'C'), ('B', 'D'), ('C', 'E'), ('D', 'E')];

    private FivePointGraph(IEnumerable<Leaf> leaves, IEnumerable<Edge> edges)
    {
        Leaves = Array.AsReadOnly(leaves.OrderBy(l => l.Id, StringComparer.Ordinal).ToArray());
        Edges = Array.AsReadOnly(edges.ToArray());
    }

    internal IReadOnlyList<Leaf> Leaves { get; }
    internal IReadOnlyList<Edge> Edges { get; }

    internal static FivePointGraph Create()
    {
        var root = Template("");
        return new(root.Leaves, root.Edges.Concat([
            new(new("S0", 0), root.Inputs[0]), new(new("S1", 0), root.Inputs[1]), new(root.Outputs[0], new("T", 0))]));
    }

    internal FivePointGraph ExpandE()
    {
        var module = Template("E/");
        return new(Leaves.Where(l => l.Id != "E").Concat(module.Leaves),
            Edges.Select(e => new Edge(e.From.Vertex == "E" ? module.Outputs[e.From.Index] : e.From,
                e.To.Vertex == "E" ? module.Inputs[e.To.Index] : e.To)).Concat(module.Edges));
    }

    internal static (Leaf[] Leaves, Edge[] Edges, Port[] Inputs, Port[] Outputs) Template(string prefix)
    {
        var incoming = new int[Names.Length];
        var outgoing = new int[Names.Length];
        Port Input(char c) => new(prefix + c, incoming[c - 'A']++);
        Port Output(char c) => new(prefix + c, outgoing[c - 'A']++);
        // Internal edges precede the ordered boundary ports.
        var edges = Links.Select(e => new Edge(Output(e.From), Input(e.To))).ToArray();
        var inputs = "AB".Select(Input).ToArray();
        Port[] outputs = [Output('E')];
        return (Names.Select(c => new Leaf(prefix + c, incoming[c - 'A'], outgoing[c - 'A'])).ToArray(), edges, inputs, outputs);
    }
}
