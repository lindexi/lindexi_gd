using System.Text.Json.Serialization;

namespace MathGraph.FixedEDeepControl;

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record TrainingCost(long Limit, int Parameters, int TaskUpdates, long TaskUpdateCost, long TaskCost, long UpfrontCost)
{
    public long ActualCost => UpfrontCost + TaskCost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(TrainingCost Cost, double ValidationMse, double TestMse);
internal sealed record AttemptResult(double[] CalibrationRmse, bool Passed, string Deployment, HandoffCost Handoff, Outcome Outcome);
internal sealed record SeedResult(int Seed, Outcome Continue, AttemptResult FivePoint, AttemptResult DeepSix)
{
    public double FivePointMinusDeepSix => FivePoint.Outcome.TestMse - DeepSix.Outcome.TestMse;
    public double FivePointMinusContinue => FivePoint.Outcome.TestMse - Continue.TestMse;
    public double DeepSixMinusContinue => DeepSix.Outcome.TestMse - Continue.TestMse;
}

internal sealed record SharedReference(int Seed, double FivePointCalibrationRmse, bool FivePointPassed,
    double FivePointValidationMse, double FivePointTestMse, long FivePointHandoffCost, long FivePointTaskCost, long FivePointActualCost,
    double ContinueValidationMse, double ContinueTestMse, long ContinueActualCost)
{
    internal static SharedReference From(SeedResult row) => new(row.Seed, row.FivePoint.CalibrationRmse.Single(), row.FivePoint.Passed,
        row.FivePoint.Outcome.ValidationMse, row.FivePoint.Outcome.TestMse, row.FivePoint.Handoff.Total,
        row.FivePoint.Outcome.Cost.TaskCost, row.FivePoint.Outcome.Cost.ActualCost,
        row.Continue.ValidationMse, row.Continue.TestMse, row.Continue.Cost.ActualCost);
}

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

internal sealed record ArmMeans(double Continue, double FivePoint, double DeepSix);
internal sealed record HandoffPairs(int BothPass, int BothFallback, int OnlyFivePoint, int OnlyDeepSix);
internal sealed record CostProfile(string Arm, string Deployment, int Seeds, TrainingCost Cost);
internal sealed record Summary(ArmMeans MeanTestMse, ArmMeans MeanValidationMse, Comparison FivePointVsDeepSix,
    Comparison FivePointVsContinue, Comparison DeepSixVsContinue, HandoffPairs HandoffPairs, CostProfile[] CostProfiles)
{
    internal static Summary Create(SeedResult[] rows) => new(
        Measure(rows, outcome => outcome.TestMse), Measure(rows, outcome => outcome.ValidationMse),
        Comparison.Measure(rows.Select(row => row.FivePointMinusDeepSix)),
        Comparison.Measure(rows.Select(row => row.FivePointMinusContinue)),
        Comparison.Measure(rows.Select(row => row.DeepSixMinusContinue)),
        new(rows.Count(row => row.FivePoint.Passed && row.DeepSix.Passed),
            rows.Count(row => !row.FivePoint.Passed && !row.DeepSix.Passed),
            rows.Count(row => row.FivePoint.Passed && !row.DeepSix.Passed),
            rows.Count(row => !row.FivePoint.Passed && row.DeepSix.Passed)),
        rows.SelectMany(row => new (string Arm, string Deployment, TrainingCost Cost)[]
            { ("continue", "root", row.Continue.Cost), ("fivePoint", row.FivePoint.Deployment, row.FivePoint.Outcome.Cost),
              ("deepSix", row.DeepSix.Deployment, row.DeepSix.Outcome.Cost) })
            .GroupBy(x => x).OrderBy(g => g.Key.Arm, StringComparer.Ordinal).ThenBy(g => g.Key.Deployment, StringComparer.Ordinal)
            .Select(g => new CostProfile(g.Key.Arm, g.Key.Deployment, g.Count(), g.Key.Cost)).ToArray());

    private static ArmMeans Measure(SeedResult[] rows, Func<Outcome, double> metric) => new(rows.Average(row => metric(row.Continue)),
        rows.Average(row => metric(row.FivePoint.Outcome)), rows.Average(row => metric(row.DeepSix.Outcome)));
}

internal sealed record Configuration
{
    public string Task => "ridge";
    public string Direction => "forward";
    public string Point => Experiment.FixedPoint;
    public string PrimaryMetric => "fivePointMinusDeepSix";
    public IReadOnlyList<int> Seeds => Experiment.Seeds;
    public int TrainSize => Experiment.TrainSize;
    public int CalibrationSize => Experiment.CalibrationSize;
    public int ValidationSize => Experiment.ValidationSize;
    public int TestSize => Experiment.TestSize;
    public int TrainDomain => Experiment.TrainDomain;
    public int CalibrationDomain => Experiment.CalibrationDomain;
    public int ValidationDomain => Experiment.ValidationDomain;
    public int TestDomain => Experiment.TestDomain;
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int ReplacementInitializationDomain => Experiment.ExpansionDomain(Experiment.FixedPoint);
    public int WarmupDomain => Experiment.WarmupDomain;
    public int TaskDomain => Experiment.TaskDomain;
    public int LocalDomain => Experiment.LocalDomain;
    public int WarmupUpdates => Experiment.Warmup;
    public int LocalUpdates => Experiment.LocalUpdates;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public long Budget => Experiment.Budget;
    public int RootParameters => Experiment.RootParameters;
    public int ReplacementParameters => Experiment.ReplacementParameters;
    public int LocalParameters => Experiment.LocalParameters;
}

internal sealed record DeepReport(Configuration Configuration, Summary Summary, SeedResult[] Seeds, SharedReference[] SharedReference)
{
    internal static DeepReport Create(SeedResult[] rows) =>
        new(new(), Summary.Create(rows), rows, rows.Select(global::MathGraph.FixedEDeepControl.SharedReference.From).ToArray());
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(DeepReport))]
internal sealed partial class DeepJsonContext : JsonSerializerContext;
