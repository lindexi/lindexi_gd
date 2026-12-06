namespace MathGraph.LayerPlanner;

public sealed partial class LayerPlannerSession
{
    internal LayerPlannerSession(LayerPlannerOptions options, LayerPlannerLimits? limits, CancellationToken cancellationToken)
        : this(options, limits, new SearchBudget(), cancellationToken)
    {
    }

    internal static IReadOnlyList<LayerRange> QueryWidths(LayerPlannerOptions options, int layerIndex,
        LayerPlannerLimits? limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRange(options.LayerCount, 0, MaxLayers, nameof(options.LayerCount));
        ValidateRange(layerIndex, 1, options.LayerCount, nameof(layerIndex));
        int?[]? widths = SnapshotWidths(options.FixedWidths);
        if (widths is not null && layerIndex <= widths.Length)
            widths[layerIndex - 1] = null;
        var session = new LayerPlannerSession(options with { FixedWidths = widths }, limits, cancellationToken);
        return session.GetWidths(layerIndex, cancellationToken);
    }

    internal static IReadOnlyList<LayerRange> QueryLayerCounts(LayerPlannerOptions options, LayerPlannerLimits? limits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        int?[]? widths = SnapshotWidths(options.FixedWidths);
        var budget = new SearchBudget { UnconstrainedSuffixes = [] };
        var initial = new LayerPlannerSession(options with { LayerCount = MaxLayers, FixedWidths = widths }, limits, budget, cancellationToken);
        int minimum = initial.lastFixedLayer;
        if (initial.usesDefaultDegrees)
        {
            (long Min, long Max) reachable = (options.P, options.P);
            for (int layer = 0; layer <= MaxLayers; layer++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reachable.Min > reachable.Max)
                    break;
                if (layer >= minimum && options.Q >= reachable.Min && options.Q <= reachable.Max)
                    return Array.AsReadOnly(new[] { new LayerRange(layer, MaxLayers) });
                if (layer < MaxLayers)
                    reachable = DefaultForward(reachable, initial.fixedWidths[layer]);
            }
            return Array.Empty<LayerRange>();
        }

        List<int> counts = [];
        bool canAppend = initial.allowed.Contains(new(1, 1));
        for (int count = minimum; count <= MaxLayers; count++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = count == MaxLayers ? initial : new LayerPlannerSession(initial, count);
            if (!session.CanFinish(session.input, count, cancellationToken))
                continue;
            if (canAppend)
                return Array.AsReadOnly(new[] { new LayerRange(count, MaxLayers) });
            counts.Add(count);
        }
        return Compress(counts, cancellationToken);
    }

    private LayerPlannerSession(LayerPlannerSession template, int layerCount)
    {
        options = template.options with { LayerCount = layerCount };
        limits = template.limits;
        budget = template.budget;
        degrees = template.degrees;
        allowed = template.allowed;
        edgeChangeDivisor = template.edgeChangeDivisor;
        usesDefaultDegrees = template.usesDefaultDegrees;
        fixedWidths = template.fixedWidths;
        lastFixedLayer = template.lastFixedLayer;
        input = template.input;
        output = template.output;
        backwardBounds = BuildBounds();
    }

    private static int?[]? SnapshotWidths(IReadOnlyList<int?>? widths)
    {
        if (widths is null)
            return null;
        ValidateRange(widths.Count, 0, MaxLayers, nameof(LayerPlannerOptions.FixedWidths));
        return widths.ToArray();
    }

    private IReadOnlyList<LayerRange> GetWidths(int layerIndex, CancellationToken cancellationToken)
    {
        if (usesDefaultDegrees)
        {
            (long Min, long Max) reachable = (options.P, options.P);
            for (int layer = 0; layer < layerIndex; layer++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reachable = DefaultForward(reachable, fixedWidths[layer]);
                if (reachable.Min > reachable.Max)
                    return Array.Empty<LayerRange>();
            }
            var suffix = backwardBounds[options.LayerCount - layerIndex];
            long min = Math.Max(reachable.Min, suffix.Min);
            long max = Math.Min(reachable.Max, suffix.Max);
            return min <= max ? Array.AsReadOnly(new[] { new LayerRange((int)min, (int)max) }) : Array.Empty<LayerRange>();
        }

        HashSet<int> widths = [];
        HashSet<State> visited = [];
        Visit(input, options.LayerCount);
        return Compress(widths.Order(), cancellationToken);

        void Visit(DegreeProfile previous, int remaining)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WithinBounds(previous.Edges, remaining))
                return;
            CheckCut(previous.Edges);
            if (!visited.Add(new(previous, remaining)))
                return;
            ChargeState();
            bool isTarget = options.LayerCount - remaining + 1 == layerIndex;
            foreach (var shape in Enumerate(previous, backwardBounds[remaining - 1], WidthAt(remaining), cancellationToken))
            {
                if (!isTarget)
                    Visit(shape.Outputs, remaining - 1);
                else if (!widths.Contains(shape.Outputs.Width) && CanFinish(shape.Outputs, remaining - 1, cancellationToken))
                    widths.Add(shape.Outputs.Width);
            }
        }
    }

    private static (long Min, long Max) DefaultForward((long Min, long Max) previous, int width)
    {
        // For x incoming edges any width in [ceil(x/2), x] is realizable. These intervals have no gaps.
        long min = (previous.Min + 1) / 2;
        long max = previous.Max;
        return width == 0 ? (min, max) : (Math.Max(min, width), Math.Min(max, width));
    }

    private LayerShape DefaultNext(int incoming, int remaining)
    {
        int width = WidthAt(remaining);
        if (width == 0)
            width = (int)Math.Max((incoming + 1L) / 2, backwardBounds[remaining - 1].Min);
        return CreateDefaultShape(incoming, width);
    }

    private static LayerShape CreateDefaultShape(int incoming, int width)
    {
        int merges = incoming - width;
        int straight = width - merges;
        var counts = new List<LayerDegreeCount>(2);
        if (merges > 0)
            counts.Add(new(new(2, 1), merges));
        if (straight > 0)
            counts.Add(new(new(1, 1), straight));
        return new(counts.AsReadOnly(), DegreeProfile.Boundary(width));
    }

    private static IReadOnlyList<LayerRange> Compress(IEnumerable<int> ordered, CancellationToken cancellationToken)
    {
        List<LayerRange> result = [];
        foreach (int value in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Count != 0 && (long)result[^1].Max + 1 == value)
                result[^1] = new(result[^1].Min, value);
            else
                result.Add(new(value, value));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result.AsReadOnly();
    }
}
