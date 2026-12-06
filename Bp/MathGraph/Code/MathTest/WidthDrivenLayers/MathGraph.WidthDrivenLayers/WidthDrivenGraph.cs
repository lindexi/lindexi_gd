namespace MathGraph.WidthDrivenLayers;

/// <summary>查询可行范围并生成逐列连接的宽度驱动图。</summary>
public static class WidthDrivenGraph
{
    private static readonly GraphBudget DefaultBudget = new();

    /// <summary>返回真实层数的数学范围，以及至少一种宽度方案能满足预算的层数范围。</summary>
    public static FeasibleRange GetLayerCountRange(int inputs, int outputs, GraphBudget? budget = null)
    {
        var limits = GetLimits(inputs, outputs, budget);
        var zeroLayers = inputs == outputs;
        var ports = (long)inputs + outputs;
        var zeroFits = zeroLayers && ports <= limits.MaxVertices && inputs <= limits.MaxEdges;

        if (inputs == 0 || outputs == 0)
        {
            return new(zeroLayers ? new CountRange(0, 0) : null, zeroFits ? new CountRange(0, 0) : null);
        }

        var maximum = Math.Min(limits.MaxLayers, Math.Min(limits.MaxVertices - ports, limits.MaxEdges - ports + 1));
        return new(new CountRange(zeroLayers ? 0 : 1, null),
            maximum >= 1 ? new CountRange(zeroFits ? 0 : 1, (int)maximum) : zeroFits ? new CountRange(0, 0) : null);
    }

    /// <summary>返回所有真实层统一使用同一个宽度时的可行范围。</summary>
    public static FeasibleRange GetFixedWidthRange(int inputs, int outputs, int layerCount, GraphBudget? budget = null) =>
        GetWidthRange(inputs, outputs, layerCount, null, budget);

    /// <summary>返回指定真实层（从 0 开始）的可行宽度；预算范围按其余层宽均为 1 计算。</summary>
    public static FeasibleRange GetLayerWidthRange(int inputs, int outputs, int layerCount, int layerIndex, GraphBudget? budget = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layerIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layerIndex, layerCount);
        return GetWidthRange(inputs, outputs, layerCount, layerIndex, budget);
    }

    /// <summary>按指定层数构图；未指定统一宽度时，选择预算内最贴近端口数量的平滑宽度。</summary>
    public static LayerGraph Build(int inputs, int outputs, int layerCount, int? fixedWidth = null, GraphBudget? budget = null)
    {
        var limits = GetLimits(inputs, outputs, budget);
        ValidateLayerCount(inputs, outputs, layerCount, limits);
        if (layerCount == 0)
        {
            if (fixedWidth.HasValue)
                throw new ArgumentException("零层图不能指定固定宽度。", nameof(fixedWidth));

            return BuildGraph(inputs, outputs, [], limits);
        }

        if (fixedWidth is int width)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width, nameof(fixedWidth));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(width, Math.Min(inputs, outputs), nameof(fixedWidth));
            if ((long)inputs + outputs + (long)layerCount * width > limits.MaxVertices ||
                (long)inputs + outputs + (long)(layerCount - 1) * width > limits.MaxEdges)
            {
                throw BudgetExceeded();
            }

            var fixedWidths = new int[layerCount];
            Array.Fill(fixedWidths, width);
            return BuildGraph(inputs, outputs, fixedWidths, limits);
        }

        var small = Math.Min(inputs, outputs);
        var large = Math.Max(inputs, outputs);

        int WidthAt(int index, int cap)
        {
            var distance = inputs >= outputs ? layerCount - 1 - index : index;
            var ideal = small + ((long)(large - small) * distance / layerCount);
            return (int)Math.Min(ideal, cap);
        }

        // 截顶不会增加顶点或边数，可二分寻找最大的可用上限。
        var cap = large;
        if (!Fits(inputs, outputs, layerCount, i => WidthAt(i, large), limits, out _, out _))
        {
            var low = 1;
            var high = large - 1;
            while (low < high)
            {
                var mid = low + (high - low + 1) / 2;
                if (Fits(inputs, outputs, layerCount, i => WidthAt(i, mid), limits, out _, out _))
                    low = mid;
                else
                    high = mid - 1;
            }

            cap = low;
        }

        var widths = new int[layerCount];
        for (var i = 0; i < widths.Length; i++)
            widths[i] = WidthAt(i, cap);

        return BuildGraph(inputs, outputs, widths, limits);
    }

    /// <summary>按显式宽度序列构图；中间层不受端口数量限制。</summary>
    public static LayerGraph Build(int inputs, int outputs, IReadOnlyList<int> layerWidths, GraphBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(layerWidths);
        var limits = GetLimits(inputs, outputs, budget);
        var layerCount = layerWidths.Count;
        ValidateLayerCount(inputs, outputs, layerCount, limits);
        var widths = new int[layerCount];
        for (var i = 0; i < widths.Length; i++)
        {
            var width = layerWidths[i];
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width, nameof(layerWidths));
            if ((i == 0 && width > inputs) || (i == widths.Length - 1 && width > outputs))
                throw new ArgumentException("首层宽度不能超过入口数，末层宽度不能超过出口数。", nameof(layerWidths));

            widths[i] = width;
        }

        return BuildGraph(inputs, outputs, widths, limits);
    }

    private static FeasibleRange GetWidthRange(int inputs, int outputs, int layerCount, int? layerIndex, GraphBudget? budget)
    {
        var limits = GetLimits(inputs, outputs, budget);
        ArgumentOutOfRangeException.ThrowIfNegative(layerCount);
        if (layerCount == 0 || inputs == 0 || outputs == 0)
            return default;

        int? mathMax = layerIndex switch
        {
            null => Math.Min(inputs, outputs),
            0 when layerCount == 1 => Math.Min(inputs, outputs),
            0 => inputs,
            var index when index == layerCount - 1 => outputs,
            _ => null
        };

        var mathematical = new CountRange(1, mathMax);
        var ports = (long)inputs + outputs;
        var baseEdges = ports + layerCount - 1;
        var vertexRoom = limits.MaxVertices - ports - layerCount;
        var edgeRoom = limits.MaxEdges - baseEdges;
        if (layerCount > limits.MaxLayers || vertexRoom < 0 || edgeRoom < 0)
            return new(mathematical, null);

        var extraVertexCost = layerIndex.HasValue ? 1 : layerCount;
        var extraEdgeCost = layerIndex is int i ? (i > 0 ? 1 : 0) + (i < layerCount - 1 ? 1 : 0) : layerCount - 1;
        var maximum = Math.Min(mathMax ?? int.MaxValue, 1 + vertexRoom / extraVertexCost);
        if (extraEdgeCost != 0)
            maximum = Math.Min(maximum, 1 + edgeRoom / extraEdgeCost);

        return new(mathematical, new CountRange(1, (int)maximum));
    }

    private static GraphBudget GetLimits(int inputs, int outputs, GraphBudget? budget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(inputs);
        ArgumentOutOfRangeException.ThrowIfNegative(outputs);
        budget ??= DefaultBudget;
        ArgumentOutOfRangeException.ThrowIfNegative(budget.MaxLayers);
        ArgumentOutOfRangeException.ThrowIfNegative(budget.MaxVertices);
        ArgumentOutOfRangeException.ThrowIfNegative(budget.MaxEdges);
        return budget with
        {
            MaxLayers = Math.Min(budget.MaxLayers, Array.MaxLength - 3),
            MaxVertices = Math.Min(budget.MaxVertices, Array.MaxLength),
            MaxEdges = Math.Min(budget.MaxEdges, Array.MaxLength)
        };
    }

    private static void ValidateLayerCount(int inputs, int outputs, int layerCount, GraphBudget limits)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layerCount);
        if (layerCount == 0 ? inputs != outputs : inputs == 0 || outputs == 0)
            throw new ArgumentException("零层要求入口数等于出口数；正层数要求两端口数均为正。", nameof(layerCount));

        var ports = (long)inputs + outputs;
        var minEdges = layerCount == 0 ? inputs : ports + layerCount - 1;
        if (layerCount > limits.MaxLayers || ports + layerCount > limits.MaxVertices || minEdges > limits.MaxEdges)
            throw BudgetExceeded();
    }

    private static bool Fits(int inputs, int outputs, int layerCount, Func<int, int> widthAt, GraphBudget limits,
        out int vertexCount, out int edgeCount)
    {
        var vertices = (long)inputs + outputs;
        long edges = 0;
        var previous = inputs;
        vertexCount = edgeCount = 0;
        for (var i = 0; i < layerCount; i++)
        {
            var current = widthAt(i);
            vertices += current;
            edges += Math.Max(previous, current);
            if (vertices > limits.MaxVertices || edges > limits.MaxEdges)
                return false;

            previous = current;
        }

        edges += Math.Max(previous, outputs);
        if (vertices > limits.MaxVertices || edges > limits.MaxEdges)
            return false;

        vertexCount = (int)vertices;
        edgeCount = (int)edges;
        return true;
    }

    private static LayerGraph BuildGraph(int inputs, int outputs, int[] widths, GraphBudget limits)
    {
        if (!Fits(inputs, outputs, widths.Length, i => widths[i], limits, out var vertexCount, out var edgeCount))
            throw BudgetExceeded();

        var offsets = new int[widths.Length + 3];
        offsets[1] = inputs;
        for (var i = 0; i < widths.Length; i++)
            offsets[i + 2] = offsets[i + 1] + widths[i];
        offsets[^1] = vertexCount;

        var edges = new LayerEdge[edgeCount];
        var degrees = new VertexDegree[vertexCount];
        var next = 0;
        for (var column = 0; column < offsets.Length - 2; column++)
        {
            var a = offsets[column + 1] - offsets[column];
            var b = offsets[column + 2] - offsets[column + 1];
            var count = Math.Max(a, b);
            for (var i = 0; i < count; i++)
            {
                var source = i % a;
                var target = i % b;
                edges[next++] = new LayerEdge(column, source, target);
                var sourceIndex = offsets[column] + source;
                var targetIndex = offsets[column + 1] + target;
                degrees[sourceIndex] = degrees[sourceIndex] with { OutDegree = degrees[sourceIndex].OutDegree + 1 };
                degrees[targetIndex] = degrees[targetIndex] with { InDegree = degrees[targetIndex].InDegree + 1 };
            }
        }

        return new LayerGraph(widths, offsets, edges, degrees);
    }

    private static InvalidOperationException BudgetExceeded() => new("图超出层数、顶点或边的预算，或超出数组容量。");
}
