namespace MathGraph.PortSubstitution;

internal readonly record struct Port(string Node, int Slot);
internal readonly record struct Wire(Port From, Port To);
internal sealed record Interface(Port[] Inputs, Port[] Outputs);

internal sealed record Template(string[][] Columns, Wire[] Links, Interface Boundary)
{
    internal static Template ThreeToTwo()
    {
        // A pair of lane groups mixes the lanes before each bottleneck. A single
        // lane group between two bottlenecks would only subdivide parallel paths.
        string[][] columns = [
            ["A","B","C"], ["A1","B1","C1"], ["X"],
            ["D","E"], ["D1","E1"], ["Y"],
            ["F","G","H"], ["F1","G1","H1"], ["Z"],
            ["I","J"], ["I1","J1"]
        ];
        var links = new List<Wire>();
        for (int i = 1; i < columns.Length; i++)
            for (int source = 0; source < columns[i-1].Length; source++)
                for (int target = 0; target < columns[i].Length; target++)
                    links.Add(new(new(columns[i-1][source],target),new(columns[i][target],source)));
        return new(columns,links.ToArray(),new(columns[0].Select(n => new Port(n,0)).ToArray(),
            columns[^1].Select(n => new Port(n,0)).ToArray()));
    }
}

internal sealed class SubstitutionGraph
{
    internal Template Template { get; } = Template.ThreeToTwo();
    private readonly List<string> expanded = [];
    internal IReadOnlyList<string> Expanded => expanded;
    internal readonly Dictionary<string, bool> Directions = [];
    internal readonly List<Wire> Wires = [];
    private readonly Dictionary<string,int> layers = [];
    internal int LeafCount => layers.Count - Template.Boundary.Inputs.Length - Template.Boundary.Outputs.Length;
    internal int Layer(string path) => layers[path];
    internal SubstitutionGraph() => Rebuild();

    internal void Expand(string path)
    {
        if (!layers.ContainsKey(path) || !Directions.ContainsKey(path)) throw new ArgumentException(null,nameof(path));
        expanded.Add(path); Rebuild();
    }
    internal void Collapse(string path)
    {
        if (!expanded.Contains(path)) throw new ArgumentException(null,nameof(path));
        expanded.RemoveAll(p => p == path || p.StartsWith(path + "/",StringComparison.Ordinal)); Rebuild();
    }
    internal static string Child(string parent,string name) => parent.Length == 0 ? name : parent + "/" + name;
    private void Rebuild()
    {
        Wires.Clear(); Directions.Clear(); layers.Clear();
        var open = expanded.ToHashSet(StringComparer.Ordinal);
        var boundary = Template.Boundary;
        var arities = Template.Columns.SelectMany(c => c).ToDictionary(n => n, n => (
            In: Template.Links.Count(w => w.To.Node == n) + boundary.Inputs.Count(p => p.Node == n),
            Out: Template.Links.Count(w => w.From.Node == n) + boundary.Outputs.Count(p => p.Node == n)));
        if (arities.Values.Any(d => d == (1, 1)))
            throw new InvalidOperationException("模板含有不参与分叉或汇合的直通点。");
        (Interface Ports,int End) Visit(string path,int inputs,int outputs,int layer)
        {
            bool forward = inputs == boundary.Inputs.Length && outputs == boundary.Outputs.Length;
            if (forward || (inputs == boundary.Outputs.Length && outputs == boundary.Inputs.Length)) Directions[path] = forward;
            if (path.Length != 0 && !open.Contains(path))
            {
                layers.Add(path,layer);
                Port[] Slots(int n) => Enumerable.Range(0,n).Select(i => new Port(path,i)).ToArray();
                return (new(Slots(inputs),Slots(outputs)),layer);
            }
            var children = new Dictionary<string,Interface>();
            foreach (var col in forward ? Template.Columns.AsEnumerable() : Template.Columns.AsEnumerable().Reverse())
            {
                int end = layer;
                foreach (var n in col)
                {
                    var (a,b) = arities[n];
                    var child = Visit(Child(path,n),forward?a:b,forward?b:a,layer);
                    children.Add(n,child.Ports); end = Math.Max(end,child.End);
                }
                layer = end+1;
            }
            Port In(Port p) => children[p.Node].Inputs[p.Slot];
            Port Out(Port p) => children[p.Node].Outputs[p.Slot];
            foreach (var w in Template.Links) Wires.Add(forward ? new(Out(w.From),In(w.To)) : new(Out(w.To),In(w.From)));
            return (new((forward?boundary.Inputs:boundary.Outputs).Select(In).ToArray(),
                (forward?boundary.Outputs:boundary.Inputs).Select(Out).ToArray()),layer-1);
        }
        var root = Visit("",boundary.Inputs.Length,boundary.Outputs.Length,1);
        for (int i=0;i<root.Ports.Inputs.Length;i++) {string id=$"S{i}";layers.Add(id,0);Wires.Add(new(new(id,0),root.Ports.Inputs[i]));}
        for (int i=0;i<root.Ports.Outputs.Length;i++) {string id=$"T{i}";layers.Add(id,root.End+1);Wires.Add(new(root.Ports.Outputs[i],new(id,0)));}
        var pairs = new HashSet<(string,string)>();
        var usedOutputs = new HashSet<Port>(); var usedInputs = new HashSet<Port>();
        foreach (var w in Wires)
            if (layers[w.To.Node] != layers[w.From.Node]+1 || !pairs.Add((w.From.Node,w.To.Node)) || !usedOutputs.Add(w.From) || !usedInputs.Add(w.To))
                throw new InvalidOperationException("分层接线或有序端口重复使用。");
    }
}
