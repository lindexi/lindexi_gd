using System.Text.Json.Serialization;

namespace MathGraph.WideSixPlacement;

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
internal sealed record AttemptResult(double CalibrationRmse, bool Passed, string Deployment, HandoffCost Handoff, Outcome Outcome);
internal sealed record SeedResult(int Seed, double CheckpointValidationMse, Outcome Continue, AttemptResult C, AttemptResult E)
{
    public double CMinusE => C.Outcome.TestMse - E.Outcome.TestMse;
    public double CMinusContinue => C.Outcome.TestMse - Continue.TestMse;
    public double EMinusContinue => E.Outcome.TestMse - Continue.TestMse;
}

internal sealed record ReferenceRow(int Seed, double CheckpointValidationMse, double ContinueValidationMse, double ContinueTestMse,
    long ContinueCost, double CTestMse, double ETestMse, bool CPassed, bool EPassed)
{
    internal static ReferenceRow From(SeedResult row) => new(row.Seed, row.CheckpointValidationMse, row.Continue.ValidationMse,
        row.Continue.TestMse, row.Continue.Cost.ActualCost, row.C.Outcome.TestMse, row.E.Outcome.TestMse, row.C.Passed, row.E.Passed);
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

internal sealed record ArmMeans(double Continue, double C, double E);
internal sealed record HandoffPairs(int BothPass, int OnlyC, int OnlyE, int BothFallback);
internal sealed record CostProfile(string Arm, string Deployment, int Seeds, TrainingCost Cost);
internal sealed record Summary(ArmMeans MeanTestMse, ArmMeans MeanValidationMse, Comparison CMinusE,
    Comparison CMinusContinue, Comparison EMinusContinue, HandoffPairs HandoffPairs, CostProfile[] CostProfiles)
{
    internal static Summary Create(SeedResult[] rows) => new(
        Measure(rows, outcome => outcome.TestMse), Measure(rows, outcome => outcome.ValidationMse),
        Comparison.Measure(rows.Select(row => row.CMinusE)),
        Comparison.Measure(rows.Select(row => row.CMinusContinue)),
        Comparison.Measure(rows.Select(row => row.EMinusContinue)),
        new(rows.Count(row => row.C.Passed && row.E.Passed), rows.Count(row => row.C.Passed && !row.E.Passed),
            rows.Count(row => !row.C.Passed && row.E.Passed), rows.Count(row => !row.C.Passed && !row.E.Passed)),
        rows.SelectMany(row => new (string Arm, string Deployment, TrainingCost Cost)[]
        {
            ("continue", "root", row.Continue.Cost), ("c", row.C.Deployment, row.C.Outcome.Cost),
            ("e", row.E.Deployment, row.E.Outcome.Cost)
        }).GroupBy(profile => profile)
          .Select(group => new CostProfile(group.Key.Arm, group.Key.Deployment, group.Count(), group.Key.Cost)).ToArray());

    private static ArmMeans Measure(SeedResult[] rows, Func<Outcome, double> selector) => new(
        rows.Average(row => selector(row.Continue)), rows.Average(row => selector(row.C.Outcome)),
        rows.Average(row => selector(row.E.Outcome)));
}

internal sealed class Configuration
{
    public string Task => "ridge";
    public string Direction => "forward";
    public string Template => "wideSix";
    public string[] Points { get; } = ["C", "E"];
    public string PrimaryMetric => "cMinusE";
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
    public int ReplacementInitializationDomain => Experiment.ReplacementInitializationDomain;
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

internal sealed record PlacementReport(Configuration Configuration, Summary Summary, SeedResult[] Seeds, ReferenceRow[] PlacementReference)
{
    internal static PlacementReport Create(SeedResult[] rows) =>
        new(new(), Summary.Create(rows), rows, rows.Select(ReferenceRow.From).ToArray());
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(PlacementReport))]
internal sealed partial class PlacementJsonContext : JsonSerializerContext;
