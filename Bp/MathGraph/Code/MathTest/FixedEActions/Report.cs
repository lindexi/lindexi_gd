using System.Text.Json.Serialization;

namespace MathGraph.FixedEActions;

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

internal sealed record SeedResult(int Seed, double[] CalibrationRmse, bool Passed, string Deployment, HandoffCost Handoff,
    Outcome Continue, Outcome Quadratic, Outcome Expand)
{
    public double ExpandMinusQuadratic => Expand.TestMse - Quadratic.TestMse;
    public double ExpandMinusContinue => Expand.TestMse - Continue.TestMse;
    public double QuadraticMinusContinue => Quadratic.TestMse - Continue.TestMse;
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

internal sealed record ArmMeans(double Continue, double Quadratic, double Expand);
internal sealed record HandoffSummary(int Attempts, int Passed, int Fallbacks)
{
    public double PassRate => (double)Passed / Attempts;
}

internal sealed record CostProfile(string Arm, string Deployment, int Seeds, TrainingCost Cost);

internal sealed record Summary(ArmMeans MeanTestMse, ArmMeans MeanValidationMse, Comparison ExpandVsQuadratic,
    Comparison ExpandVsContinue, Comparison QuadraticVsContinue, HandoffSummary Handoff, CostProfile[] CostProfiles)
{
    internal static Summary Create(SeedResult[] rows)
    {
        int passed = rows.Count(row => row.Passed);
        return new(
            Measure(outcome => outcome.TestMse), Measure(outcome => outcome.ValidationMse),
            Comparison.Measure(rows.Select(row => row.ExpandMinusQuadratic)),
            Comparison.Measure(rows.Select(row => row.ExpandMinusContinue)),
            Comparison.Measure(rows.Select(row => row.QuadraticMinusContinue)),
            new(rows.Length, passed, rows.Length - passed),
            rows.SelectMany(row => new (string Arm, string Deployment, TrainingCost Cost)[]
                { ("continue", "root", row.Continue.Cost), ("quadratic", "quadraticE", row.Quadratic.Cost),
                  ("expand", row.Deployment, row.Expand.Cost) })
                .GroupBy(x => x).OrderBy(g => g.Key.Arm, StringComparer.Ordinal).ThenBy(g => g.Key.Deployment, StringComparer.Ordinal)
                .Select(g => new CostProfile(g.Key.Arm, g.Key.Deployment, g.Count(), g.Key.Cost)).ToArray());

        ArmMeans Measure(Func<Outcome, double> metric) => new(rows.Average(row => metric(row.Continue)),
            rows.Average(row => metric(row.Quadratic)), rows.Average(row => metric(row.Expand)));
    }
}

internal sealed record Configuration
{
    public string Task => "ridge";
    public string Direction => "forward";
    public string Point => Experiment.FixedPoint;
    public string PrimaryMetric => "expandMinusQuadratic";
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
    public int ExpansionInitializationDomain => Experiment.ExpansionDomain(Experiment.FixedPoint);
    public int WarmupDomain => Experiment.WarmupDomain;
    public int LocalDomain => Experiment.LocalDomain;
    public int TaskDomain => Experiment.TaskDomain;
    public int WarmupUpdates => Experiment.Warmup;
    public int LocalUpdates => Experiment.LocalUpdates;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public double PortThreshold => Experiment.PortThreshold;
    public long BudgetPerArm => Experiment.Budget;
}

internal sealed record ActionsReport(Configuration Configuration, Summary Summary, SeedResult[] Seeds)
{
    internal static ActionsReport Create(SeedResult[] rows) => new(new(), Summary.Create(rows), rows);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ActionsReport))]
internal sealed partial class ActionsJsonContext : JsonSerializerContext;
