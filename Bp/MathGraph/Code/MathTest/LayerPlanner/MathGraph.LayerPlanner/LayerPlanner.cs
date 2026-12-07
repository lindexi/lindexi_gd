namespace MathGraph.LayerPlanner;

/// <summary>无状态的分层图规划入口。</summary>
public static class LayerPlanner
{
    /// <summary>枚举第一层的局部合法度对组合，并标记其全局可行性。</summary>
    public static IReadOnlyList<LayerChoice> GetChoices(LayerPlannerOptions options, LayerPlannerLimits? limits = null,
        CancellationToken cancellationToken = default)
        => new LayerPlannerSession(options, limits, cancellationToken).GetChoices(cancellationToken);

    /// <summary>生成一个完整方案；已证明无解时返回 null。</summary>
    public static LayerPlan? TryCreatePlan(LayerPlannerOptions options, LayerPlannerLimits? limits = null,
        CancellationToken cancellationToken = default)
        => new LayerPlannerSession(options, limits, cancellationToken).TryComplete(cancellationToken);

    /// <summary>查询指定真实层的全局可行宽度；忽略该层本身的固定值，以便重新编辑。</summary>
    public static IReadOnlyList<LayerRange> GetFeasibleWidths(LayerPlannerOptions options, int layerIndex,
        LayerPlannerLimits? limits = null, CancellationToken cancellationToken = default)
        => LayerPlannerSession.QueryWidths(options, layerIndex, limits, cancellationToken);

    /// <summary>查询 0–128 内全局可行的真实层数；保留所有已固定的层宽。</summary>
    public static IReadOnlyList<LayerRange> GetFeasibleLayerCounts(LayerPlannerOptions options,
        LayerPlannerLimits? limits = null, CancellationToken cancellationToken = default)
        => LayerPlannerSession.QueryLayerCounts(options, limits, cancellationToken);
}
