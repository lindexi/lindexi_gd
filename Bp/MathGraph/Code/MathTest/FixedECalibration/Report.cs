using System.Text.Json.Serialization;

namespace MathGraph.FixedECalibration;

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
internal sealed record ViewResult(int CalibrationDomain, double[] PortRmse, bool Passed, string Deployment, Outcome Outcome);
internal sealed record SeedResult(int Seed, ViewResult Domain4, ViewResult Domain31, HandoffCost HandoffPerView,
    Outcome ChangeFamily, Outcome ContinueRoot, bool? SameDecisionBitwiseEqual)
{
    public string DecisionGroup => (Domain4.Passed, Domain31.Passed) switch
    {
        (true, true) => "both-pass",
        (false, false) => "both-fail",
        (true, false) => "4-only",
        _ => "31-only"
    };

    public double Domain4MinusChangeFamily => Domain4.Outcome.TestMse - ChangeFamily.TestMse;
    public double Domain31MinusChangeFamily => Domain31.Outcome.TestMse - ChangeFamily.TestMse;
    public double Domain31MinusDomain4 => Domain31.Outcome.TestMse - Domain4.Outcome.TestMse;
}

internal sealed record Comparison(double MeanCandidateTestMse, double MeanReferenceTestMse,
    double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison Measure(SeedResult[] rows, Func<SeedResult, double> candidate, Func<SeedResult, double> reference)
    {
        var deltas = rows.Select(row => candidate(row) - reference(row)).Order().ToArray();
        int mid = deltas.Length / 2;
        return new(rows.Average(candidate), rows.Average(reference), deltas.Average(),
            deltas.Length % 2 == 0 ? (deltas[mid - 1] + deltas[mid]) / 2 : deltas[mid],
            deltas.Count(d => d < 0), deltas.Count(d => d == 0), deltas.Count(d => d > 0));
    }
}

internal sealed record GateCounts(int BothPass, int BothFail, int Domain4Only, int Domain31Only)
{
    public int Flips => Domain4Only + Domain31Only;
    public int Domain4Pass => BothPass + Domain4Only;
    public int Domain31Pass => BothPass + Domain31Only;
}

internal sealed record Summary(GateCounts Gates, int SameDecisionBitwiseEqualCount, int SameDirectionVsChangeFamily,
    Comparison Domain4VsChangeFamily, Comparison Domain31VsChangeFamily, Comparison Domain31VsDomain4,
    Comparison ChangeFamilyVsContinueRoot);

internal sealed record Protocol(int[] Seeds)
{
    public string Task => "ridge";
    public string Point => "E";
    public string BaseOperator => "z + a*tanh(z)";
    public string ChangeFamilyOperator => "z + a*tanh(z) + c*x0*x1; x0/x1 are ordered local inputs of E; c starts at zero";
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int ExpansionInitializationDomain => Experiment.ExpansionInitializationDomain;
    public int TrainDomain => Experiment.TrainDomain;
    public int TrainSize => Experiment.TrainSize;
    public int ValidationDomain => Experiment.ValidationDomain;
    public int ValidationSize => Experiment.ValidationSize;
    public int TestDomain => Experiment.TestDomain;
    public int TestSize => Experiment.TestSize;
    public int[] CalibrationDomains => [Experiment.HistoricalCalibrationDomain, Experiment.NewCalibrationDomain];
    public int CalibrationSizePerView => Experiment.CalibrationSize;
    public double PortRmseThresholdInclusive => Experiment.PortThreshold;
    public int WarmupDomain => Experiment.WarmupDomain;
    public int WarmupSteps => Experiment.Warmup;
    public int LocalBatchDomain => Experiment.LocalDomain;
    public int LocalUpdates => Experiment.LocalUpdates;
    public int TaskBatchDomain => Experiment.TaskDomain;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientNormClip => Experiment.Clip;
    public long PostWarmupBudgetPerStrategy => Experiment.Budget;
    public string UpdateCost => "(batchSize + 1) * parameterCount";
    public string DecisionRule => "All ordered original-leaf output RMSEs must be at or below the threshold; otherwise pay handoff and continue from the warm checkpoint.";
    public string Evaluation => "All decisions frozen before holdouts; no selection between calibration views; deltas are candidate minus reference.";
    public string Scope => "Paired descriptive results for these seeds and domains only; no general independence claim.";
}

internal sealed record CalibrationReport(Protocol Protocol, SeedResult[] Seeds, Summary Summary)
{
    internal static CalibrationReport Create(SeedResult[] seeds) => new(new(seeds.Select(row => row.Seed).ToArray()), seeds,
        new(new(seeds.Count(row => row.DecisionGroup == "both-pass"), seeds.Count(row => row.DecisionGroup == "both-fail"),
                seeds.Count(row => row.DecisionGroup == "4-only"), seeds.Count(row => row.DecisionGroup == "31-only")),
            seeds.Count(row => row.SameDecisionBitwiseEqual == true),
            seeds.Count(row => Math.Sign(row.Domain4MinusChangeFamily) == Math.Sign(row.Domain31MinusChangeFamily)),
            Comparison.Measure(seeds, row => row.Domain4.Outcome.TestMse, row => row.ChangeFamily.TestMse),
            Comparison.Measure(seeds, row => row.Domain31.Outcome.TestMse, row => row.ChangeFamily.TestMse),
            Comparison.Measure(seeds, row => row.Domain31.Outcome.TestMse, row => row.Domain4.Outcome.TestMse),
            Comparison.Measure(seeds, row => row.ChangeFamily.TestMse, row => row.ContinueRoot.TestMse)));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(CalibrationReport))]
internal sealed partial class CalibrationJsonContext : JsonSerializerContext;
