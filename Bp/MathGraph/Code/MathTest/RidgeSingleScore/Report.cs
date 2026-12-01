using System.Text.Json.Serialization;

namespace MathGraph.RidgeSingleScore;

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record TrainingCost(long Limit, int Parameters, long ScoreCost, long HandoffCost, int TaskUpdates, long TaskUpdateCost)
{
    public long TaskCost => TaskUpdates * TaskUpdateCost;
    public long ActualCost => ScoreCost + HandoffCost + TaskCost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record ArmResult(string? Proposal, double[]? CalibrationPortRmse, bool? PassedGate, bool PaidFallback,
    string Deployment, HandoffCost? Handoff, TrainingCost Cost, double ValidationMse, double TestMse);
internal sealed record CheckpointResult(int WarmupUpdates, LeafScores Scores, double CheckpointValidationMse, double CheckpointTestMse,
    ArmResult PaidScore, ArmResult FixedE, ArmResult Random, ArmResult Continue, ArmResult FreeSamePointDiagnostic);
internal sealed record SeedResult(int Seed, CheckpointResult Early, CheckpointResult Late);

internal sealed record Comparison(int Pairs, double MeanCandidate, double MeanReference, double MeanDifference,
    double MedianDifference, int Win, int Tie, int Loss)
{
    internal static Comparison Measure(CheckpointResult[] rows, Func<CheckpointResult, ArmResult> reference)
    {
        double[] candidateValues = rows.Select(row => row.PaidScore.TestMse).ToArray();
        double[] referenceValues = rows.Select(row => reference(row).TestMse).ToArray();
        double[] differences = candidateValues.Zip(referenceValues, (candidate, control) => candidate - control).Order().ToArray();
        int mid = differences.Length / 2;
        double median = differences.Length % 2 == 0 ? (differences[mid - 1] + differences[mid]) / 2 : differences[mid];
        return new(rows.Length, candidateValues.Average(), referenceValues.Average(), differences.Average(), median,
            differences.Count(value => value < 0), differences.Count(value => value == 0), differences.Count(value => value > 0));
    }
}

internal sealed record ArmCounts(int C, int D, int E, int GatePassed, int PaidFallback)
{
    internal static ArmCounts Count(CheckpointResult[] rows, Func<CheckpointResult, ArmResult> select)
    {
        var arms = rows.Select(select).ToArray();
        return new(arms.Count(a => a.Proposal == "C"), arms.Count(a => a.Proposal == "D"), arms.Count(a => a.Proposal == "E"),
            arms.Count(a => a.PassedGate == true), arms.Count(a => a.PaidFallback));
    }
}

internal sealed record CheckpointSummary(int WarmupUpdates, ArmCounts PaidScore, ArmCounts FixedE, ArmCounts Random,
    ArmCounts FreeSamePointDiagnostic, Comparison PrimaryVsFixedE, Comparison PrimaryVsRandom, Comparison SecondaryVsContinue,
    Comparison SecondaryVsFreeSamePointDiagnostic)
{
    internal static CheckpointSummary Create(int updates, CheckpointResult[] rows) => new(updates,
        ArmCounts.Count(rows, row => row.PaidScore), ArmCounts.Count(rows, row => row.FixedE), ArmCounts.Count(rows, row => row.Random),
        ArmCounts.Count(rows, row => row.FreeSamePointDiagnostic), Comparison.Measure(rows, row => row.FixedE),
        Comparison.Measure(rows, row => row.Random), Comparison.Measure(rows, row => row.Continue),
        Comparison.Measure(rows, row => row.FreeSamePointDiagnostic));
}

internal sealed record Configuration
{
    public string Task => "ridge";
    public string Direction => "forward";
    public string Template => "fivePoint";
    public string Metric => "testMse (paid score minus reference; lower is better)";
    public string Diagnostic => "Free same-point is not a deployable baseline.";
    public string CostUnit => "predefined proxy; excludes shared warmup and holdout evaluation";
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
    public int RandomProposalDomain => Experiment.RandomProposalDomain;
    public int[] WarmupUpdates => [Experiment.EarlyCheckpoint, Experiment.LateCheckpoint];
    public int LocalUpdates => Experiment.LocalUpdates;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public long Budget => Experiment.Budget;
    public int RootParameters => Experiment.RootParameters;
    public int ReplacementParameters => Experiment.ReplacementParameters;
    public int LocalParameters => Experiment.LocalParameters;
    public int ScoreFirstTrainingSamples => SingleScore.Count;
    public double ScoreMinimumEnergy => SingleScore.MinimumEnergy;
    public long ScoreCost => SingleScore.Cost;
    public IReadOnlyList<string> ScoreTieOrder => SingleScore.Points;
}

internal sealed record ScoreReport(Configuration Configuration, CheckpointSummary[] Checkpoints, SeedResult[] Seeds)
{
    internal static ScoreReport Create(SeedResult[] rows) => new(new(),
        [CheckpointSummary.Create(Experiment.EarlyCheckpoint, rows.Select(row => row.Early).ToArray()),
         CheckpointSummary.Create(Experiment.LateCheckpoint, rows.Select(row => row.Late).ToArray())], rows);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ScoreReport))]
internal sealed partial class ScoreJsonContext : JsonSerializerContext;
