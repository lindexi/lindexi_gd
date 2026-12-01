namespace MathGraph.ReverseHandoffBudget;

internal sealed record CheckpointSummary(int Updates, int Leaves, int Pass, int OnlyPort0Fails, int OnlyPort1Fails,
    int BothFail, int Port0Failures, int Port1Failures, double[] PortRmseMedian, int Pairs, int BothLeavesPass);

internal sealed record PassTransitions(int PassToPass, int PassToFail, int FailToPass, int FailToFail);
internal sealed record GroupSummary(string Scope, CheckpointSummary[] Checkpoints, PassTransitions Transitions128To512);
internal sealed record LeafPair(string Task, int Seed, int Updates, bool APass, bool BPass, bool BothPass);
internal sealed record DiagnosticAccounting(int FinalUpdates, int CalibrationPassesPerLeaf, long AdditionalCalibrationCostPerLeaf,
    long ProxyCostPerTrajectory, long TotalProxyCostForAllTrajectories);

internal sealed record Report(
    object Protocol,
    BudgetArm[] SingleCandidateBudgets,
    DiagnosticAccounting Diagnostic,
    GroupSummary[] Summaries,
    LeafPair[] Pairs,
    Observation[] Observations)
{
    internal static Report Run()
    {
        var rows = (from task in Experiment.Tasks
                    from seed in Experiment.Seeds
                    from row in Experiment.Run(seed, task)
                    select row).ToArray();
        var pairs = rows.GroupBy(row => (row.Task, row.Seed, row.Updates)).Select(group =>
        {
            var (task, seed, updates) = group.Key;
            bool aPass = group.Single(row => row.Leaf == "A").Outcome == Outcome.Pass;
            bool bPass = group.Single(row => row.Leaf == "B").Outcome == Outcome.Pass;
            return new LeafPair(task, seed, updates, aPass, bPass, aPass && bPass);
        }).ToArray();
        var summaries = new[] { Summarize("all", rows, pairs) }.Concat(Experiment.Tasks.Select(task =>
            Summarize(task, rows.Where(row => row.Task == task).ToArray(), pairs.Where(pair => pair.Task == task).ToArray()))).ToArray();

        var root = FivePointGraph.Create();
        int rootParameters = CountParameters(root.Leaves);
        int subgraphParameters = CountParameters(FivePointGraph.Template("", false).Leaves);
        int expandedParameters = CountParameters(root.Expand("A").Leaves);
        var budgets = Experiment.Checkpoints.Select(updates => BudgetArm.Calculate(updates, rootParameters, subgraphParameters, expandedParameters)).ToArray();
        int finalUpdates = Experiment.Checkpoints[^1];
        long diagnosticCost = Experiment.DiagnosticCost(finalUpdates, Experiment.Checkpoints.Count, rootParameters, subgraphParameters);
        var diagnostic = new DiagnosticAccounting(finalUpdates, Experiment.Checkpoints.Count, diagnosticCost - budgets[^1].HandoffCost,
            diagnosticCost, diagnosticCost * (rows.Length / Experiment.Checkpoints.Count));

        return new(new
        {
            Direction = "reverse 1->2",
            OrderedPorts = new[] { "0: child A output to root C", "1: child B output to root D" },
            Operator = "z + a*tanh(z), z = dot(w, inputs) + b; independent parameters per output",
            Experiment.Tasks,
            Experiment.Seeds,
            Leaves = new[] { "A", "B" },
            Experiment.Checkpoints,
            Experiment.TrainSize,
            Experiment.TrainDomain,
            Experiment.CalibrationSize,
            Experiment.CalibrationDomain,
            WarmupUpdates = Experiment.Warmup,
            Experiment.WarmupBatchDomain,
            Experiment.LocalBatchDomain,
            RootInitializationDomain = Network.RootInitializationDomain,
            ExpansionInitializationDomains = new[] { Network.ExpansionInitializationDomain('A'), Network.ExpansionInitializationDomain('B') },
            Experiment.BatchSize,
            LearningRate = Experiment.Rate,
            Experiment.GradientClipNorm,
            Experiment.PortThreshold,
            BranchBudget = Experiment.Budget,
            RootParameters = rootParameters,
            SubgraphParameters = subgraphParameters,
            ExpandedParameters = expandedParameters,
            CostUnits = "LeafHandoff proxy; original warmup excluded; whole-graph steps are capacity only, conditional on passing",
            PostHandoffTrainingPerformed = false,
            TestSetGenerated = false
        }, budgets, diagnostic, summaries, pairs, rows);
    }

    private static int CountParameters(IReadOnlyList<Leaf> leaves) => leaves.Sum(leaf => leaf.Outputs * (leaf.Inputs + 2));

    internal static GroupSummary Summarize(string scope, Observation[] rows, LeafPair[] pairs)
    {
        var checkpoints = Experiment.Checkpoints.Select(updates =>
        {
            var current = rows.Where(row => row.Updates == updates).ToArray();
            var currentPairs = pairs.Where(pair => pair.Updates == updates).ToArray();
            int only0 = current.Count(row => row.Outcome == Outcome.OnlyPort0Fails);
            int only1 = current.Count(row => row.Outcome == Outcome.OnlyPort1Fails);
            int both = current.Count(row => row.Outcome == Outcome.BothFail);
            return new CheckpointSummary(updates, current.Length, current.Count(row => row.Outcome == Outcome.Pass),
                only0, only1, both, only0 + both, only1 + both,
                [Median(current.Select(row => row.PortRmse[0])), Median(current.Select(row => row.PortRmse[1]))],
                currentPairs.Length, currentPairs.Count(pair => pair.BothPass));
        }).ToArray();

        var transitions = rows.GroupBy(row => (row.Task, row.Seed, row.Leaf)).Select(group => (
            Before: group.Single(row => row.Updates == Experiment.BudgetBaseline).Outcome == Outcome.Pass,
            After: group.Single(row => row.Updates == Experiment.Checkpoints[^1]).Outcome == Outcome.Pass)).ToArray();
        return new(scope, checkpoints, new(
            transitions.Count(t => t.Before && t.After), transitions.Count(t => t.Before && !t.After),
            transitions.Count(t => !t.Before && t.After), transitions.Count(t => !t.Before && !t.After)));
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }
}
