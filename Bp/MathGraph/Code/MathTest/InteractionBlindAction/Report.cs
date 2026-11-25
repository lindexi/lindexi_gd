using System.Text.Json.Serialization;

namespace MathGraph.InteractionBlindAction;

internal enum Deployment { Root, QuadraticE, ExpandedE }

internal sealed record ProbeCost(int FitSamples, int DecisionSamples, int RootParameters, int ArithmeticPerSample)
{
    public long RootForwardCost => (FitSamples + DecisionSamples) * (long)RootParameters;
    public long ArithmeticCost => (FitSamples + DecisionSamples) * (long)ArithmeticPerSample;
    public long Total => RootForwardCost + ArithmeticCost;
}

internal sealed record StepCost(int Parameters, int Updates, long UnitCost)
{
    public long Total => Updates * UnitCost;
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

internal sealed record Outcome(Deployment Deployment, double? PortRmse, bool? HandoffPassed,
    ArmCost Cost, double ValidationMse, double TestMse);
internal sealed record SeedResult(int Seed, int WarmupUpdates, ProbeResult Probe,
    Outcome Rule, Outcome FixedQuadratic, Outcome AlwaysExpand, Outcome Continue);

internal sealed record Comparison(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison Measure(IEnumerable<double> differences)
    {
        var values = differences.Order().ToArray();
        int mid = values.Length / 2;
        double median = values.Length % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
        return new(values.Length, values.Average(), median, values.Count(v => v < 0), values.Count(v => v == 0), values.Count(v => v > 0));
    }
}

internal sealed record ArmMetrics(double Rule, double FixedQuadratic, double AlwaysExpand, double Continue);
internal sealed record MetricSummary(ArmMetrics MeanMse, ArmMetrics WorstFourMeanMse)
{
    internal static MetricSummary Measure(SeedResult[] rows, Func<Outcome, double> metric) => new(
        MeasureArms(rows, metric, values => values.Average()),
        MeasureArms(rows, metric, values => values.OrderDescending().Take(4).Average()));

    private static ArmMetrics MeasureArms(SeedResult[] rows, Func<Outcome, double> metric,
        Func<IEnumerable<double>, double> summarize) => new(
        summarize(rows.Select(r => metric(r.Rule))), summarize(rows.Select(r => metric(r.FixedQuadratic))),
        summarize(rows.Select(r => metric(r.AlwaysExpand))), summarize(rows.Select(r => metric(r.Continue))));
}

internal sealed record SelectionCounts(int RuleQuadratic, int RuleExpand, int RuleHandoffPassed, int RuleHandoffFailed,
    int AlwaysExpandHandoffPassed, int AlwaysExpandHandoffFailed);
internal sealed record PairedComparisons(Comparison RuleMinusFixedQuadratic, Comparison RuleMinusAlwaysExpand, Comparison RuleMinusContinue);
internal sealed record CheckpointReport(int WarmupUpdates, SelectionCounts Selections, MetricSummary Validation,
    MetricSummary Test, PairedComparisons PairedTest, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] rows) => new(warmup, new(
        rows.Count(r => r.Probe.Selection == EAction.Quadratic), rows.Count(r => r.Probe.Selection == EAction.Expand),
        rows.Count(r => r.Rule.HandoffPassed == true), rows.Count(r => r.Rule.HandoffPassed == false),
        rows.Count(r => r.AlwaysExpand.HandoffPassed == true), rows.Count(r => r.AlwaysExpand.HandoffPassed == false)),
        MetricSummary.Measure(rows, o => o.ValidationMse), MetricSummary.Measure(rows, o => o.TestMse),
        new(Comparison.Measure(rows.Select(r => r.Rule.TestMse - r.FixedQuadratic.TestMse)),
            Comparison.Measure(rows.Select(r => r.Rule.TestMse - r.AlwaysExpand.TestMse)),
            Comparison.Measure(rows.Select(r => r.Rule.TestMse - r.Continue.TestMse))), rows);
}

internal sealed record DataStream(int Domain, int Samples);
internal sealed record Configuration
{
    public string FixedPoint => Experiment.FixedPoint;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public long ActionBudget => Experiment.Budget;
    public int FitSamples => BlindRule.SamplesPerBatch;
    public double ProbeEnergyFloor => BlindRule.EnergyFloor;
    public double ProbeMseRatio => BlindRule.RequiredMseRatio;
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
}

internal sealed record ActionReport(Configuration Configuration, CheckpointReport[] Checkpoints);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ActionReport))]
internal partial class ActionJsonContext : JsonSerializerContext;
