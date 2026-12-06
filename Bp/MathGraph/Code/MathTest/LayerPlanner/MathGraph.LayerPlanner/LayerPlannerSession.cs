using System.Resources;

namespace MathGraph.LayerPlanner;

/// <summary>逐层选择度对组合的独立会话；不支持并发调用。</summary>
public sealed partial class LayerPlannerSession
{
    private const int MaxLayers = 128;
    private const int MaxEdges = 1_000_000;
    private static readonly ResourceManager Messages = new("MathGraph.LayerPlanner.Messages", typeof(LayerPlannerSession).Assembly);

    private readonly LayerPlannerOptions options;
    private readonly LayerPlannerLimits limits;
    private readonly LayerDegree[] degrees;
    private readonly HashSet<LayerDegree> allowed;
    private readonly int edgeChangeDivisor;
    private readonly int[] fixedWidths;
    private readonly int lastFixedLayer;
    private readonly bool usesDefaultDegrees;
    private readonly SearchBudget budget;
    private readonly (long Min, long Max)[] backwardBounds;
    private readonly DegreeProfile input;
    private readonly DegreeProfile output;
    private readonly List<LayerShape> selected = [];
    private readonly Dictionary<State, LayerShape?> continuations = [];
    private IReadOnlyList<LayerChoice>? choices;

    /// <summary>创建会话并快照度对及宽度约束。P、Q 必须为正，真实层数为 0–128。</summary>
    public LayerPlannerSession(LayerPlannerOptions options, LayerPlannerLimits? limits = null)
        : this(options, limits, new SearchBudget(), default)
    {
    }

    private LayerPlannerSession(LayerPlannerOptions options, LayerPlannerLimits? limits, SearchBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        this.limits = limits ?? new();
        this.budget = budget;
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRange(options.P, 1, int.MaxValue, nameof(options.P));
        ValidateRange(options.Q, 1, int.MaxValue, nameof(options.Q));
        ValidateRange(options.LayerCount, 0, MaxLayers, nameof(options.LayerCount));
        ValidateRange(this.limits.MaxStates, 1, 250_000, nameof(LayerPlannerLimits.MaxStates));
        ValidateRange(this.limits.MaxCandidates, 1, 5_000_000, nameof(LayerPlannerLimits.MaxCandidates));
        ValidateRange(this.limits.MaxCutEdges, 1, MaxEdges, nameof(LayerPlannerLimits.MaxCutEdges));
        ValidateRange(this.limits.MaxPlanEdges, 1, MaxEdges, nameof(LayerPlannerLimits.MaxPlanEdges));
        CheckCut(options.P);
        CheckCut(options.Q);

        fixedWidths = new int[options.LayerCount];
        if (options.FixedWidths is { } widths)
        {
            ValidateRange(widths.Count, 0, MaxLayers, nameof(options.FixedWidths));
            for (int i = 0; i < widths.Count; i++)
            {
                if (widths[i] is not int width)
                    continue;
                ValidateRange(i + 1, 1, options.LayerCount, nameof(options.FixedWidths));
                ValidateRange(width, 1, int.MaxValue, nameof(options.FixedWidths));
                fixedWidths[i] = width;
                lastFixedLayer = i + 1;
            }
        }

        allowed = [];
        foreach (var degree in options.AllowedDegrees ?? [new(1, 1), new(2, 1)])
        {
            cancellationToken.ThrowIfCancellationRequested();
            allowed.Add(degree);
        }
        usesDefaultDegrees = allowed.Count == 2 && allowed.Contains(new(1, 1)) && allowed.Contains(new(2, 1));
        foreach (var degree in allowed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (degree.InputDegree <= 0 || degree.OutputDegree <= 0)
                throw new ArgumentOutOfRangeException(nameof(options.AllowedDegrees), degree, Messages.GetString("InvalidDegrees"));
            edgeChangeDivisor = DegreeCombinations.Gcd(edgeChangeDivisor, Math.Abs(degree.InputDegree - degree.OutputDegree));
        }
        degrees = allowed.OrderBy(degree => degree, DegreeCombinations.Order).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        input = DegreeProfile.Boundary(options.P);
        output = DegreeProfile.Boundary(options.Q);
        backwardBounds = BuildBounds();
    }

    /// <summary>已选定的真实层数。</summary>
    public int SelectedLayerCount => selected.Count;

    /// <summary>按宽度升序返回所有局部合法组合，包括不可补全的选项；选完后返回空列表。</summary>
    public IReadOnlyList<LayerChoice> GetChoices(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int remaining = options.LayerCount - selected.Count;
        if (remaining == 0)
            return Array.Empty<LayerChoice>();
        if (choices is not null)
            return choices;

        var result = Enumerate(CurrentOutputs(), (1, long.MaxValue), WidthAt(remaining), cancellationToken)
            .Select(shape => Describe(shape, remaining, cancellationToken)).OrderBy(choice => choice.Width).ToList();
        cancellationToken.ThrowIfCancellationRequested();
        return choices = result.AsReadOnly();
    }

    /// <summary>提交指定宽度的任一可补全组合；无效选择或预算超限时不提交。</summary>
    public LayerChoice SelectWidth(int width, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int remaining = RequireNextLayer();
        int fixedWidth = WidthAt(remaining);
        if (fixedWidth != 0 && width != fixedWidth)
            throw new ArgumentOutOfRangeException(nameof(width), width, Messages.GetString("InvalidWidth"));
        if (usesDefaultDegrees)
        {
            int incoming = CurrentOutputs().Width;
            if (width >= (incoming + 1L) / 2 && width <= incoming && WithinBounds(width, remaining - 1))
            {
                var shape = CreateDefaultShape(incoming, width);
                return Commit(shape, Describe(shape, remaining, cancellationToken));
            }
        }
        else if (choices is not null)
        {
            var choice = choices.FirstOrDefault(choice => choice.Width == width && choice.IsGloballyFeasible);
            if (choice is not null)
                return SelectChoice(choice, cancellationToken);
        }
        else if (width > 0)
        {
            var candidates = Enumerate(CurrentOutputs(), backwardBounds[remaining - 1], width, cancellationToken);
            foreach (var shape in candidates)
            {
                var choice = Describe(shape, remaining, cancellationToken);
                if (choice.IsGloballyFeasible)
                    return Commit(shape, choice);
            }
        }
        throw new ArgumentOutOfRangeException(nameof(width), width, Messages.GetString("InvalidWidth"));
    }

    /// <summary>按度对计数提交指定组合；重新验证可行性，不信任候选的派生字段。</summary>
    public LayerChoice SelectChoice(LayerChoice choice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(choice);
        cancellationToken.ThrowIfCancellationRequested();
        int remaining = RequireNextLayer();
        var previous = CurrentOutputs();
        HashSet<LayerDegree> seen = [];
        List<LayerDegreeCount> counts = [];
        long incoming = 0;
        long width = 0;
        if (choice.DegreeCounts is null)
            throw InvalidChoice();
        foreach (var term in choice.DegreeCounts)
        {
            if (term.Count <= 0 || !allowed.Contains(term.Degree) || !seen.Add(term.Degree))
                throw InvalidChoice();
            cancellationToken.ThrowIfCancellationRequested();
            incoming += (long)term.Degree.InputDegree * term.Count;
            width += term.Count;
            if (incoming > previous.Edges)
                throw InvalidChoice();
            counts.Add(term);
        }
        int fixedWidth = WidthAt(remaining);
        if (incoming != previous.Edges || (fixedWidth != 0 && width != fixedWidth))
            throw InvalidChoice();
        counts.Sort((left, right) => DegreeCombinations.Order.Compare(left.Degree, right.Degree));
        if (!previous.CanConnectTo(DegreeProfile.Create(counts, input: true)))
            throw InvalidChoice();

        var shape = new LayerShape(counts.AsReadOnly(), DegreeProfile.Create(counts, input: false));
        var validated = Describe(shape, remaining, cancellationToken);
        if (!validated.IsGloballyFeasible)
            throw InvalidChoice();
        return Commit(shape, validated);

        static ArgumentException InvalidChoice() => new(Messages.GetString("InvalidChoice"), nameof(choice));
    }

    /// <summary>保留已选前缀，自动补全并接线；不推进会话，已证明无解时返回 null。</summary>
    public LayerPlan? TryComplete(CancellationToken cancellationToken = default)
    {
        int remaining = options.LayerCount - selected.Count;
        var previous = CurrentOutputs();
        if (!CanFinish(previous, remaining, cancellationToken))
            return null;

        var path = new List<LayerShape>(selected);
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = usesDefaultDegrees ? DefaultNext(previous.Width, remaining) : continuations[new(previous, remaining)]!;
            path.Add(next);
            previous = next.Outputs;
            remaining--;
        }

        long totalEdges = options.P;
        foreach (var shape in path)
            totalEdges += shape.Outputs.Edges;
        if (totalEdges > limits.MaxPlanEdges)
            throw new LayerPlannerBudgetExceededException(LayerPlannerBudget.PlanEdges, limits.MaxPlanEdges);
        return PlanWiring.Create(options, path, (int)totalEdges, cancellationToken);
    }

    /// <summary>回退到指定的已选层数，保留之前的选择及原固定宽度约束。</summary>
    public void ResetToLayer(int selectedLayerCount)
    {
        ValidateRange(selectedLayerCount, 0, selected.Count, nameof(selectedLayerCount));
        selected.RemoveRange(selectedLayerCount, selected.Count - selectedLayerCount);
        choices = null;
    }

    private int WidthAt(int remaining) => fixedWidths[options.LayerCount - remaining];

    private int RequireNextLayer() => selected.Count == options.LayerCount
        ? throw new InvalidOperationException(Messages.GetString("Complete"))
        : options.LayerCount - selected.Count;

    private LayerChoice Commit(LayerShape shape, LayerChoice choice)
    {
        selected.Add(shape);
        choices = null;
        return choice;
    }

    private LayerChoice Describe(LayerShape shape, int remaining, CancellationToken cancellationToken) => new(shape.Outputs.Width,
        shape.Counts, shape.Outputs.Edges, CanFinish(shape.Outputs, remaining - 1, cancellationToken));

    private DegreeProfile CurrentOutputs() => selected.Count == 0 ? input : selected[^1].Outputs;

    private bool CanFinish(DegreeProfile previous, int remaining, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long edges = previous.Edges;
        if (!WithinBounds(edges, remaining))
            return false;
        CheckCut(edges);
        if (usesDefaultDegrees)
            return true;
        if (remaining == 0)
            return previous.CanConnectTo(output);

        var state = new State(previous, remaining);
        // After the last fixed layer, the suffix depends only on the profile and remaining depth.
        var cache = options.LayerCount - remaining >= lastFixedLayer
            ? budget.UnconstrainedSuffixes ?? continuations : continuations;
        if (cache.TryGetValue(state, out var cached))
            return cached is not null;
        ChargeState();

        LayerShape? witness = null;
        foreach (var shape in Enumerate(previous, backwardBounds[remaining - 1], WidthAt(remaining), cancellationToken))
        {
            if (CanFinish(shape.Outputs, remaining - 1, cancellationToken))
            {
                witness = shape;
                break;
            }
        }
        cache.Add(state, witness);
        return witness is not null;
    }

    private bool WithinBounds(long edges, int remaining)
    {
        var (min, max) = backwardBounds[remaining];
        return edges >= min && edges <= max
            && (edgeChangeDivisor == 0 || (edges - options.Q) % edgeChangeDivisor == 0);
    }

    private IEnumerable<LayerShape> Enumerate(DegreeProfile previous, (long Min, long Max) bounds, int width, CancellationToken cancellationToken)
        => DegreeCombinations.Enumerate(degrees, previous, bounds, width, ChargeCandidate, cancellationToken);

    private (long Min, long Max)[] BuildBounds()
    {
        var bounds = new (long Min, long Max)[options.LayerCount + 1];
        bounds[0] = (options.Q, options.Q);
        if (usesDefaultDegrees)
        {
            for (int i = 1; i < bounds.Length; i++)
            {
                var (min, max) = bounds[i - 1];
                int width = WidthAt(i);
                if (width != 0)
                    (min, max) = (Math.Max(min, width), Math.Min(max, width));
                // No default layer can grow beyond the input boundary.
                bounds[i] = min > max ? (1, 0) : (min, Math.Min(2 * max, options.P));
            }
            return bounds;
        }
        if (degrees.Length == 0)
        {
            Array.Fill(bounds, (1L, 0L), 1, options.LayerCount);
            return bounds;
        }

        var slowest = degrees[0];
        var fastest = degrees[^1];
        int minInputDegree = degrees.Min(degree => degree.InputDegree);
        int maxInputDegree = degrees.Max(degree => degree.InputDegree);
        int minOutputDegree = degrees.Min(degree => degree.OutputDegree);
        int maxOutputDegree = degrees.Max(degree => degree.OutputDegree);
        for (int i = 1; i < bounds.Length; i++)
        {
            var previous = bounds[i - 1];
            int width = WidthAt(i);
            if (width != 0)
                previous = (Math.Max(previous.Min, (long)width * minOutputDegree), Math.Min(previous.Max, (long)width * maxOutputDegree));
            bounds[i] = previous.Min > previous.Max ? (1, 0) :
                (Math.Max(Scale(previous.Min, fastest, roundUp: true), (long)width * minInputDegree),
                 Math.Min(Scale(previous.Max, slowest, roundUp: false), width == 0 ? long.MaxValue : (long)width * maxInputDegree));
            if (bounds[i].Min > bounds[i].Max)
            {
                Array.Fill(bounds, (1L, 0L), i, bounds.Length - i);
                break;
            }
        }
        return bounds;
    }

    private static long Scale(long edges, LayerDegree degree, bool roundUp)
    {
        // A saturated upper bound remains unbounded even if a later step shrinks it.
        if (!roundUp && edges == long.MaxValue)
            return long.MaxValue;
        Int128 numerator = (Int128)edges * degree.InputDegree + (roundUp ? degree.OutputDegree - 1 : 0);
        return (long)Int128.Min(numerator / degree.OutputDegree, long.MaxValue);
    }

    private void CheckCut(long edges)
    {
        if (edges > limits.MaxCutEdges)
            throw new LayerPlannerBudgetExceededException(LayerPlannerBudget.CutEdges, limits.MaxCutEdges);
    }

    private void ChargeCandidate()
    {
        if (budget.Candidates == limits.MaxCandidates)
            throw new LayerPlannerBudgetExceededException(LayerPlannerBudget.Candidates, limits.MaxCandidates);
        budget.Candidates++;
    }

    private void ChargeState()
    {
        if (budget.States == limits.MaxStates)
            throw new LayerPlannerBudgetExceededException(LayerPlannerBudget.States, limits.MaxStates);
        budget.States++;
    }

    private sealed class SearchBudget
    {
        internal int States;
        internal int Candidates;
        internal Dictionary<State, LayerShape?>? UnconstrainedSuffixes;
    }

    private static void ValidateRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
            throw new ArgumentOutOfRangeException(name, value, Messages.GetString("UnsupportedValue"));
    }

    private readonly record struct State(DegreeProfile Previous, int Remaining);
}
