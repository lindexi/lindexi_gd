namespace MathGraph.InteractionIncrementalProbe;

internal enum ActionChoice { Continue, Quadratic, Expand }
internal enum Deployment { Root, QuadraticE, ExpandedE }

internal sealed record StepCost(int Parameters, int Updates, long UnitCost)
{
    public long Total => Updates * UnitCost;
}

internal sealed record ProbeCost(int Branches, long DecisionForward, StepCost PerBranchTraining)
{
    public long TrainingTotal => Branches * PerBranchTraining.Total;
    public long Total => DecisionForward + TrainingTotal;
}

internal sealed record HandoffCost(long TrainTraceCost, long CalibrationTraceCost, StepCost LocalTraining, long CalibrationCost)
{
    public long Total => TrainTraceCost + CalibrationTraceCost + LocalTraining.Total + CalibrationCost;
}

internal sealed record ArmCost(long Limit, ProbeCost? Probe, HandoffCost? Handoff, StepCost Task)
{
    public long Upfront => (Probe?.Total ?? 0) + (Handoff?.Total ?? 0);
    public long Actual => Upfront + Task.Total;
    public long Remaining => Limit - Actual;
}

internal sealed record Outcome(ActionChoice Selected, Deployment Deployment, double? PortRmse, bool? HandoffPassed,
    ArmCost Cost, double ValidationMse, double TestMse);

internal sealed record SixArms<T>(T Continue, T FixedQuadratic, T FixedExpand, T SingleBranchS, T MatchedCostS, T Increment)
{
    internal SixArms<TOut> Map<TOut>(Func<T, TOut> map) => new(map(Continue), map(FixedQuadratic), map(FixedExpand),
        map(SingleBranchS), map(MatchedCostS), map(Increment));
}

internal sealed record SeedResult(int Seed, int WarmupUpdates, ProbeScores Scores, SixArms<Outcome> Arms)
{
    public double T => Arms.FixedExpand.TestMse - Arms.FixedQuadratic.TestMse;
    public double V => Arms.FixedExpand.ValidationMse - Arms.FixedQuadratic.ValidationMse;
}

internal sealed record RankSummary(double? SpearmanT, double? SpearmanV);

internal sealed record RankResults(int RankableCount, int[] ExcludedSeeds, RankSummary I, RankSummary S, RankSummary A, RankSummary IMinusS)
{
    internal static RankResults Measure(SeedResult[] rows)
    {
        var valid = rows.Where(row => row.Scores.S.HasValue).ToArray();
        var excluded = rows.Where(row => !row.Scores.S.HasValue).Select(row => row.Seed).ToArray();
        var t = valid.Select(row => row.T).ToArray();
        var v = valid.Select(row => row.V).ToArray();
        var increment = MeasureSignal(score => score.I);
        var total = MeasureSignal(score => score.S);
        var upstream = MeasureSignal(score => score.A);
        return new(valid.Length, excluded, increment, total, upstream,
            new(increment.SpearmanT - total.SpearmanT, increment.SpearmanV - total.SpearmanV));

        RankSummary MeasureSignal(Func<ProbeScores, double?> select)
        {
            var scores = valid.Select(row => select(row.Scores).GetValueOrDefault()).ToArray();
            return new(Ranking.Spearman(scores, t), Ranking.Spearman(scores, v));
        }
    }
}

internal sealed record Comparison(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison IncrementMinus(SeedResult[] rows, Func<SixArms<Outcome>, Outcome> other)
    {
        var values = rows.Select(r => r.Arms.Increment.TestMse - other(r.Arms).TestMse).Order().ToArray();
        int mid = values.Length / 2;
        double median = values.Length % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
        return new(values.Length, values.Average(), median, values.Count(v => v < 0), values.Count(v => v == 0), values.Count(v => v > 0));
    }
}

internal sealed record ArmSummary(double MeanValidationMse, double MeanTestMse, int SelectedContinue, int SelectedQuadratic,
    int SelectedExpand, int HandoffPassed, int Fallbacks)
{
    internal static ArmSummary Measure(SeedResult[] rows, Func<SixArms<Outcome>, Outcome> arm)
    {
        var outcomes = rows.Select(row => arm(row.Arms)).ToArray();
        return new(outcomes.Average(o => o.ValidationMse), outcomes.Average(o => o.TestMse),
            outcomes.Count(o => o.Selected == ActionChoice.Continue), outcomes.Count(o => o.Selected == ActionChoice.Quadratic),
            outcomes.Count(o => o.Selected == ActionChoice.Expand), outcomes.Count(o => o.HandoffPassed == true),
            outcomes.Count(o => o.HandoffPassed == false));
    }
}

internal sealed record IncrementComparisons(Comparison VersusMatchedCostS, Comparison VersusSingleBranchS,
    Comparison VersusFixedQuadratic, Comparison VersusFixedExpand, Comparison VersusContinue);

internal sealed record CheckpointReport(int WarmupUpdates, RankResults Ranking, SixArms<ArmSummary> Arms,
    IncrementComparisons PairedTest, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] rows) => new(warmup, RankResults.Measure(rows),
        new(ArmSummary.Measure(rows, a => a.Continue), ArmSummary.Measure(rows, a => a.FixedQuadratic),
            ArmSummary.Measure(rows, a => a.FixedExpand), ArmSummary.Measure(rows, a => a.SingleBranchS),
            ArmSummary.Measure(rows, a => a.MatchedCostS), ArmSummary.Measure(rows, a => a.Increment)),
        new(Comparison.IncrementMinus(rows, a => a.MatchedCostS), Comparison.IncrementMinus(rows, a => a.SingleBranchS),
            Comparison.IncrementMinus(rows, a => a.FixedQuadratic), Comparison.IncrementMinus(rows, a => a.FixedExpand),
            Comparison.IncrementMinus(rows, a => a.Continue)), rows);
}

internal sealed record DataStream(int Domain, int Samples);
internal sealed class Configuration
{
    public string FixedPoint => Experiment.FixedPoint;
    public string Target => "0.25 + 0.65*x0 - 0.35*x1 + 1.1*x0*x1 + 0.45*(x0*x0 - x1*x1)";
    public IReadOnlyList<int> Seeds => Experiment.Seeds;
    public int[] WarmupUpdates => [Experiment.EarlyCheckpoint, Experiment.LateCheckpoint];
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public long ActionBudget => Experiment.Budget;
    public double BaselineMseFloor => Probe.EnergyFloor;
    public double RequiredMseRatio => Probe.RequiredMseRatio;
    public double RequiredIncrement => Probe.RequiredIncrement;
    public int ProbeUpdates => Probe.ShortUpdates;
    public int LocalUpdates => Experiment.LocalUpdates;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public DataStream Train => new(Experiment.TrainDomain, Experiment.TrainSize);
    public DataStream Calibration => new(Experiment.CalibrationDomain, Experiment.CalibrationSize);
    public DataStream Decision => new(Experiment.DecisionDomain, Experiment.DecisionSize);
    public DataStream Validation => new(Experiment.ValidationDomain, Experiment.ValidationSize);
    public DataStream Test => new(Experiment.TestDomain, Experiment.TestSize);
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int ReplacementInitializationDomain => Experiment.ReplacementInitializationDomain;
    public int WarmupBatchDomain => Experiment.WarmupDomain;
    public int TaskBatchDomain => Experiment.TaskDomain;
    public int LocalBatchDomain => Experiment.LocalDomain;
    public int ProbeBatchDomain => Experiment.ProbeBatchDomain;
    public string UpstreamOnlyMask => "A/B/C/D parameters only; E base parameters and c frozen";
    public string JointMask => "A/B/C/D parameters and c; E base parameters frozen";
    public ProbeCost SingleBranchProbeCost => Experiment.SingleBranchCost;
    public ProbeCost TwoBranchProbeCost => Experiment.TwoBranchCost;
    public string Scores => "B = root MSE, U = upstream-only MSE, J = joint MSE; S = (B-J)/B, A = (B-U)/B, I = (U-J)/B; null when B <= baselineMseFloor";
    public string Advantages => "T = fixedExpand.testMse - fixedQuadratic.testMse; V uses validation MSE; both include fallbacks";
    public string PairDirection => "increment test MSE minus comparison arm test MSE; negative is a win";
    public string Limitation => "Neither S nor I directly estimates the benefit of expansion.";
}

internal sealed record ExperimentReport(Configuration Configuration, CheckpointReport[] Checkpoints);
