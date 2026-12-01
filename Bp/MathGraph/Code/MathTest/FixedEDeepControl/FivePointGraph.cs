namespace MathGraph.FixedEDeepControl;

internal sealed record Leaf(string Id, int Inputs, int Outputs);
internal sealed record Port(string Vertex, int Index);
internal sealed record Edge(Port From, Port To);
internal sealed record Module(Leaf[] Leaves, Edge[] Edges, Port[][] Inputs, Port[] Outputs);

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
            new(new("S0", 0), root.Inputs[0].Single()), new(new("S1", 0), root.Inputs[1].Single()), new(root.Outputs[0], new("T", 0))]));
    }

    internal FivePointGraph Replace(string id, Module module)
    {
        var leaf = Leaves.Single(l => l.Id == id);
        if (leaf.Inputs != module.Inputs.Length || leaf.Outputs != module.Outputs.Length)
            throw new ArgumentException("Replacement must have the same ordered boundary as the original leaf.", nameof(module));

        return new(Leaves.Where(l => l.Id != id).Concat(module.Leaves), Edges.SelectMany(edge =>
        {
            var from = edge.From.Vertex == id ? module.Outputs[edge.From.Index] : edge.From;
            return edge.To.Vertex == id
                ? module.Inputs[edge.To.Index].Select(to => new Edge(from, to))
                : [new Edge(from, edge.To)];
        }).Concat(module.Edges));
    }

    internal static Module Template(string prefix)
    {
        var incoming = new int[Names.Length];
        var outgoing = new int[Names.Length];
        Port Input(char c) => new(prefix + c, incoming[c - 'A']++);
        Port Output(char c) => new(prefix + c, outgoing[c - 'A']++);
        // Count internal edges first to preserve the ordered boundary ports.
        var edges = Links.Select(e => new Edge(Output(e.From), Input(e.To))).ToArray();
        Port[][] inputs = [[Input('A')], [Input('B')]];
        Port[] outputs = [Output('E')];
        return new(Names.Select(c => new Leaf(prefix + c, incoming[c - 'A'], outgoing[c - 'A'])).ToArray(), edges, inputs, outputs);
    }

    internal static Module DeepTemplate(string prefix)
    {
        string[] names = ["H1", "H2", "H3", "H4", "H5", "O"];
        Port At(string name, int index) => new(prefix + name, index);
        var leaves = names.Select(name => new Leaf(prefix + name, 2, 1)).ToArray();
        var edges = names.Zip(names.Skip(1), (from, to) => new Edge(At(from, 0), At(to, 0))).ToArray();
        // Multiple destinations share each ordered boundary input without introducing a node.
        Port[][] inputs = [[At("H1", 0), At("H3", 1), At("H5", 1)], [At("H1", 1), At("H2", 1), At("H4", 1), At("O", 1)]];
        return new(leaves, edges, inputs, [At("O", 0)]);
    }
}
