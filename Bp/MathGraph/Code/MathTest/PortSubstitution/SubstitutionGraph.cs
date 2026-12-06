namespace MathGraph.PortSubstitution;

internal readonly record struct Port(string Node, int Slot);
internal readonly record struct Wire(Port From, Port To);
internal sealed record Interface(Port[] Inputs, Port[] Outputs);

internal sealed record Template(string[][] Columns, Wire[] Links, Interface Boundary)
{
    internal static Template ThreeToTwo()
    {
        string[] ring = ["A", "D", "B", "E", "C"];
        List<Wire> links = [];
        for (int i = 0; i < ring.Length; i++)
            for (int step = 1; step <= 2; step++)
                links.Add(new(new(ring[i], step - 1), new(ring[(i + step) % ring.Length], step - 1)));
        // Slots 0 and 1 are internal on both sides. Slot 2 belongs to the boundary.
        return new([["A", "B", "C"], ["D", "E"]], links.ToArray(),
            new([new("A", 2), new("B", 2), new("C", 2)], [new("D", 2), new("E", 2)]));
    }
}

internal sealed class SubstitutionGraph
{
    internal Template Template { get; } = Template.ThreeToTwo();
    private readonly List<string> expanded = [];
    internal IReadOnlyList<string> Expanded => expanded;
    internal readonly Dictionary<string, bool> Directions = [];
    internal readonly List<Wire> Wires = [];
    internal int LeafCount => Directions.Count - expanded.Count - 1;
    internal SubstitutionGraph() => Rebuild();

    internal void Expand(string path)
    {
        if (path.Length == 0 || !Directions.ContainsKey(path) || expanded.Contains(path)) throw new ArgumentException(null, nameof(path));
        expanded.Add(path);
        Rebuild();
    }
    internal void Collapse(string path)
    {
        if (!expanded.Contains(path)) throw new ArgumentException(null, nameof(path));
        expanded.RemoveAll(p => p == path || p.StartsWith(path + "/", StringComparison.Ordinal));
        Rebuild();
    }
    internal static string Child(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;
    private void Rebuild()
    {
        Wires.Clear(); Directions.Clear();
        var open = expanded.ToHashSet(StringComparer.Ordinal);
        var arity = Template.Columns.SelectMany(c => c).ToDictionary(n => n, n => (
            In: Template.Links.Count(w => w.To.Node == n) + Template.Boundary.Inputs.Count(p => p.Node == n),
            Out: Template.Links.Count(w => w.From.Node == n) + Template.Boundary.Outputs.Count(p => p.Node == n)));
        Interface Visit(string path, int inputs, int outputs)
        {
            var boundary = Template.Boundary;
            bool forward = inputs == boundary.Inputs.Length && outputs == boundary.Outputs.Length;
            if (!forward && !(inputs == boundary.Outputs.Length && outputs == boundary.Inputs.Length)) throw new InvalidOperationException();
            Directions[path] = forward;
            if (path.Length != 0 && !open.Contains(path))
            {
                Port[] Slots(int count) => Enumerable.Range(0,count).Select(i => new Port(path,i)).ToArray();
                return new(Slots(inputs), Slots(outputs));
            }
            var children = arity.ToDictionary(k => k.Key, k => Visit(Child(path,k.Key), forward ? k.Value.In : k.Value.Out, forward ? k.Value.Out : k.Value.In));
            Port In(Port p) => children[p.Node].Inputs[p.Slot];
            Port Out(Port p) => children[p.Node].Outputs[p.Slot];
            foreach (var wire in Template.Links)
                Wires.Add(forward ? new(Out(wire.From), In(wire.To)) : new(Out(wire.To), In(wire.From)));
            return new((forward ? boundary.Inputs : boundary.Outputs).Select(In).ToArray(), (forward ? boundary.Outputs : boundary.Inputs).Select(Out).ToArray());
        }
        var root = Visit("", Template.Boundary.Inputs.Length, Template.Boundary.Outputs.Length);
        for (int i = 0; i < root.Inputs.Length; i++) Wires.Add(new(new($"S{i}",0), root.Inputs[i]));
        for (int i = 0; i < root.Outputs.Length; i++) Wires.Add(new(root.Outputs[i], new($"T{i}",0)));
    }
}
