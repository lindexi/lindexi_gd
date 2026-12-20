using System.Collections.ObjectModel;
using System.Globalization;

namespace MathGraph.PortSkeleton.Lib;

/// <summary>An input/output incidence signature, in that order.</summary>
public readonly record struct Degree(int Incoming, int Outgoing);

/// <summary>An ordered port on a current vertex.</summary>
public readonly record struct Port(string Vertex, int Index);

/// <summary>An actual edge. Owner is the module whose adjacent layers it joins, or null at the root boundary.</summary>
public readonly record struct Edge(Port Source, Port Target, string? Owner);

/// <summary>The local role of a real leaf or an external boundary point.</summary>
public enum VertexRole { First, Core, Last, Source, Terminal }

/// <summary>A current point, with degree counted from actual edges.</summary>
public sealed record Vertex(string Path, VertexRole Role, Degree Degree)
{
    /// <summary>Whether this point is outside the root and cannot be replaced.</summary>
    public bool IsExternal => Role is VertexRole.Source or VertexRole.Terminal;
}

/// <summary>A template instance, not a vertex. Its three layers name immediate slots; its boundary names actual leaves.</summary>
public sealed record Module(string Path, Degree Signature, IReadOnlyList<IReadOnlyList<string>> Layers,
    IReadOnlyList<Port> Inputs, IReadOnlyList<Port> Outputs);

/// <summary>A finite substitution graph using the same five-port skeleton at every slot.</summary>
public sealed class PortGraph
{
    /// <summary>The stable address of the permanent root module.</summary>
    public const string Root = "root";

    /// <summary>Maximum simultaneous non-root replacements. A rejected edit leaves the graph unchanged.</summary>
    public const int MaxReplacements = 256;

    private const int PortCount = 5;
    private const int CoreCount = 4;
    private readonly Degree rootSignature;
    private Snapshot snapshot;

    private sealed record Snapshot(IReadOnlyDictionary<string, Vertex> Vertices, IReadOnlyDictionary<string, Module> Modules,
        IReadOnlyList<Edge> Edges);

    /// <summary>Creates the complete root with the selected input count; the remaining ports are outputs.</summary>
    public PortGraph(int inputs = 3)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inputs, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(inputs, 4);
        rootSignature = new(inputs, PortCount - inputs);
        snapshot = Build(new Dictionary<string, Degree>(StringComparer.Ordinal));
    }

    /// <summary>Actual vertices, including root sources and terminals but never modules.</summary>
    public IReadOnlyDictionary<string, Vertex> Vertices => snapshot.Vertices;

    /// <summary>Root and replaced slots, keyed by stable address.</summary>
    public IReadOnlyDictionary<string, Module> Modules => snapshot.Modules;

    /// <summary>Actual edges in deterministic template order, with ordered endpoint ports.</summary>
    public IReadOnlyList<Edge> Edges => snapshot.Edges;

    /// <summary>Replaces one actual leaf, returning false only when the replacement budget is exhausted.</summary>
    public bool TryExpand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Vertices.TryGetValue(path, out var vertex) || vertex.IsExternal)
            throw new ArgumentException(null, nameof(path));
        if (Modules.Count - 1 >= MaxReplacements) return false;

        var replacements = Replacements();
        replacements.Add(path, vertex.Degree);
        snapshot = Build(replacements);
        return true;
    }

    /// <summary>Restores one replaced leaf and removes only its descendant replacements.</summary>
    public void Collapse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path == Root || !Modules.ContainsKey(path)) throw new ArgumentException(null, nameof(path));

        var replacements = Replacements();
        string prefix = path + "/";
        foreach (string key in Modules.Keys)
            if (key == path || key.StartsWith(prefix, StringComparison.Ordinal))
                replacements.Remove(key);
        snapshot = Build(replacements);
    }

    private Dictionary<string, Degree> Replacements() => Modules.Values.Where(module => module.Path != Root)
        .ToDictionary(module => module.Path, module => module.Signature, StringComparer.Ordinal);

    private Snapshot Build(IReadOnlyDictionary<string, Degree> replacements)
    {
        var instances = new List<(string Path, Degree Signature, IReadOnlyList<IReadOnlyList<string>> Layers)>
        {
            (Root, rootSignature, Layers(Root, rootSignature.Incoming))
        };
        var vertices = new Dictionary<string, Vertex>(StringComparer.Ordinal);
        for (int n = 0; n < instances.Count; n++)
        {
            var (_, _, layers) = instances[n];
            for (int layer = 0; layer < layers.Count; layer++)
            {
                foreach (string child in layers[layer])
                {
                    if (replacements.TryGetValue(child, out var signature))
                        instances.Add((child, signature, Layers(child, signature.Incoming)));
                    else
                        vertices.Add(child, new(child, (VertexRole)layer, default));
                }
            }
        }

        var modules = new Dictionary<string, Module>(StringComparer.Ordinal);
        Port Resolve(string slot, int index, bool input) => modules.TryGetValue(slot, out var child)
            ? (input ? child.Inputs : child.Outputs)[index] : new(slot, index);

        // Resolve boundaries bottom-up, then emit in forward order independently of edit history.
        for (int n = instances.Count - 1; n >= 0; n--)
        {
            var (path, signature, layers) = instances[n];
            modules.Add(path, new(path, signature, layers,
                Array.AsReadOnly(layers[0].Select(slot => Resolve(slot, 0, true)).ToArray()),
                Array.AsReadOnly(layers[2].Select(slot => Resolve(slot, 0, false)).ToArray())));
        }

        var edges = new List<Edge>(PortCount + PortCount * CoreCount * instances.Count);
        var pairs = new HashSet<(string Source, string Target)>();
        void Add(Port source, Port target, string? owner)
        {
            if (!pairs.Add((source.Vertex, target.Vertex))) throw new InvalidOperationException();
            edges.Add(new(source, target, owner));
            var sourceVertex = vertices[source.Vertex];
            var targetVertex = vertices[target.Vertex];
            vertices[source.Vertex] = sourceVertex with { Degree = sourceVertex.Degree with { Outgoing = sourceVertex.Degree.Outgoing + 1 } };
            vertices[target.Vertex] = targetVertex with { Degree = targetVertex.Degree with { Incoming = targetVertex.Degree.Incoming + 1 } };
        }

        foreach (var (path, signature, layers) in instances)
        {
            for (int i = 0; i < signature.Incoming; i++)
                for (int k = 0; k < CoreCount; k++)
                    Add(Resolve(layers[0][i], k, false), Resolve(layers[1][k], i, true), path);
            for (int k = 0; k < CoreCount; k++)
                for (int j = 0; j < signature.Outgoing; j++)
                    Add(Resolve(layers[1][k], j, false), Resolve(layers[2][j], k, true), path);

            if (path != Root) continue;
            var root = modules[Root];
            for (int i = 0; i < signature.Incoming; i++)
            {
                string source = Name("S", i);
                vertices.Add(source, new(source, VertexRole.Source, default));
                Add(new(source, 0), root.Inputs[i], null);
            }
            for (int j = 0; j < signature.Outgoing; j++)
            {
                string terminal = Name("T", j);
                vertices.Add(terminal, new(terminal, VertexRole.Terminal, default));
                Add(root.Outputs[j], new(terminal, 0), null);
            }
        }

        return new(new ReadOnlyDictionary<string, Vertex>(vertices), new ReadOnlyDictionary<string, Module>(modules), edges.AsReadOnly());
    }

    private static IReadOnlyList<IReadOnlyList<string>> Layers(string path, int p)
    {
        IReadOnlyList<string> Layer(string role, int start, int count) =>
            Array.AsReadOnly(Enumerable.Range(start, count).Select(index => Name(path + "/" + role, index)).ToArray());
        return Array.AsReadOnly(new[] { Layer("P", 0, p), Layer("H", 0, CoreCount), Layer("P", p, PortCount - p) });
    }

    private static string Name(string prefix, int index) => prefix + index.ToString(CultureInfo.InvariantCulture);
}
