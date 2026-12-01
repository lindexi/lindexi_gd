using System.Text.Json.Serialization;

namespace MathGraph.RidgeBlindAction;

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record Handoff(double[] PortRmse, bool Passed, HandoffCost Cost);

internal sealed record ArmCost(long Limit, long ProbeCost, long HandoffCost, int Parameters, int TaskUpdates, long UnitCost)
{
    public int TaskStartUpdate => 0;
    public long TaskTrainingCost => TaskUpdates * UnitCost;
    public long ActualCost => ProbeCost + HandoffCost + TaskTrainingCost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(string Deployment, Handoff? Handoff, ArmCost Cost, double ValidationMse, double TestMse);

internal sealed record SeedResult(int Seed, double B, double BaselineMse, double FittedMse, string Selection,
    Outcome PaidRule, Outcome FixedQuadratic, Outcome FixedExpand, Outcome Continue);

internal sealed record Comparison(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison Measure(IEnumerable<double> differences)
    {
        double[] values = differences.Order().ToArray();
        int mid = values.Length / 2;
        double median = values.Length % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
        return new(values.Length, values.Average(), median, values.Count(value => value < 0),
            values.Count(value => value == 0), values.Count(value => value > 0));
    }
}

internal sealed record Arms(double PaidRule, double FixedQuadratic, double FixedExpand, double Continue);
internal sealed record PairedComparisons(Comparison PaidMinusQuadratic, Comparison PaidMinusExpand, Comparison PaidMinusContinue);
internal sealed record MetricSummary(Arms MeanMse, PairedComparisons Paired);
internal sealed record SelectionCounts(int Quadratic, int Expand, int PaidRuleHandoffPassed, int PaidRulePaidFallbacks,
    int FixedExpandHandoffPassed, int FixedExpandPaidFallbacks);

internal sealed record CheckpointReport(int WarmupUpdates, SelectionCounts Selections, MetricSummary Test,
    Arms Worst4TestMseMean, MetricSummary DiagnosticValidation, SeedResult[] Seeds)
{
    internal const int WorstCount = 4;

    internal static CheckpointReport Create(int warmup, SeedResult[] rows)
    {
        var selections = new SelectionCounts(rows.Count(r => r.Selection == "quadratic"), rows.Count(r => r.Selection == "expand"),
            rows.Count(r => r.PaidRule.Handoff?.Passed == true), rows.Count(r => r.PaidRule.Handoff?.Passed == false),
            rows.Count(r => r.FixedExpand.Handoff?.Passed == true), rows.Count(r => r.FixedExpand.Handoff?.Passed == false));
        return new(warmup, selections, Measure(o => o.TestMse), Aggregate(o => o.TestMse, WorstMean),
            Measure(o => o.ValidationMse), rows);

        MetricSummary Measure(Func<Outcome, double> mse) => new(Aggregate(mse, v => v.Average()), new(
            Comparison.Measure(rows.Select(r => mse(r.PaidRule) - mse(r.FixedQuadratic))),
            Comparison.Measure(rows.Select(r => mse(r.PaidRule) - mse(r.FixedExpand))),
            Comparison.Measure(rows.Select(r => mse(r.PaidRule) - mse(r.Continue)))));

        Arms Aggregate(Func<Outcome, double> mse, Func<IEnumerable<double>, double> reduce) => new(
            reduce(rows.Select(r => mse(r.PaidRule))), reduce(rows.Select(r => mse(r.FixedQuadratic))),
            reduce(rows.Select(r => mse(r.FixedExpand))), reduce(rows.Select(r => mse(r.Continue))));

        static double WorstMean(IEnumerable<double> mse) => mse.OrderDescending().Take(WorstCount).Average();
    }
}

internal sealed record DataStream(int Domain, int Samples);

internal sealed record Configuration
{
    public string Task => "ridge";
    public string FixedPoint => Experiment.FixedPoint;
    public string Operator => "z + a*tanh(z)";
    public string PrimaryMetric => "test MSE";
    public string Pairing => "Paid rule minus baseline within seed and checkpoint; lower is better; exact ties.";
    public string TailMetric => "Mean of the worst four test MSEs, ranked separately for each arm and checkpoint.";
    public string DecisionRule => "Fit b on the first 32 train samples; choose quadratic iff baselineMse > epsilon and fittedMse < mseRatio * baselineMse; else expand.";
    public string ProbeInput => "q = ordered local E input product; r = target minus checkpoint prediction.";
    public string CostUnit => "Proxy units: (batch size + 1) times parameter count per update; common warmup and final holdouts excluded.";
    public double Epsilon => BlindRule.Epsilon;
    public double MseRatio => BlindRule.MseRatio;
    public int ProbeFitSamples => BlindRule.SampleCount;
    public int ProbeOverheadPerSample => Experiment.ProbeOverheadPerSample;
    public long ProbeCost => Experiment.ProbeCost;
    public long BudgetPerArm => Experiment.Budget;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public int LocalUpdates => Experiment.LocalUpdates;
    public DataStream Train => new(Experiment.TrainDomain, Experiment.TrainSize);
    public DataStream Calibration => new(Experiment.CalibrationDomain, Experiment.CalibrationSize);
    public DataStream StructureDecision => new(Experiment.DecisionDomain, BlindRule.SampleCount);
    public DataStream DiagnosticValidation => new(Experiment.ValidationDomain, Experiment.ValidationSize);
    public DataStream Test => new(Experiment.TestDomain, Experiment.TestSize);
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int ReplacementInitializationDomain => Experiment.ReplacementInitializationDomain;
    public int WarmupBatchDomain => Experiment.WarmupDomain;
    public int TaskBatchDomain => Experiment.TaskDomain;
    public int LocalBatchDomain => Experiment.LocalDomain;
}

internal sealed record ActionReport(Configuration Configuration, CheckpointReport[] Checkpoints);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ActionReport))]
internal sealed partial class ActionJsonContext : JsonSerializerContext;
