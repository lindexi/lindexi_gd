namespace MathGraph.ReversibleGrowth;

/// <summary>Arity of the leaf being considered for five-point replacement.</summary>
public enum LeafDirection
{
    Forward,
    Reverse
}

/// <summary>A leaf path and its replacement direction.</summary>
public sealed record GrowthLeaf(string Path, LeafDirection Direction);

/// <summary>Measured handoff cost and ordered calibration errors.</summary>
public sealed record HandoffResult(long Cost, IReadOnlyList<double> PortErrors);

/// <summary>Operations supplied by the model and training backend; all costs use one unit.</summary>
public interface IGrowthBackend<TModel>
{
    /// <summary>Copies the checkpoint, optionally replacing exactly one leaf in the copy.</summary>
    TModel Fork(TModel checkpoint, GrowthLeaf? leaf);

    /// <summary>Fits only the new subgraph to the original leaf's ordered trace, then calibrates on held-out samples.</summary>
    HandoffResult FitAndCalibrate(TModel checkpoint, TModel candidate, GrowthLeaf leaf, long budget);

    /// <summary>Trains all model parameters within the given budget and returns measured training cost.</summary>
    long Train(TModel model, long budget);

    /// <summary>Measures task loss on validation data, never on the final test set.</summary>
    double ValidationLoss(TModel model);
}

/// <summary>Outcome of a candidate's trial.</summary>
public enum GrowthOutcome
{
    HandoffFailed,
    InsufficientGain,
    NotSelected,
    Committed
}

/// <summary>Audit record for a single candidate, including rejected attempts.</summary>
public sealed record GrowthTrial(GrowthLeaf Leaf, IReadOnlyList<double> PortErrors, double? Gain,
    long HandoffCost, long TrainingCost, GrowthOutcome Outcome);

/// <summary>The trained continuation to keep and the costs needed to reproduce the comparison.</summary>
public sealed record GrowthResult<TModel>(TModel Model, double BaselineLoss, long BaselineCost,
    long TotalCost, IReadOnlyList<GrowthTrial> Trials);

/// <summary>Runs the handoff, task comparison and commitment protocol for one checkpoint.</summary>
public static class GrowthRound
{
    /// <summary>Gives the baseline and each candidate the same budget; handoff is charged to the candidate first.</summary>
    public static GrowthResult<TModel> Run<TModel>(TModel checkpoint, IGrowthBackend<TModel> backend,
        IReadOnlyList<GrowthLeaf> leaves, long budget, IReadOnlyList<double> forwardTolerances,
        IReadOnlyList<double> reverseTolerances, double minimumGain)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(leaves);
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        ValidateTolerances(forwardTolerances, 1);
        ValidateTolerances(reverseTolerances, 2);
        if (!double.IsFinite(minimumGain) || minimumGain < 0)
            throw new ArgumentOutOfRangeException(nameof(minimumGain));

        var baseline = backend.Fork(checkpoint, null);
        long baselineCost = Train(backend, baseline, budget);
        double baselineLoss = Measure(backend, baseline);
        long totalCost = baselineCost;
        var retained = baseline;
        var trials = new List<GrowthTrial>(leaves.Count);
        int winner = -1;
        double bestGain = minimumGain;

        foreach (var leaf in leaves)
        {
            var candidate = backend.Fork(checkpoint, leaf);
            var handoff = backend.FitAndCalibrate(checkpoint, candidate, leaf, budget);
            CheckCost(handoff.Cost, budget);
            totalCost = checked(totalCost + handoff.Cost);
            var errors = Array.AsReadOnly(handoff.PortErrors.ToArray());
            var tolerances = leaf.Direction == LeafDirection.Forward ? forwardTolerances : reverseTolerances;
            if (errors.Count != tolerances.Count)
                throw new InvalidOperationException("Calibration did not return one error per ordered output port.");

            if (errors.Where((error, port) => !double.IsFinite(error) || error < 0 || error > tolerances[port]).Any())
            {
                trials.Add(new(leaf, errors, null, handoff.Cost, 0, GrowthOutcome.HandoffFailed));
                continue;
            }

            long trainingCost = Train(backend, candidate, budget - handoff.Cost);
            totalCost = checked(totalCost + trainingCost);
            double gain = baselineLoss - Measure(backend, candidate);
            if (gain > bestGain)
            {
                winner = trials.Count;
                bestGain = gain;
                retained = candidate;
            }

            var outcome = gain > minimumGain ? GrowthOutcome.NotSelected : GrowthOutcome.InsufficientGain;
            trials.Add(new(leaf, errors, gain, handoff.Cost, trainingCost, outcome));
        }

        if (winner >= 0)
            trials[winner] = trials[winner] with { Outcome = GrowthOutcome.Committed };

        return new(retained, baselineLoss, baselineCost, totalCost, trials.AsReadOnly());
    }

    private static void ValidateTolerances(IReadOnlyList<double> tolerances, int count)
    {
        ArgumentNullException.ThrowIfNull(tolerances);
        if (tolerances.Count != count || tolerances.Any(tolerance => !double.IsFinite(tolerance) || tolerance < 0))
            throw new ArgumentException("Expected one finite nonnegative tolerance per ordered output port.", nameof(tolerances));
    }

    private static long Train<TModel>(IGrowthBackend<TModel> backend, TModel model, long budget)
    {
        long cost = budget == 0 ? 0 : backend.Train(model, budget);
        CheckCost(cost, budget);
        return cost;
    }

    private static void CheckCost(long cost, long budget)
    {
        if (cost < 0 || cost > budget)
            throw new InvalidOperationException("Measured cost is outside the allotted budget.");
    }

    private static double Measure<TModel>(IGrowthBackend<TModel> backend, TModel model)
    {
        double loss = backend.ValidationLoss(model);
        if (!double.IsFinite(loss) || loss < 0)
            throw new InvalidOperationException("Validation loss must be finite and nonnegative.");
        return loss;
    }
}
