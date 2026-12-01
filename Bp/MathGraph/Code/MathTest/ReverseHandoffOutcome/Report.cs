namespace MathGraph.ReverseHandoffOutcome;

internal sealed record PairedComparison(int SeedCount, double? MeanDifference, double? MedianDifference, int Wins, int Ties, int Losses)
{
    internal static PairedComparison Of(IEnumerable<double> differences)
    {
        var sorted = differences.Order().ToArray();
        int count = sorted.Length;
        return count == 0 ? new(0, null, null, 0, 0, 0) : new(count, sorted.Average(),
            (sorted[(count - 1) / 2] + sorted[count / 2]) / 2,
            sorted.Count(x => x < 0), sorted.Count(x => x == 0), sorted.Count(x => x > 0));
    }
}

internal sealed record CostRange(long Min, long Max, long Sum, double Mean)
{
    internal static CostRange Of(IEnumerable<long> costs)
    {
        var values = costs.ToArray();
        return new(values.Min(), values.Max(), values.Sum(), values.Average());
    }
}

internal sealed record ArmSummary(int LocalUpdates, int LeafCount, int HandoffPassed, int BothLeavesPassed,
    double MeanTestMse, PairedComparison VsFullBudgetContinue, CostRange TotalCost, CostRange Unspent,
    int ValidationKeptCandidate, int ValidationChoseContinue, int ValidationKeptExpanded, int ValidationKeptChargedFallback,
    double ValidationSelectedMeanTestMse, PairedComparison ValidationSelectedVsFullBudgetContinue,
    CostRange ValidationDiagnosticTotalCost, CostRange ValidationDiagnosticUnspent);

internal sealed record StratumSummary(string HandoffPattern, int LeafCount, int SeedCount,
    double? Mean256, double? Mean512, double? MeanFullBudgetContinue,
    PairedComparison LongMinusShort, PairedComparison ShortMinusContinue, PairedComparison LongMinusContinue);

internal sealed record TaskSummary(string Task, int SeedCount, double FullBudgetContinueMeanTestMse, ArmSummary Short, ArmSummary Long,
    PairedComparison LongMinusShort, StratumSummary[] HandoffStrata);

internal sealed record Report(object Protocol, object BudgetCases, TaskSummary[] Tasks, PairOutcome[] Pairs)
{
    internal static Report Create(PairOutcome[] pairs)
    {
        var root = FivePointGraph.Create();
        int rootParameters = CountParameters(root.Leaves);
        int localParameters = CountParameters(FivePointGraph.Template("", false).Leaves);
        int expandedParameters = CountParameters(root.Expand("A").Leaves);
        var groups = pairs.GroupBy(pair => pair.Task).Select(Summarize).ToArray();
        return new(new
        {
            Direction = "reverse 1->2 replacement of one leaf in the forward root",
            OrderedOutputs = new[] { "child A to root C", "child B to root D" },
            Operator = "z + a*tanh(z), z = dot(w, inputs) + b; independent parameters per output",
            Experiment.Tasks,
            Experiment.Seeds,
            Leaves = new[] { "A", "B" },
            LocalUpdates = new[] { Experiment.ShortUpdates, Experiment.LongUpdates },
            Experiment.TrainSize,
            Experiment.CalibrationSize,
            Experiment.ValidationSize,
            Experiment.TestSize,
            Experiment.TrainDomain,
            Experiment.CalibrationDomain,
            Experiment.ValidationDomain,
            Experiment.TestDomain,
            WarmupUpdates = Experiment.Warmup,
            Experiment.WarmupBatchDomain,
            Experiment.TaskBatchDomain,
            Experiment.LocalBatchDomain,
            Network.RootInitializationDomain,
            ExpansionInitializationDomains = new { A = Network.ExpansionInitializationDomain('A'), B = Network.ExpansionInitializationDomain('B') },
            Experiment.BatchSize,
            LearningRate = Experiment.Rate,
            Experiment.GradientClipNorm,
            Experiment.PortThreshold,
            BranchBudget = Experiment.Budget,
            ValidationDiagnosticBudget = 2 * Experiment.Budget,
            RootParameters = rootParameters,
            LocalParameters = localParameters,
            ExpandedParameters = expandedParameters,
            HandoffCost = "(trainSize + calibrationSize) * rootParameters + localUpdates * (batchSize + 1) * localParameters + calibrationSize * localParameters",
            CostScope = "Post-warmup proxy: tracing, local fitting, calibration and task training; not validation/test evaluation, FLOPs or time",
            UncertaintyUnit = "seed within task; A/B have equal weight; tasks share seeds and are not pooled as independent repetitions",
            ValidationDiagnostic = "For each leaf/duration compare its realized arm (expanded or charged fallback) with full-budget continuation on validation MSE; ties continue; charge both trials in each comparison, even if the deterministic control is reused",
            StrataWeighting = "Conditional description, not a policy: within each stratum average qualifying leaves of a seed, then weight represented seeds equally"
        }, new
        {
            FullBudgetContinue = TrainingCost.WithinBudget(0, rootParameters),
            Short = BudgetCase(Experiment.ShortUpdates),
            Long = BudgetCase(Experiment.LongUpdates)
        }, groups, pairs);

        object BudgetCase(int updates)
        {
            long handoff = Experiment.HandoffCost(updates, rootParameters, localParameters);
            return new { LocalUpdates = updates, Passed = TrainingCost.WithinBudget(handoff, expandedParameters),
                Failed = TrainingCost.WithinBudget(handoff, rootParameters) };
        }
    }

    private static int CountParameters(IEnumerable<Leaf> leaves) => leaves.Sum(leaf => leaf.Outputs * (leaf.Inputs + 2));

    private static TaskSummary Summarize(IGrouping<string, PairOutcome> group)
    {
        var rows = group.ToArray();
        var shortArm = SummarizeArm(rows, Experiment.ShortUpdates, leaf => leaf.Short, metrics => metrics.Mse256,
            metrics => metrics.ValidationSelected256Mse);
        var longArm = SummarizeArm(rows, Experiment.LongUpdates, leaf => leaf.Long, metrics => metrics.Mse512,
            metrics => metrics.ValidationSelected512Mse);
        return new(group.Key, rows.Length, rows.Average(row => row.EqualWeight.FullBudgetContinueMse), shortArm, longArm,
            PairedComparison.Of(rows.Select(row => row.EqualWeight.LongMinusShort)),
            [Stratum("bothPass", true, true), Stratum("longOnly", false, true),
                Stratum("shortOnly", true, false), Stratum("neitherPass", false, false)]);

        StratumSummary Stratum(string name, bool shortPass, bool longPass)
        {
            var matches = (from row in rows
                           from leaf in new[] { row.A, row.B }
                           where leaf.Short.Plan.HandoffPassed == shortPass && leaf.Long.Plan.HandoffPassed == longPass
                           select (row.Seed, leaf, Continue: row.EqualWeight.FullBudgetContinueMse)).ToArray();
            var perSeed = matches.GroupBy(match => match.Seed).Select(seed => (
                Short: seed.Average(x => x.leaf.Short.TestMse),
                Long: seed.Average(x => x.leaf.Long.TestMse),
                Continue: seed.First().Continue)).ToArray();
            return new(name, matches.Length, perSeed.Length,
                perSeed.Select(x => (double?)x.Short).Average(), perSeed.Select(x => (double?)x.Long).Average(),
                perSeed.Select(x => (double?)x.Continue).Average(),
                PairedComparison.Of(perSeed.Select(x => x.Long - x.Short)),
                PairedComparison.Of(perSeed.Select(x => x.Short - x.Continue)),
                PairedComparison.Of(perSeed.Select(x => x.Long - x.Continue)));
        }
    }

    private static ArmSummary SummarizeArm(PairOutcome[] rows, int updates, Func<LeafOutcome, ArmOutcome> arm,
        Func<SeedMetrics, double> candidateMse, Func<SeedMetrics, double> diagnosticMse)
    {
        var arms = rows.SelectMany(row => new[] { arm(row.A), arm(row.B) }).Select(outcome => outcome.Plan).ToArray();
        return new(updates, arms.Length, arms.Count(plan => plan.HandoffPassed),
            rows.Count(row => arm(row.A).Plan.HandoffPassed && arm(row.B).Plan.HandoffPassed),
            rows.Average(row => candidateMse(row.EqualWeight)),
            PairedComparison.Of(rows.Select(row => candidateMse(row.EqualWeight) - row.EqualWeight.FullBudgetContinueMse)),
            CostRange.Of(arms.Select(plan => plan.Candidate.Cost.TotalCost)), CostRange.Of(arms.Select(plan => plan.Candidate.Cost.Unspent)),
            arms.Count(plan => plan.Validation.Choice == ValidationChoice.Candidate),
            arms.Count(plan => plan.Validation.Choice == ValidationChoice.Continue),
            arms.Count(plan => plan.Validation.Action == TaskAction.Expanded),
            arms.Count(plan => plan.Validation.Action == TaskAction.ChargedFallback),
            rows.Average(row => diagnosticMse(row.EqualWeight)),
            PairedComparison.Of(rows.Select(row => diagnosticMse(row.EqualWeight) - row.EqualWeight.FullBudgetContinueMse)),
            CostRange.Of(arms.Select(plan => plan.Validation.TotalCost)), CostRange.Of(arms.Select(plan => plan.Validation.Unspent)));
    }
}
