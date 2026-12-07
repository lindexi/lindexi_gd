namespace MathGraph.PortFractal.Lib;

/// <summary>Both experiments share inputs, but differ in their treatment of outputs.</summary>
public enum OutputMode { StrictOneToOne, CollectByIndex }

/// <summary>Maximum numbers of actual leaves and flattened edges to materialize.</summary>
public readonly record struct GraphBudget(int MaxLeaves, int MaxEdges);

/// <summary>Structured failure details that callers can present in their own locale.</summary>
public abstract record GenerationDiagnostic;

/// <summary>Strict replacement cannot match the required tail outputs to the module outputs.</summary>
public sealed record StrictOutputMismatch(int RequiredOutputs, int AvailableOutputs) : GenerationDiagnostic;

/// <summary>The first depth exceeding the budget, with its full projected counts.</summary>
public sealed record BudgetExceeded(int Depth, long RequiredLeaves, long RequiredEdges, GraphBudget Budget)
    : GenerationDiagnostic;

/// <summary>Produces the fixed ordered-port template and its synchronous leaf replacements.</summary>
public static class FractalGenerator
{
    /// <summary>Number of logical inputs per leaf or module.</summary>
    public const int InputCount = 3;

    /// <summary>Number of logical outputs per leaf or module.</summary>
    public const int OutputCount = 2;

    /// <summary>The default allocation limits for the library experiment.</summary>
    public static GraphBudget DefaultBudget { get; } = new(4_000, 25_000);

    private static readonly int[] LayerWidths = [InputCount, OutputCount];
    private static readonly int TemplateLeafCount = LayerWidths.Sum();
    private static readonly int TemplateEdgeCount = LayerWidths[0] * LayerWidths[^1];

    /// <summary>Generates a full snapshot or returns a diagnostic without materializing a partial graph.</summary>
    public static bool TryGenerate(int depth, OutputMode mode,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DependencyGraph? graph,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out GenerationDiagnostic? diagnostic,
        GraphBudget? budget = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero((budget ?? DefaultBudget).MaxLeaves);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero((budget ?? DefaultBudget).MaxEdges);
        graph = null;
        diagnostic = mode switch
        {
            OutputMode.StrictOneToOne => new StrictOutputMismatch(LayerWidths[^1] * OutputCount, OutputCount),
            OutputMode.CollectByIndex => CheckBudget(depth, budget ?? DefaultBudget),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        if (diagnostic is not null)
            return false;

        graph = Build(depth);
        return true;
    }

    private static BudgetExceeded? CheckBudget(int depth, GraphBudget budget)
    {
        long leaves = TemplateLeafCount;
        long internalEdges = TemplateEdgeCount;
        long entryEdges = InputCount * LayerWidths[0];
        long exitEdges = LayerWidths[^1] * OutputCount;
        for (int round = 0; ; round++)
        {
            long edges = internalEdges + entryEdges + exitEdges;
            if (leaves > budget.MaxLeaves || edges > budget.MaxEdges)
                return new BudgetExceeded(round, leaves, edges, budget);
            if (round == depth)
                return null;

            // Per round: add the new templates, then fan each old edge across its replaced endpoints.
            internalEdges = leaves * TemplateEdgeCount + internalEdges * LayerWidths[^1] * LayerWidths[0];
            leaves *= TemplateLeafCount;
            entryEdges *= LayerWidths[0];
            exitEdges *= LayerWidths[^1];
        }
    }

    private static DependencyGraph Build(int depth)
    {
        var modules = new Dictionary<string, Vertex[][]>(StringComparer.Ordinal);
        var sources = CreateBoundary(VertexKind.ExternalSource, InputCount, -1);
        var terminals = CreateBoundary(VertexKind.ExternalTerminal, OutputCount, LayerWidths.Length);
        var edges = new List<DependencyEdge>();
        var root = Instantiate(DependencyGraph.RootAddress, 0, edges);
        Vertex[] leaves = root.SelectMany(layer => layer).ToArray();
        foreach (var source in sources)
        foreach (var target in root[0])
            edges.Add(new(new(source.Address, source.Index), new(target.Address, source.Index)));
        foreach (var source in root[^1])
        foreach (var target in terminals)
            edges.Add(new(new(source.Address, target.Index), new(target.Address, target.Index)));

        for (int round = 0; round < depth; round++)
        {
            var nextEdges = new List<DependencyEdge>();
            var nextLeaves = new List<Vertex>();
            var replacements = new Dictionary<string, Vertex[][]>(StringComparer.Ordinal);
            foreach (var leaf in leaves)
            {
                var instance = Instantiate(leaf.Address, leaf.Layer * LayerWidths.Length, nextEdges);
                replacements.Add(leaf.Address, instance);
                nextLeaves.AddRange(instance.SelectMany(layer => layer));
            }

            foreach (var edge in edges)
            foreach (var source in Rebind(edge.Source, isInput: false))
            foreach (var target in Rebind(edge.Target, isInput: true))
                nextEdges.Add(new(source, target));

            edges = nextEdges;
            leaves = nextLeaves.ToArray();
            terminals = terminals.Select(vertex => vertex with { Layer = vertex.Layer * LayerWidths.Length }).ToArray();

            IEnumerable<Port> Rebind(Port port, bool isInput)
            {
                if (!replacements.TryGetValue(port.VertexAddress, out var layers))
                {
                    yield return port;
                    yield break;
                }

                foreach (var leaf in isInput ? layers[0] : layers[^1])
                    yield return new Port(leaf.Address, port.Index);
            }
        }

        return new DependencyGraph(depth, [.. sources, .. leaves, .. terminals], edges.ToArray(), modules);

        Vertex[][] Instantiate(string address, int firstLayer, List<DependencyEdge> destination)
        {
            var layers = new Vertex[LayerWidths.Length][];
            for (int layer = 0; layer < layers.Length; layer++)
            {
                layers[layer] = new Vertex[LayerWidths[layer]];
                for (int index = 0; index < layers[layer].Length; index++)
                {
                    string child = FormattableString.Invariant($"{address}/{layer}:{index}");
                    layers[layer][index] = new Vertex(child, firstLayer + layer, index, VertexKind.Leaf);
                }
            }

            foreach (var source in layers[0])
            foreach (var target in layers[^1])
                destination.Add(new(new(source.Address, target.Index), new(target.Address, source.Index)));

            modules.Add(address, layers);
            return layers;
        }
    }

    private static Vertex[] CreateBoundary(VertexKind kind, int count, int layer) =>
        Enumerable.Range(0, count)
            .Select(index => new Vertex(FormattableString.Invariant($"{kind}/{index}"), layer, index, kind))
            .ToArray();
}
