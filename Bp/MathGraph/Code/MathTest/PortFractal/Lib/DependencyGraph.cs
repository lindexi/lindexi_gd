namespace MathGraph.PortFractal.Lib;

/// <summary>Distinguishes actual leaves from the two kinds of fixed boundary vertices.</summary>
public enum VertexKind { Leaf, ExternalSource, ExternalTerminal }

/// <summary>An actual vertex; Index is local to its template layer or external boundary.</summary>
public sealed record Vertex(string Address, int Layer, int Index, VertexKind Kind);

/// <summary>An ordered logical port on an actual vertex.</summary>
public readonly record struct Port(string VertexAddress, int Index);

/// <summary>A directed dependency from a logical output to a logical input.</summary>
public readonly record struct DependencyEdge(Port Source, Port Target);

/// <summary>A read-only flattened snapshot with queryable hierarchical port groups.</summary>
public sealed class DependencyGraph
{
    /// <summary>The root module address, which is not a vertex.</summary>
    public const string RootAddress = "";

    private readonly Dictionary<string, Vertex[][]> modules;
    private readonly HashSet<string> leaves;

    internal DependencyGraph(int depth, Vertex[] vertices, DependencyEdge[] edges,
        Dictionary<string, Vertex[][]> modules)
    {
        Depth = depth;
        Vertices = Array.AsReadOnly(vertices);
        Edges = Array.AsReadOnly(edges);
        this.modules = modules;
        leaves = vertices.Where(vertex => vertex.Kind == VertexKind.Leaf)
            .Select(vertex => vertex.Address).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The number of completed synchronous replacements after the root template.</summary>
    public int Depth { get; }

    /// <summary>Actual leaves and external endpoints, excluding all replaced vertices.</summary>
    public IReadOnlyList<Vertex> Vertices { get; }

    /// <summary>Actual flattened dependencies, including dependencies at the external boundary.</summary>
    public IReadOnlyList<DependencyEdge> Edges { get; }

    /// <summary>Ordered actual leaf inputs sharing the selected module or leaf input.</summary>
    public IReadOnlyList<Port> GetInputGroup(string address, int index) =>
        GetGroup(address, index, isInput: true);

    /// <summary>Ordered same-index leaf output contributions to the selected module or leaf output.</summary>
    public IReadOnlyList<Port> GetOutputGroup(string address, int index) =>
        GetGroup(address, index, isInput: false);

    private IReadOnlyList<Port> GetGroup(string address, int index, bool isInput)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index,
            isInput ? FractalGenerator.InputCount : FractalGenerator.OutputCount);
        if (!modules.ContainsKey(address) && !leaves.Contains(address))
            throw new ArgumentException(null, nameof(address));

        var ports = new List<Port>();
        Collect(address);
        return ports.AsReadOnly();

        void Collect(string current)
        {
            if (!modules.TryGetValue(current, out var layers))
            {
                ports.Add(new Port(current, index));
                return;
            }

            foreach (var child in isInput ? layers[0] : layers[^1])
                Collect(child.Address);
        }
    }
}
