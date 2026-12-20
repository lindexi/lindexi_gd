using System.Collections.ObjectModel;
using System.Globalization;

namespace MathGraph.ReversiblePortFractal.Lib;

/// <summary>A finite, port-preserving substitution graph with a forward root.</summary>
public sealed class ReversibleGraph
{
    /// <summary>Maximum actual edges in a generated or expanded graph, including external edges.</summary>
    public const int MaxEdges = 50_000;

    /// <summary>Maximum total characters of stored slot addresses (leaves and containers).</summary>
    public const int MaxAddressCharacters = 4_000_000;

    private readonly PortTemplate forward;
    private readonly PortTemplate reverse;
    private readonly int externalCount;
    private Snapshot snapshot;

    private sealed record Snapshot(IReadOnlyDictionary<string, Vertex> Vertices, IReadOnlyList<Edge> Edges,
        IReadOnlyDictionary<string, Module> Modules, long AddressCharacters);

    private sealed class Instance(string path, PortTemplate template)
    {
        internal string Path { get; } = path;
        internal PortTemplate Template { get; } = template;
        internal string[] Children { get; } = template.Names.Select(name => path + "/" + name).ToArray();
    }

    /// <summary>Creates the forward root. Invalid dimensions or resource estimates are rejected before allocation.</summary>
    public ReversibleGraph(int n = 2, int layers = 3)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(n, 2);
        if (layers < 3 || layers % 2 == 0)
            throw new ArgumentOutOfRangeException(nameof(layers));

        long slots = (layers - 1L) * n + 1;
        if (slots > MaxEdges) throw new GraphBudgetException();
        long internalEdges = (layers / 2L) * n * (n + 1L);
        if (internalEdges + n + 1 > MaxEdges) throw new GraphBudgetException();

        forward = new(n, layers);
        reverse = forward.Reverse();
        externalCount = n;
        snapshot = Build(new Dictionary<string, Direction>());
    }

    /// <summary>Actual leaves and external boundary vertices, keyed by address.</summary>
    public IReadOnlyDictionary<string, Vertex> Vertices => snapshot.Vertices;

    /// <summary>Actual edges, with ordered ports and no edges incident on containers.</summary>
    public IReadOnlyList<Edge> Edges => snapshot.Edges;

    /// <summary>The root and expanded slots, keyed by address.</summary>
    public IReadOnlyDictionary<string, Module> Modules => snapshot.Modules;

    /// <summary>Replaces exactly one real leaf, with orientation chosen from actual incidence.</summary>
    public void Expand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Vertices.TryGetValue(path, out var vertex) || vertex.IsExternal)
            throw new ArgumentException(null, nameof(path));

        var direction = vertex.Degree switch
        {
            Degree(var incoming, 1) when incoming == externalCount => Direction.Forward,
            Degree(1, var outgoing) when outgoing == externalCount => Direction.Reverse,
            _ => throw new InvalidOperationException()
        };
        // The old address now names a container. Only its immediate child addresses are added.
        long addressCost = (path.Length + 1L) * forward.Names.Length + forward.NameLength;
        if (Edges.Count + forward.Links.Length > MaxEdges || snapshot.AddressCharacters + addressCost > MaxAddressCharacters)
            throw new GraphBudgetException();

        var expanded = ExpandedDirections();
        expanded.Add(path, direction);
        snapshot = Build(expanded);
    }

    /// <summary>Restores a replaced leaf and removes its descendants. The root is not replaceable.</summary>
    public void Collapse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path == "root" || !Modules.ContainsKey(path)) throw new ArgumentException(null, nameof(path));
        var expanded = ExpandedDirections();
        string prefix = path + "/";
        foreach (string candidate in Modules.Keys)
            if (candidate == path || candidate.StartsWith(prefix, StringComparison.Ordinal))
                expanded.Remove(candidate);
        snapshot = Build(expanded);
    }

    private Dictionary<string, Direction> ExpandedDirections() => Modules.Values.Where(module => module.Path != "root")
        .ToDictionary(module => module.Path, module => module.Direction, StringComparer.Ordinal);

    private Snapshot Build(IReadOnlyDictionary<string, Direction> expanded)
    {
        var instances = new List<Instance> { new("root", forward) };
        var vertices = new Dictionary<string, Vertex>(StringComparer.Ordinal);
        long addressCharacters = 0;
        for (int i = 0; i < instances.Count; i++)
        {
            foreach (string child in instances[i].Children)
            {
                addressCharacters += child.Length;
                if (expanded.TryGetValue(child, out var direction))
                    instances.Add(new(child, direction == Direction.Forward ? forward : reverse));
                else
                    vertices.Add(child, new(child, false, default));
            }
        }

        var modules = new Dictionary<string, Module>(StringComparer.Ordinal);
        var edges = new List<Edge>();
        var pairs = new HashSet<(string Source, string Target)>();
        void AddEdge(Port source, Port target)
        {
            if (!pairs.Add((source.Vertex, target.Vertex))) throw new InvalidOperationException();
            edges.Add(new(source, target));
        }

        // Children are resolved before parents. Slot indices, never leaf order, select the inherited ports.
        for (int i = instances.Count - 1; i >= 0; i--)
        {
            var instance = instances[i];
            var template = instance.Template;
            var childModules = instance.Children.Select(path => modules.GetValueOrDefault(path)).ToArray();
            Port Resolve(PortTemplate.SlotPort port, bool input)
            {
                var child = childModules[port.Slot];
                return child is null ? new(instance.Children[port.Slot], port.Index)
                    : (input ? child.Boundary.Inputs : child.Boundary.Outputs)[port.Index];
            }

            foreach (var link in template.Links)
                AddEdge(Resolve(link.Source, false), Resolve(link.Target, true));

            var boundary = new Boundary(Array.AsReadOnly(template.Inputs.Select(port => Resolve(port, true)).ToArray()),
                Array.AsReadOnly(template.Outputs.Select(port => Resolve(port, false)).ToArray()));
            var columns = Array.AsReadOnly(template.Columns.Select(column =>
                (IReadOnlyList<string>)Array.AsReadOnly(column.Select(slot => instance.Children[slot]).ToArray())).ToArray());
            modules.Add(instance.Path, new(instance.Path, template == forward ? Direction.Forward : Direction.Reverse, columns, boundary));
        }

        var root = modules["root"].Boundary;
        for (int i = 0; i < externalCount; i++)
        {
            string source = "S" + i.ToString(CultureInfo.InvariantCulture);
            vertices.Add(source, new(source, true, default));
            AddEdge(new(source, 0), root.Inputs[i]);
        }
        vertices.Add("T", new("T", true, default));
        AddEdge(root.Outputs[0], new("T", 0));

        foreach (var edge in edges)
        {
            var source = vertices[edge.Source.Vertex];
            vertices[source.Path] = source with { Degree = source.Degree with { Outgoing = source.Degree.Outgoing + 1 } };
            var target = vertices[edge.Target.Vertex];
            vertices[target.Path] = target with { Degree = target.Degree with { Incoming = target.Degree.Incoming + 1 } };
        }
        return new(new ReadOnlyDictionary<string, Vertex>(vertices), edges.AsReadOnly(),
            new ReadOnlyDictionary<string, Module>(modules), addressCharacters);
    }
}

/// <summary>The requested operation would exceed the graph's explicit resource budget.</summary>
public sealed class GraphBudgetException : InvalidOperationException
{
    internal GraphBudgetException() { }
}
