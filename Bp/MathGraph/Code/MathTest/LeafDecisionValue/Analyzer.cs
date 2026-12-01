namespace LeafDecisionValue;

internal static class Analyzer
{
    internal static DecisionReport Analyze(Stream handoff, Stream controls)
    {
        var handoffRows = Input.Read(handoff, isHandoff: true);
        var controlRows = Input.Read(controls, isHandoff: false);
        var pairs = new List<PairResult>();
        foreach (var task in Input.Tasks)
        {
            foreach (var seed in Input.Seeds)
            {
                var continued = Required(controlRows, Input.Continue, "root");
                foreach (var (direction, points) in Input.Directions)
                {
                    var expanded = points.Select(point => Matched(handoffRows, Input.Expand, point)).ToArray();
                    var quadratics = points.Select(point => Matched(controlRows, Input.Quadratic, point)).ToArray();
                    var longRun = Matched(controlRows, Input.Long, direction);
                    pairs.Add(Evaluate(task, seed, direction, continued, expanded, quadratics, longRun));
                }

                Run Required(Dictionary<RowKey, Run> rows, string arm, string point)
                {
                    var key = new RowKey(task, seed, arm, point);
                    return rows.TryGetValue(key, out var run) ? run : throw new InvalidDataException($"Missing row: {key}.");
                }

                Run Matched(Dictionary<RowKey, Run> rows, string arm, string point)
                {
                    var run = Required(rows, arm, point);
                    if (run.Checkpoint != continued.Checkpoint)
                    {
                        throw new InvalidDataException($"Checkpoint mismatch: {new RowKey(task, seed, arm, point)}.");
                    }

                    return run;
                }
            }
        }

        return new DecisionReport(pairs, pairs.GroupBy(pair => (pair.Task, pair.Direction)).Select(Summarize).ToArray(),
            pairs.Sum(pair => pair.FailedExpansionPoints.Length), pairs.Count(pair => pair.FailedOverToContinue));
    }

    private static PairResult Evaluate(string task, int seed, string direction, Run continued, Run[] expanded,
        Run[] quadratics, Run longRun)
    {
        var eligible = expanded.Where(run => run.ValidationMse.HasValue).ToArray();
        var failed = expanded.Where(run => !run.ValidationMse.HasValue).ToArray();
        var selected = Rank(eligible).FirstOrDefault();
        var samePoint = selected is null ? null : quadratics.Single(run => run.Point == selected.Point);
        var bestQuadratic = Rank(quadratics).First();
        var deployed = Rank(eligible.Concat(quadratics).Append(continued)).First();

        // Test outcomes enter only after the validation decisions are fixed.
        var continuedResult = continued.Observe();
        var eligibleTests = eligible.Select(run => run.Observe().TestMse).ToArray();
        var randomAll = Mean(eligibleTests.Concat(Enumerable.Repeat(continuedResult.TestMse, failed.Length)));
        var budgetCap = Input.BudgetCap(expanded.Length);
        var expansionCost = expanded.Sum(run => run.Cost);
        var quadraticCost = quadratics.Sum(run => run.Cost);
        var cost = new PairCosts(budgetCap, continued.Cost, expansionCost, expanded.Sum(run => run.HandoffCost),
            failed.Sum(run => run.Cost), quadraticCost, continued.Cost + expansionCost + quadraticCost, longRun.Cost);

        return new PairResult(task, seed, direction, continued.Checkpoint,
            eligible.Select(run => run.Point).ToArray(), failed.Select(run => run.Point).ToArray(), selected is null,
            (selected ?? continued).Observe(), randomAll.GetValueOrDefault(), Mean(eligibleTests), continuedResult,
            samePoint?.Observe(), bestQuadratic.Observe(), deployed.Observe(), longRun.Observe(), cost);
    }

    private static IOrderedEnumerable<Run> Rank(IEnumerable<Run> runs) => runs
        .OrderBy(run => run.ValidationMse)
        .ThenBy(run => run.Arm switch { Input.Continue => 0, Input.Quadratic => 1, _ => 2 })
        .ThenBy(run => run.Point, StringComparer.Ordinal);

    private static DirectionSummary Summarize(IGrouping<(string Task, string Direction), PairResult> group)
    {
        var pairs = group.ToArray();
        return new DirectionSummary(group.Key.Task, group.Key.Direction, pairs.Length,
            pairs.Sum(pair => pair.EligibleExpansionPoints.Length + pair.FailedExpansionPoints.Length),
            pairs.Sum(pair => pair.FailedExpansionPoints.Length), pairs.Count(pair => pair.FailedOverToContinue),
            new Comparisons(
                Compare(pairs, pair => pair.ExpansionChoice.TestMse, pair => pair.RandomAllLeavesTestMse),
                Compare(pairs, pair => pair.ExpansionChoice.TestMse, pair => pair.RandomEligibleLeavesTestMse),
                Compare(pairs, pair => pair.ExpansionChoice.TestMse, pair => pair.SamePointQuadratic?.TestMse),
                Compare(pairs, pair => pair.ExpansionChoice.TestMse, pair => pair.Continue.TestMse),
                Compare(pairs, pair => pair.ExpansionChoice.TestMse, pair => pair.BestQuadratic.TestMse),
                Compare(pairs, pair => pair.DeploymentChoice.TestMse, pair => pair.Continue.TestMse),
                Compare(pairs, pair => pair.DeploymentChoice.TestMse, pair => pair.LongContinue.TestMse)),
            new SummaryCosts(pairs[0].Costs.BudgetCap,
                Ledger(pairs, pair => pair.Costs.EnumerationActual), Ledger(pairs, pair => pair.Costs.LongContinueActual),
                pairs.Count(pair => pair.Costs.EnumerationActualEqualsLongContinueActual),
                pairs.Count(pair => pair.Costs.LongContinueReachedBudgetCap)));
    }

    private static Comparison Compare(PairResult[] pairs, Func<PairResult, double> candidate,
        Func<PairResult, double?> reference)
    {
        var matched = pairs.Select(pair => (Candidate: candidate(pair), Reference: reference(pair)))
            .Where(pair => pair.Reference.HasValue)
            .Select(pair => (pair.Candidate, Reference: pair.Reference.GetValueOrDefault())).ToArray();
        return new Comparison(matched.Length, matched.Count(pair => pair.Candidate < pair.Reference),
            matched.Count(pair => pair.Candidate == pair.Reference), matched.Count(pair => pair.Candidate > pair.Reference),
            Mean(matched.Select(pair => pair.Candidate)), Mean(matched.Select(pair => pair.Reference)),
            Mean(matched.Select(pair => pair.Candidate - pair.Reference)));
    }

    private static LedgerTotals Ledger(PairResult[] pairs, Func<PairResult, int> cost)
    {
        var actual = pairs.Sum(pair => (long)cost(pair));
        var cap = pairs.Sum(pair => (long)pair.Costs.BudgetCap);
        return new LedgerTotals(actual, cap, cap - actual, (double)actual / pairs.Length);
    }

    private static double? Mean(IEnumerable<double> values)
    {
        var count = 0;
        var mean = 0.0;
        foreach (var value in values)
        {
            ++count;
            // A weighted update across signs avoids overflow for signed paired differences.
            mean = (mean < 0) != (value < 0) && mean != 0 && value != 0
                ? mean * ((double)(count - 1) / count) + value / count
                : mean + (value - mean) / count;
        }

        return count == 0 ? null : mean;
    }
}

internal sealed record DecisionReport(IReadOnlyList<PairResult> Pairs, DirectionSummary[] Summaries,
    int FailedExpansionCount, int AllFailedPairCount);

internal sealed record PairResult(string Task, int Seed, string Direction, double CheckpointValidationMse,
    string[] EligibleExpansionPoints, string[] FailedExpansionPoints, bool FailedOverToContinue,
    ObservedAction ExpansionChoice, double RandomAllLeavesTestMse, double? RandomEligibleLeavesTestMse,
    ObservedAction Continue, ObservedAction? SamePointQuadratic, ObservedAction BestQuadratic,
    ObservedAction DeploymentChoice, ObservedAction LongContinue, PairCosts Costs);

internal sealed record ObservedAction(string Arm, string Point, double ValidationMse, double TestMse, int ActualCost);

internal sealed record PairCosts(int BudgetCap, int ContinueActual, int ExpansionActual, int ExpansionHandoffActual,
    int FailedHandoffActual, int QuadraticActual, int EnumerationActual, int LongContinueActual)
{
    public int EnumerationUnspent => BudgetCap - EnumerationActual;
    public int LongContinueUnspent => BudgetCap - LongContinueActual;
    public bool EnumerationActualEqualsLongContinueActual => EnumerationActual == LongContinueActual;
    public bool LongContinueReachedBudgetCap => LongContinueUnspent == 0;
}

internal sealed record DirectionSummary(string Task, string Direction, int PairCount, int ExpansionCount,
    int FailedExpansionCount, int AllFailedPairCount, Comparisons Comparisons, SummaryCosts Costs);

internal sealed record Comparisons(Comparison ExpansionVsRandomAllLeaves, Comparison ExpansionVsRandomEligibleLeaves,
    Comparison ExpansionVsSamePointQuadratic, Comparison ExpansionVsContinue, Comparison ExpansionVsBestQuadratic,
    Comparison DeploymentVsContinue, Comparison DeploymentVsLongContinueUnderBudgetCap);

internal sealed record Comparison(int Denominator, int Wins, int Ties, int Losses,
    double? CandidateMeanTestMse, double? ReferenceMeanTestMse, double? MeanPairedTestMseDifference);

internal sealed record SummaryCosts(int BudgetCapPerPair, LedgerTotals Enumeration, LedgerTotals LongContinue,
    int EqualActualCostPairCount, int LongContinueReachedBudgetCapPairCount);

internal sealed record LedgerTotals(long ActualTotal, long BudgetCapTotal, long UnspentTotal, double MeanActual);
