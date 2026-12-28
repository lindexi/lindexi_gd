using MathGraphs;

namespace MathGraph.FeedbackFractal.Wpf.Model;

/// <summary>An ordered actual endpoint, using a zero-based port index.</summary>
public readonly record struct Port(string Id, int Index);
/// <summary>An actual edge; feedback is relative to the module that introduced it.</summary>
public readonly record struct Edge(Port Source, Port Target, bool IsFeedback);
/// <summary>Actual incoming and outgoing arity.</summary>
public readonly record struct Degree(int Incoming, int Outgoing);
/// <summary>A module's ordered interface resolved to current real leaves.</summary>
public sealed record Boundary(IReadOnlyList<Port> Inputs, IReadOnlyList<Port> Outputs);

/// <summary>Finite recursive replacement backed by a directed MathGraphs topology.</summary>
public sealed class FeedbackGraph
{
    private static readonly string[] Names = ["A", "B", "C", "F1", "F2", "R1", "R2", "D", "E"];
    private static readonly Degree Forward = new(3, 2);
    private static readonly Degree Reverse = new(2, 3);
    private static readonly Edge[] Template = CreateTemplate();
    private static readonly Port[] Inputs = [new("A", 0), new("B", 0), new("C", 0)];
    private static readonly Port[] Outputs = [new("D", 0), new("E", 0)];
    private HashSet<string> expanded = [];
    private Topology state = new([]);

    /// <summary>Current real leaves; external terminals and module frames are excluded.</summary>
    public IReadOnlyList<string> Leaves => state.Leaves;
    /// <summary>All actual edges, including the five external connections.</summary>
    public IReadOnlyList<Edge> Edges => state.Edges;
    /// <summary>Stable paths of expanded modules, excluding the root template.</summary>
    public IReadOnlyList<string> ExpandedPaths => expanded.Order(StringComparer.Ordinal).ToArray();

    /// <summary>Reads the actual degree of a real leaf or the interface arity of a module.</summary>
    public Degree GetDegree(string path) => state.GetDegree(path);

    /// <summary>Resolves a leaf or module's ordered inputs and outputs.</summary>
    public Boundary GetBoundary(string path) => state.Boundaries[path];

    /// <summary>Replaces a current real leaf using its actual incident edge counts.</summary>
    public void Expand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!state.IsLeaf(path)) throw new ArgumentException(null, nameof(path));
        var degree = GetDegree(path);
        if (degree != Forward && degree != Reverse) throw new InvalidOperationException();
        Commit([.. expanded, path]);
    }

    /// <summary>Restores a module to a single real leaf without changing other branches.</summary>
    public void Collapse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!expanded.Contains(path)) throw new ArgumentException(null, nameof(path));
        Commit(expanded.Where(p => p != path && !p.StartsWith(path + "/", StringComparison.Ordinal)).ToHashSet());
    }

    /// <summary>Restores the initial complete template.</summary>
    public void Reset() => Commit([]);

    private void Commit(HashSet<string> paths)
    {
        var candidate = new Topology(paths);
        state = candidate;
        expanded = paths;
    }

    private static Edge[] CreateTemplate()
    {
        List<Edge> links = [];
        for (int a = 0; a < 3; a++)
        for (int m = 0; m < 2; m++)
        {
            links.Add(new(new(Names[a], m), new(Names[3 + m], a), false));
            links.Add(new(new(Names[5 + m], a), new(Names[a], m + 1), true));
        }
        for (int d = 0; d < 2; d++)
        for (int m = 0; m < 2; m++)
        {
            links.Add(new(new(Names[3 + m], d), new(Names[7 + d], m), false));
            links.Add(new(new(Names[7 + d], m + 1), new(Names[5 + m], d), true));
        }
        return links.ToArray();
    }

    private sealed class Topology
    {
        private readonly MathGraph<bool, Edge> graph = new();
        private readonly Dictionary<string, MathGraphElement<bool, Edge>> elements = new(StringComparer.Ordinal);
        private readonly HashSet<string> expanded;
        internal Dictionary<string, Boundary> Boundaries { get; } = new(StringComparer.Ordinal);
        internal IReadOnlyList<string> Leaves { get; }
        internal IReadOnlyList<Edge> Edges { get; }

        internal Topology(HashSet<string> expanded)
        {
            this.expanded = expanded;
            var root = Build("root", Forward);
            for (int i = 0; i < root.Inputs.Count; i++)
            {
                var terminal = new Port($"I{i + 1}", 0);
                AddVertex(terminal.Id, false);
                AddEdge(new(terminal, root.Inputs[i], false));
            }
            for (int i = 0; i < root.Outputs.Count; i++)
            {
                var terminal = new Port($"O{i + 1}", 0);
                AddVertex(terminal.Id, false);
                AddEdge(new(root.Outputs[i], terminal, false));
            }
            Leaves = Array.AsReadOnly(graph.ElementList.Where(v => v.Value).Select(v => v.Id).ToArray());
            Edges = Array.AsReadOnly(graph.ElementList.SelectMany(v => v.OutEdgeList).Select(e =>
                new Edge(new(e.From.Id, e.EdgeInfo.Source.Index), new(e.To.Id, e.EdgeInfo.Target.Index), e.EdgeInfo.IsFeedback)).ToArray());
        }

        internal bool IsLeaf(string path) => elements.TryGetValue(path, out var element) && element.Value;

        internal Degree GetDegree(string path)
        {
            if (IsLeaf(path))
            {
                var leaf = elements[path];
                return new(leaf.InEdgeList.Count, leaf.OutEdgeList.Count);
            }
            var boundary = Boundaries[path];
            return new(boundary.Inputs.Count, boundary.Outputs.Count);
        }

        private void AddVertex(string path, bool real) => elements.Add(path, graph.CreateAndAddElement(real, path));

        private void AddEdge(Edge edge) => graph.AddEdge(elements[edge.Source.Id], elements[edge.Target.Id], edge);

        private Boundary Build(string path, Degree degree)
        {
            if (path != "root" && !expanded.Contains(path))
            {
                AddVertex(path, true);
                return Boundaries[path] = new(Ports(path, degree.Incoming), Ports(path, degree.Outgoing));
            }

            bool reverse = degree == Reverse;
            var children = new Dictionary<string, Boundary>(StringComparer.Ordinal);
            foreach (string name in Names)
            {
                // The degree is invariant under replacement of any neighbor.
                bool forwardChild = name is "A" or "B" or "C" or "F1" or "F2";
                children[name] = Build(path + "/" + name, forwardChild != reverse ? Forward : Reverse);
            }

            // Descend only through the module tree: feedback edges are never followed recursively.
            foreach (var edge in Template)
            {
                var (source, target) = reverse ? (edge.Target, edge.Source) : (edge.Source, edge.Target);
                AddEdge(new(ResolveOutput(source), ResolveInput(target), edge.IsFeedback));
            }
            return Boundaries[path] = new(
                Array.AsReadOnly((reverse ? Outputs : Inputs).Select(ResolveInput).ToArray()),
                Array.AsReadOnly((reverse ? Inputs : Outputs).Select(ResolveOutput).ToArray()));

            Port ResolveInput(Port port) => children[port.Id].Inputs[port.Index];
            Port ResolveOutput(Port port) => children[port.Id].Outputs[port.Index];
        }

        private static IReadOnlyList<Port> Ports(string path, int count) =>
            Array.AsReadOnly(Enumerable.Range(0, count).Select(i => new Port(path, i)).ToArray());
    }
}
