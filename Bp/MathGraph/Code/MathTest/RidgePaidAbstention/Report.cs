using System.Text.Json.Serialization;

namespace MathGraph.RidgePaidAbstention;

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record Segment(int Parameters, int StartUpdate, int Updates, long UnitCost)
{
    public int EndUpdateExclusive => StartUpdate + Updates;
    public long Cost => Updates * UnitCost;
}

internal sealed record Pilot(Segment Candidate, Segment Root, int EvaluationSamples, long EvaluationCost,
    double CandidateDecisionMse, double RootDecisionMse)
{
    public long Total => Candidate.Cost + Root.Cost + EvaluationCost;
}

internal sealed record ArmCost(long Limit, HandoffCost? Handoff, Pilot? Pilot, Segment Followup)
{
    public long CommittedBeforeFollowup => (Handoff?.Total ?? 0) + (Pilot?.Total ?? 0);
    public int ChargedTaskUpdates => Followup.Updates + (Pilot?.Candidate.Updates ?? 0) + (Pilot?.Root.Updates ?? 0);
    public int ChargedUpdatesIncludingLocal => ChargedTaskUpdates + (Handoff?.LocalUpdates ?? 0);
    public int DeployedTaskUpdates => Followup.EndUpdateExclusive;
    public long ActualCost => CommittedBeforeFollowup + Followup.Cost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(ArmCost Cost, double ValidationMse, double TestMse)
{
    public string Deployment => Cost.Followup.Parameters == 44 ? "expandedE" : "root";
}

internal sealed record SeedResult(int Seed, double[] PortRmse, bool HandoffPassed, string GateDecision,
    Outcome Continue, Outcome AlwaysAttempt, Outcome Gate);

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

internal sealed record ArmMeans(double Continue, double AlwaysAttempt, double Gate);
internal sealed record PairedComparisons(Comparison GateMinusAlwaysAttempt, Comparison GateMinusContinue, Comparison AlwaysAttemptMinusContinue);
internal sealed record MetricSummary(ArmMeans MeanMse, PairedComparisons Paired);
internal sealed record SelectionCounts(int KeptExpansion, int Abstained, int HandoffFailed);

internal sealed record CheckpointReport(int WarmupUpdates, SelectionCounts Selections, MetricSummary Test,
    MetricSummary DiagnosticValidation, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] rows)
    {
        var selections = new SelectionCounts(rows.Count(r => r.GateDecision == "keepExpansion"),
            rows.Count(r => r.GateDecision == "abstain"), rows.Count(r => !r.HandoffPassed));
        return new(warmup, selections, Measure(o => o.TestMse), Measure(o => o.ValidationMse), rows);

        MetricSummary Measure(Func<Outcome, double> mse) => new(
            new(rows.Average(r => mse(r.Continue)), rows.Average(r => mse(r.AlwaysAttempt)), rows.Average(r => mse(r.Gate))),
            new(Comparison.Measure(rows.Select(r => mse(r.Gate) - mse(r.AlwaysAttempt))),
                Comparison.Measure(rows.Select(r => mse(r.Gate) - mse(r.Continue))),
                Comparison.Measure(rows.Select(r => mse(r.AlwaysAttempt) - mse(r.Continue)))));
    }
}

internal sealed record DataStream(int Domain, int Samples);

internal sealed record Configuration
{
    public string Task => "ridge";
    public string FixedPoint => Experiment.FixedPoint;
    public string Operator => "z + a*tanh(z)";
    public string PrimaryMetric => "test MSE";
    public string Pairing => "Within checkpoint and seed; checkpoints and the interaction task share seeds and are not independent evidence.";
    public string DecisionRule => "Keep expansion only when candidate decision MSE is strictly below root decision MSE.";
    public long BudgetPerArm => Experiment.Budget;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public int LocalUpdates => Experiment.LocalUpdates;
    public int CandidatePilotUpdates => Experiment.CandidatePilotUpdates;
    public DataStream Train => new(Experiment.TrainDomain, Experiment.TrainSize);
    public DataStream Calibration => new(Experiment.CalibrationDomain, Experiment.CalibrationSize);
    public DataStream StructureDecision => new(Experiment.DecisionDomain, Experiment.DecisionSize);
    public DataStream DiagnosticValidation => new(Experiment.ValidationDomain, Experiment.ValidationSize);
    public DataStream Test => new(Experiment.TestDomain, Experiment.TestSize);
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int ReplacementInitializationDomain => Experiment.ReplacementInitializationDomain;
    public int WarmupBatchDomain => Experiment.WarmupDomain;
    public int TaskBatchDomain => Experiment.TaskDomain;
    public int LocalBatchDomain => Experiment.LocalDomain;
}

internal sealed record AbstentionReport(Configuration Configuration, CheckpointReport[] Checkpoints);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AbstentionReport))]
internal sealed partial class AbstentionJsonContext : JsonSerializerContext;
