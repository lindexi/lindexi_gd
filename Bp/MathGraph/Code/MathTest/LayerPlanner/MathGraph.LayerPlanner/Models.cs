using System.Resources;

namespace MathGraph.LayerPlanner;

/// <summary>边界、真实层数、允许的内部度对，以及从第一真实层开始的固定宽度。宽度为 null 或未列出表示自动。</summary>
public sealed record LayerPlannerOptions(int P, int Q, int LayerCount, IReadOnlyCollection<LayerDegree>? AllowedDegrees = null,
    IReadOnlyList<int?>? FixedWidths = null);

/// <summary>包含最小值和最大值的连续整数区间。</summary>
public readonly record struct LayerRange(int Min, int Max);

/// <summary>真实层节点的正整数入度和出度。</summary>
public readonly record struct LayerDegree(int InputDegree, int OutputDegree);

/// <summary>一层中采用某个度对的节点数。</summary>
public readonly record struct LayerDegreeCount(LayerDegree Degree, int Count);

/// <summary>单会话的搜索预算，以及单次生成的接线预算。</summary>
public sealed record LayerPlannerLimits(
    int MaxStates = 100_000,
    int MaxCandidates = 1_000_000,
    int MaxCutEdges = 100_000,
    int MaxPlanEdges = 500_000);

/// <summary>触发异常的预算项。</summary>
public enum LayerPlannerBudget
{
    States,
    Candidates,
    CutEdges,
    PlanEdges
}

/// <summary>预算耗尽，结果未知或无法在预算内生成；不表示无解。</summary>
public sealed class LayerPlannerBudgetExceededException : InvalidOperationException
{
    private static readonly ResourceManager Messages = new("MathGraph.LayerPlanner.Messages", typeof(LayerPlannerBudgetExceededException).Assembly);

    internal LayerPlannerBudgetExceededException(LayerPlannerBudget budget, int limit)
        : base(Messages.GetString(budget.ToString()))
    {
        Budget = budget;
        Limit = limit;
    }

    /// <summary>超限的预算项。</summary>
    public LayerPlannerBudget Budget { get; }

    /// <summary>该预算项的上限。</summary>
    public int Limit { get; }
}

/// <summary>局部合法的度对组合及其是否能在精确剩余层数内完成；只列出非零节点数。</summary>
public sealed record LayerChoice(int Width, IReadOnlyList<LayerDegreeCount> DegreeCounts, long OutgoingEdges, bool IsGloballyFeasible);

/// <summary>节点地址；层索引 0 为输入边界，1 至 L 为真实层，L + 1 为输出边界。</summary>
public readonly record struct NodeAddress(int LayerIndex, int NodeIndex);

/// <summary>节点及其入度和出度。</summary>
public sealed record LayerNode(NodeAddress Address, int InputDegree, int OutputDegree);

/// <summary>节点的零基端口；输入和输出各自独立编号。</summary>
public readonly record struct PortEndpoint(NodeAddress Node, int PortIndex);

/// <summary>从输出端口到下一层输入端口的连接。</summary>
public readonly record struct PortConnection(PortEndpoint Source, PortEndpoint Target);

/// <summary>完整分层图；连接按源层、源节点和源端口排序。</summary>
public sealed record LayerPlan(
    IReadOnlyList<LayerNode> InputBoundary,
    IReadOnlyList<IReadOnlyList<LayerNode>> Layers,
    IReadOnlyList<LayerNode> OutputBoundary,
    IReadOnlyList<PortConnection> Connections);
