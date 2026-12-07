namespace MathGraph.TenSixFractal;

public readonly record struct Port(string Node, int Index);
public readonly record struct Wire(Port From, Port To);
public sealed record Vertex(string Path, bool Forward);

/// <summary>固定 10:6 模板；翻转交换边的两个有序端口，不重新编号。</summary>
public sealed class TenSixGraph
{
    internal const int Count = 13;
    private static readonly (Wire[] Links, Port[] Inputs, Port[] Outputs) Template = MakeTemplate();
    private readonly HashSet<string> modules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vertex> leaves = new(StringComparer.Ordinal);
    private readonly List<Wire> wires = [];
    public IEnumerable<Vertex> Leaves => leaves.Values;
    public IReadOnlyList<Wire> Wires => wires.AsReadOnly();
    public IEnumerable<string> Modules => modules.Order(StringComparer.Ordinal);
    internal static string Name(int i) => i < 7 ? $"F{i + 1}" : $"R{i - 6}";

    public TenSixGraph() => Rebuild();

    /// <summary>用端口相同的正向或反向副本替换一个真实点。</summary>
    public void Expand(string path)
    {
        if (!leaves.ContainsKey(path)) throw new ArgumentException(nameof(path));
        modules.Add(path);
        Rebuild();
    }

    /// <summary>收起一个模块及其所有后代。</summary>
    public void Collapse(string path)
    {
        if (!modules.Contains(path)) throw new ArgumentException(nameof(path));
        modules.RemoveWhere(id => id == path || id.StartsWith(path + "/", StringComparison.Ordinal));
        Rebuild();
    }

    private static (Wire[], Port[], Port[]) MakeTemplate()
    {
        var edges = new List<Wire>();
        var ins = new int[Count];
        var outs = new int[Count];
        void Link(int a, int b) => edges.Add(new(new(Name(a), outs[a]++), new(Name(b), ins[b]++)));
        for (int f = 0; f < 7; f++)
            for (int d = 1; d <= 6; d++)
                Link(f, d == 1 && f < 6 ? 7 + f : (f + d) % 7);
        for (int r = 0; r < 6; r++)
        {
            for (int d = 1; d <= 5; d++) Link(7 + r, 7 + (r + d) % 6);
            for (int d = 0; d < 4; d++) Link(7 + r, (r + d) % 7);
        }
        var input = new List<Port>();
        for (int f = 0; f < 7; f++)
            while (ins[f] < 10) input.Add(new(Name(f), ins[f]++));
        return (edges.ToArray(), input.ToArray(), Enumerable.Range(7, 6).Select(r => new Port(Name(r), outs[r])).ToArray());
    }

    private sealed record Boundary(Port[] In, Port[] Out);

    private void Rebuild()
    {
        leaves.Clear();
        wires.Clear();
        Boundary Visit(string parent, bool forward)
        {
            var children = new Dictionary<string, Boundary>();
            for (int i = 0; i < Count; i++)
            {
                string name = Name(i), path = parent + "/" + name;
                bool childForward = (i < 7) == forward;
                if (modules.Contains(path)) children.Add(name, Visit(path, childForward));
                else
                {
                    leaves.Add(path, new(path, childForward));
                    Port[] Ports(int n) => Enumerable.Range(0, n).Select(j => new Port(path, j)).ToArray();
                    children.Add(name, new(Ports(childForward ? 10 : 6), Ports(childForward ? 6 : 10)));
                }
            }
            Port Input(Port p) => children[p.Node].In[p.Index];
            Port Output(Port p) => children[p.Node].Out[p.Index];
            foreach (var link in Template.Links)
            {
                var (a, b) = forward ? (link.From, link.To) : (link.To, link.From);
                wires.Add(new(Output(a), Input(b)));
            }
            return new((forward ? Template.Inputs : Template.Outputs).Select(Input).ToArray(),
                (forward ? Template.Outputs : Template.Inputs).Select(Output).ToArray());
        }
        var root = Visit("root", true);
        for (int i = 0; i < root.In.Length; i++) wires.Add(new(new($"P{i + 1}", 0), root.In[i]));
        for (int i = 0; i < root.Out.Length; i++) wires.Add(new(root.Out[i], new($"Q{i + 1}", 0)));
    }
}
