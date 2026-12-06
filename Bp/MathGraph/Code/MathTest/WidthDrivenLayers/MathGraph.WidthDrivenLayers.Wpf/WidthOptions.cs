using MathGraph.WidthDrivenLayers;

namespace MathGraph.WidthDrivenLayers.Wpf;

internal sealed class WidthOptions(int inputs, int outputs, int?[] fixedWidths, GraphBudget budget)
{
    private readonly FeasibleRange[] _ranges = Enumerable.Range(0, fixedWidths.Length)
        .Select(index => WidthDrivenGraph.GetLayerWidthRange(inputs, outputs, fixedWidths.Length, index, budget))
        .ToArray();

    internal static bool Contains(CountRange? range, int value) => range is { } bounds &&
        value >= bounds.Minimum && (bounds.Maximum is not int maximum || value <= maximum);

    internal FeasibleRange GetRange(int index)
    {
        var range = _ranges[index];
        if (range.WithinBudget is not { Maximum: int upper } || !OtherValuesAreValid(index) || !Fits(1, index))
            return new(range.Mathematical, null);

        return new(range.Mathematical, new CountRange(1, FindMaximum(upper, width => Fits(width, index))));
    }

    internal bool OtherValuesAreValid(int index) => fixedWidths.Select((width, i) => (width, i))
        .All(item => item.i == index || item.width is null || Contains(_ranges[item.i].Mathematical, item.width.Value));

    internal bool FitsMinimum => OtherValuesAreValid(-1) && Fits(1);

    internal LayerGraph Build()
    {
        if (fixedWidths.All(width => width is null))
            return WidthDrivenGraph.Build(inputs, outputs, fixedWidths.Length, budget: budget);

        var cap = FindMaximum(Math.Max(inputs, outputs), candidate => Fits(candidate, useIdeal: true));
        var widths = fixedWidths.Select((width, index) => width ?? Math.Min(IdealWidth(index), cap)).ToArray();
        return WidthDrivenGraph.Build(inputs, outputs, widths, budget);
    }

    private int IdealWidth(int index)
    {
        // 与库的自动选宽一致；混合模式只截顶留空的层。
        var smaller = Math.Min(inputs, outputs);
        var distance = inputs >= outputs ? fixedWidths.Length - 1 - index : index;
        return smaller + (int)((long)Math.Abs(inputs - outputs) * distance / fixedWidths.Length);
    }

    private bool Fits(int replacement, int editingIndex = -1, bool useIdeal = false)
    {
        long vertices = (long)inputs + outputs;
        long edges = 0;
        var previous = inputs;
        for (var i = 0; i < fixedWidths.Length; i++)
        {
            var width = i == editingIndex ? replacement : fixedWidths[i] ?? (useIdeal ? Math.Min(IdealWidth(i), replacement) : 1);
            vertices += width;
            edges += Math.Max(previous, width);
            previous = width;
        }

        return vertices <= budget.MaxVertices && edges + Math.Max(previous, outputs) <= budget.MaxEdges;
    }

    private static int FindMaximum(int upper, Func<int, bool> fits)
    {
        // 顶点数和相邻列宽的最大值之和都随被调宽度单调不减。
        var lower = 1;
        while (lower < upper)
        {
            var middle = lower + (upper - lower + 1) / 2;
            if (fits(middle))
                lower = middle;
            else
                upper = middle - 1;
        }

        return lower;
    }
}
