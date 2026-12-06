namespace MathGraph.WidthDrivenLayers;

/// <summary>构图使用的顶点、边和真实层数量上限；实际还受数组容量限制。</summary>
public sealed record GraphBudget(int MaxLayers = 1_024, long MaxVertices = 1_000_000, long MaxEdges = 2_000_000);

/// <summary>闭区间；最大值为空表示数学上无上界。</summary>
public readonly record struct CountRange(int Minimum, int? Maximum);

/// <summary>数学范围和当前预算内的范围；空范围表示无可行值。</summary>
public readonly record struct FeasibleRange(CountRange? Mathematical, CountRange? WithinBudget);

/// <summary>从指定列的源点连接到下一列的目标点；点编号是列内索引。</summary>
public readonly record struct LayerEdge(int SourceColumn, int SourceIndex, int TargetIndex);

/// <summary>顶点在生成图中的入度和出度。</summary>
public readonly record struct VertexDegree(int InDegree, int OutDegree);

/// <summary>只读分层图，列 0 是入口，最后一列是出口。</summary>
public sealed class LayerGraph
{
    private readonly int[] _offsets;
    private readonly VertexDegree[] _degrees;

    internal LayerGraph(int[] widths, int[] offsets, LayerEdge[] edges, VertexDegree[] degrees)
    {
        LayerWidths = Array.AsReadOnly(widths);
        Edges = Array.AsReadOnly(edges);
        _offsets = offsets;
        _degrees = degrees;
    }

    /// <summary>按入口到出口顺序排列的真实层宽度。</summary>
    public IReadOnlyList<int> LayerWidths { get; }

    /// <summary>按源列和列间连边顺序排列的边。</summary>
    public IReadOnlyList<LayerEdge> Edges { get; }

    /// <summary>包含两个端口列的总列数。</summary>
    public int ColumnCount => _offsets.Length - 1;

    /// <summary>返回指定列的顶点数，包括端口列。</summary>
    public int GetColumnWidth(int column)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, ColumnCount);
        return _offsets[column + 1] - _offsets[column];
    }

    /// <summary>返回指定顶点在实际生成的边中的入度和出度。</summary>
    public VertexDegree GetDegree(int column, int index)
    {
        var width = GetColumnWidth(column);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, width);
        return _degrees[_offsets[column] + index];
    }
}
