namespace MathGraph.InteractionUpstreamProbe;

internal enum ActionChoice { Continue, Quadratic, Expand }
internal enum Deployment { Root, QuadraticE, ExpandedE }

internal sealed record StepCost(int Parameters, int Updates, long UnitCost)
{
    public long Total => Updates * UnitCost;
}

internal sealed record ProbeCost(long FitForward = 0, long DecisionForward = 0, long Arithmetic = 0, StepCost? Training = null)
{
    public long Total => FitForward + DecisionForward + Arithmetic + (Training?.Total ?? 0);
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
internal sealed record SeedResult(int Seed, int WarmupUpdates, Signal Closed, Signal COnly, Signal Joint,
    Outcome Continue, Outcome FixedQuadratic, Outcome FixedExpand, Outcome PaidClosed, Outcome PaidCOnly, Outcome PaidJoint)
{
    public double T => FixedExpand.TestMse - FixedQuadratic.TestMse;
    public double V => FixedExpand.ValidationMse - FixedQuadratic.ValidationMse;
}

internal sealed record RankSummary(int RankableCount, int[] ExcludedSeeds, double? SpearmanST, double? SpearmanSV)
{
    internal static RankSummary Measure(SeedResult[] rows, Func<SeedResult, Signal> signal)
    {
        var all = rows.Select(row => (Row: row, Score: signal(row).S)).ToArray();
        var valid = all.Where(pair => pair.Score.HasValue).ToArray();
        var scores = valid.Select(pair => pair.Score.GetValueOrDefault()).ToArray();
        return new(valid.Length, all.Where(pair => !pair.Score.HasValue).Select(pair => pair.Row.Seed).ToArray(),
            Ranking.Spearman(scores, valid.Select(pair => pair.Row.T).ToArray()),
            Ranking.Spearman(scores, valid.Select(pair => pair.Row.V).ToArray()));
    }
}

internal sealed record Comparison(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison JointMinus(SeedResult[] rows, Func<SeedResult, Outcome> other)
    {
        var values = rows.Select(r => r.PaidJoint.TestMse - other(r).TestMse).Order().ToArray();
        int mid = values.Length / 2;
        double median = values.Length % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
        return new(values.Length, values.Average(), median, values.Count(v => v < 0), values.Count(v => v == 0), values.Count(v => v > 0));
    }
}

internal sealed record ArmSummary(double MeanTestMse, int SelectedContinue, int SelectedQuadratic, int SelectedExpand, int HandoffPassed, int Fallbacks)
{
    internal static ArmSummary Measure(SeedResult[] rows, Func<SeedResult, Outcome> arm)
    {
        var outcomes = rows.Select(arm).ToArray();
        return new(outcomes.Average(o => o.TestMse), outcomes.Count(o => o.Selected == ActionChoice.Continue),
            outcomes.Count(o => o.Selected == ActionChoice.Quadratic), outcomes.Count(o => o.Selected == ActionChoice.Expand),
            outcomes.Count(o => o.HandoffPassed == true), outcomes.Count(o => o.HandoffPassed == false));
    }
}

internal sealed record Arms(ArmSummary Continue, ArmSummary FixedQuadratic, ArmSummary FixedExpand, ArmSummary PaidClosed,
    ArmSummary PaidCOnly, ArmSummary PaidJoint);
internal sealed record RankResults(RankSummary Closed, RankSummary COnly, RankSummary Joint,
    double? JointMinusCOnlySpearmanST, double? JointMinusCOnlySpearmanSV);
internal sealed record JointComparisons(Comparison MinusCOnly, Comparison MinusFixedQuadratic, Comparison MinusFixedExpand, Comparison MinusContinue);

internal sealed record CheckpointReport(int WarmupUpdates, RankResults Ranking, Arms Arms, JointComparisons PairedTest, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] rows)
    {
        var closed = RankSummary.Measure(rows, r => r.Closed);
        var cOnly = RankSummary.Measure(rows, r => r.COnly);
        var joint = RankSummary.Measure(rows, r => r.Joint);
        return new(warmup, new(closed, cOnly, joint, joint.SpearmanST - cOnly.SpearmanST, joint.SpearmanSV - cOnly.SpearmanSV),
            new(ArmSummary.Measure(rows, r => r.Continue), ArmSummary.Measure(rows, r => r.FixedQuadratic),
                ArmSummary.Measure(rows, r => r.FixedExpand), ArmSummary.Measure(rows, r => r.PaidClosed),
                ArmSummary.Measure(rows, r => r.PaidCOnly), ArmSummary.Measure(rows, r => r.PaidJoint)),
            new(Comparison.JointMinus(rows, r => r.PaidCOnly), Comparison.JointMinus(rows, r => r.FixedQuadratic),
                Comparison.JointMinus(rows, r => r.FixedExpand), Comparison.JointMinus(rows, r => r.Continue)), rows);
    }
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
    public int ClosedFitSamples => Probe.ClosedFitSamples;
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
    public string COnlyMask => "c only";
    public string JointMask => "A/B/C/D parameters and c; E base parameters frozen";
    public ProbeCost ClosedProbeCost => Experiment.ClosedCost;
    public ProbeCost ShortProbeCost => Experiment.ShortCost;
    public string Score => "S = (B-F)/B; null when B <= baselineMseFloor";
    public string Advantages => "T = fixedExpand.testMse - fixedQuadratic.testMse; V uses validation MSE; both include fallbacks";
    public string PairDirection => "paidJoint test MSE minus comparison arm test MSE; negative is a win";
    public string Limitation => "Joint probe gains include generic upstream continuation and are not necessarily caused by the product term.";
}

internal sealed record ExperimentReport(Configuration Configuration, CheckpointReport[] Checkpoints);
