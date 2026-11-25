using System.Text.Json.Serialization;

namespace MathGraph.InteractionSingleScore;

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record TrainingCost(long Limit, int Parameters, int TaskUpdates, long TaskUpdateCost, long SelectionCost, long HandoffCost)
{
    public long TaskCost => TaskUpdates * TaskUpdateCost;
    public long ActualCost => SelectionCost + HandoffCost + TaskCost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record ArmResult(string? Point, bool? Passed, double? CalibrationRmse, string Deployment,
    HandoffCost? Handoff, TrainingCost Cost, double ValidationMse, double TestMse);

internal sealed record SeedResult(int Seed, int CheckpointStep, LeafScores Scores, double CheckpointValidationMse,
    ArmResult Score, ArmResult FixedE, ArmResult Random, ArmResult Continue, ArmResult FreeSamePoint);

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

internal sealed record ArmValues<T>(T Score, T FixedE, T Random, T Continue, T FreeSamePoint);
internal sealed record Selections(int C, int D, int E, int NoProposal, int Passes, int Fallbacks)
{
    internal static Selections Count(ArmResult[] rows) => new(rows.Count(row => row.Point == "C"),
        rows.Count(row => row.Point == "D"), rows.Count(row => row.Point == "E"),
        rows.Count(row => row.Point is null), rows.Count(row => row.Passed is true), rows.Count(row => row.Passed is false));
}

internal sealed record PrimaryComparisons(Comparison ScoreMinusFixedE, Comparison ScoreMinusRandom);
internal sealed record SecondaryComparisons(Comparison ScoreMinusContinue, Comparison ScoreMinusFreeSamePoint);

internal sealed record CheckpointSummary(int CheckpointStep, ArmValues<double> MeanTestMse, ArmValues<Selections> Selections,
    PrimaryComparisons Primary, SecondaryComparisons Secondary)
{
    internal static CheckpointSummary Create(int step, SeedResult[] rows) => new(step,
        ByArm(rows, arms => arms.Average(arm => arm.TestMse)), ByArm(rows, InteractionSingleScore.Selections.Count),
        new(Against(rows, row => row.FixedE), Against(rows, row => row.Random)),
        new(Against(rows, row => row.Continue), Against(rows, row => row.FreeSamePoint)));

    private static Comparison Against(SeedResult[] rows, Func<SeedResult, ArmResult> baseline) =>
        Comparison.Measure(rows.Select(row => row.Score.TestMse - baseline(row).TestMse));

    private static ArmValues<T> ByArm<T>(SeedResult[] rows, Func<ArmResult[], T> measure) => new(
        measure(rows.Select(row => row.Score).ToArray()), measure(rows.Select(row => row.FixedE).ToArray()),
        measure(rows.Select(row => row.Random).ToArray()), measure(rows.Select(row => row.Continue).ToArray()),
        measure(rows.Select(row => row.FreeSamePoint).ToArray()));
}

internal sealed record Configuration
{
    public string Task => "interaction";
    public string Target => "L=0.25+0.65*x0-0.35*x1; y=L+1.1*x0*x1+0.45*(x0*x0-x1*x1)";
    public string Direction => "forward";
    public string Template => "fivePoint";
    public int[] Seeds => Experiment.Seeds.ToArray();
    public int[] Checkpoints => [Experiment.EarlyCheckpoint, Experiment.LateCheckpoint];
    public int TrainSize => Experiment.TrainSize;
    public int CalibrationSize => Experiment.CalibrationSize;
    public int ValidationSize => Experiment.ValidationSize;
    public int TestSize => Experiment.TestSize;
    public int TrainDomain => Experiment.TrainDomain;
    public int CalibrationDomain => Experiment.CalibrationDomain;
    public int ValidationDomain => Experiment.ValidationDomain;
    public int TestDomain => Experiment.TestDomain;
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int WarmupDomain => Experiment.WarmupDomain;
    public int TaskDomain => Experiment.TaskDomain;
    public int LocalDomain => Experiment.LocalDomain;
    public int ReplacementInitializationDomain => Experiment.ReplacementInitializationDomain;
    public int RandomPointDomain => Experiment.RandomPointDomain;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientNormClip => Experiment.Clip;
    public int LocalUpdates => Experiment.LocalUpdates;
    public double CalibrationRmseThreshold => Experiment.PortThreshold;
    public int RootParameters => Experiment.RootParameters;
    public int LocalParameters => Experiment.LocalParameters;
    public int ReplacementParameters => Experiment.ReplacementParameters;
    public long Budget => Experiment.Budget;
    public string CostUnit => "proxy";
    public string[] ScoreTieOrder => Scoring.Points.ToArray();
    public int ScoreTrainingPrefixSize => Scoring.SampleCount;
    public double ScoreNormFloor => Scoring.NormFloor;
    public long PaidScoreCost => Scoring.Cost;
    public string ScoreMeaning => "Checkpoint training signal only, not actual replacement gain or an added quadratic operator.";
    public string FreeSamePointMeaning => "Diagnostic only; same winner, no selection charge; not deployable.";
    public string PairedDifference => "Paid score test MSE minus baseline test MSE, including fallbacks. Negative is a score win; zero is an exact tie.";
}

internal sealed record ScoreReport(Configuration Configuration, CheckpointSummary[] Checkpoints, SeedResult[] Trials)
{
    internal static ScoreReport Create(SeedResult[] trials) => new(new(),
        trials.GroupBy(row => row.CheckpointStep).OrderBy(group => group.Key)
            .Select(group => CheckpointSummary.Create(group.Key, group.ToArray())).ToArray(), trials);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ScoreReport))]
internal sealed partial class ScoreJsonContext : JsonSerializerContext;
