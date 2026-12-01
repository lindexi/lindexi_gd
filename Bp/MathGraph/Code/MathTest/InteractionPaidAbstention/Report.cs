using System.Text.Json.Serialization;

namespace MathGraph.InteractionPaidAbstention;

internal enum GateDecision { HandoffFailed, KeepExpansion, Abstain }
internal enum Deployment { Root, ExpandedE, LocalOperator }

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record Segment(int Parameters, int StartUpdate, int Updates, long UnitCost)
{
    public int EndUpdateExclusive => StartUpdate + Updates;
    public long Cost => Updates * UnitCost;
}

internal sealed record Pilot(Segment Candidate, Segment Root, int EvaluationSamples,
    long CandidateEvaluationCost, long RootEvaluationCost, double CandidateDecisionMse, double RootDecisionMse)
{
    public long EvaluationCost => CandidateEvaluationCost + RootEvaluationCost;
    public long Total => Candidate.Cost + Root.Cost + EvaluationCost;
    public bool Tied => CandidateDecisionMse == RootDecisionMse;
}

internal sealed record ArmCost(long Limit, HandoffCost? Handoff, Pilot? Pilot, Segment Followup)
{
    public long CommittedBeforeFollowup => (Handoff?.Total ?? 0) + (Pilot?.Total ?? 0);
    public long BudgetBeforeFollowup => Limit - CommittedBeforeFollowup;
    public int ChargedTaskUpdates => Followup.Updates + (Pilot?.Candidate.Updates ?? 0) + (Pilot?.Root.Updates ?? 0);
    public int ChargedUpdatesIncludingLocal => ChargedTaskUpdates + (Handoff?.LocalUpdates ?? 0);
    public int DeployedTaskUpdates => Followup.EndUpdateExclusive;
    public long ActualCost => CommittedBeforeFollowup + Followup.Cost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(Deployment Deployment, ArmCost Cost, double ValidationMse, double TestMse);
internal sealed record SeedResult(int Seed, int WarmupUpdates, double PortRmse, bool HandoffPassed, GateDecision GateDecision,
    Outcome Continue, Outcome OperatorOnly, Outcome AlwaysAttempt, Outcome Gate);

internal sealed record Comparison(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison Measure(IEnumerable<double> differences)
    {
        double[] values = differences.Order().ToArray();
        int mid = values.Length / 2;
        double median = values.Length % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
        return new(values.Length, values.Average(), median, values.Count(v => v < 0), values.Count(v => v == 0), values.Count(v => v > 0));
    }
}

internal sealed record ArmMeans(double Continue, double OperatorOnly, double AlwaysAttempt, double Gate);
internal sealed record PairedComparisons(Comparison GateMinusAlwaysAttempt, Comparison GateMinusContinue, Comparison GateMinusOperatorOnly);
internal sealed record MetricSummary(ArmMeans MeanMse, PairedComparisons Paired);
internal sealed record DeploymentCounts(int Root, int ExpandedE, int LocalOperator);
internal sealed record SelectionCounts(int HandoffFailed, int Qualified, int KeptExpansion, int Abstained, int DecisionTies,
    DeploymentCounts Continue, DeploymentCounts OperatorOnly, DeploymentCounts AlwaysAttempt, DeploymentCounts Gate);

internal sealed record CheckpointReport(int WarmupUpdates, SelectionCounts Selections, MetricSummary Test,
    MetricSummary DiagnosticValidation, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] rows)
    {
        var selections = new SelectionCounts(rows.Count(r => !r.HandoffPassed), rows.Count(r => r.HandoffPassed),
            rows.Count(r => r.GateDecision == GateDecision.KeepExpansion), rows.Count(r => r.GateDecision == GateDecision.Abstain),
            rows.Count(r => r.Gate.Cost.Pilot?.Tied == true), Count(r => r.Continue), Count(r => r.OperatorOnly),
            Count(r => r.AlwaysAttempt), Count(r => r.Gate));
        return new(warmup, selections, Measure(o => o.TestMse), Measure(o => o.ValidationMse), rows);

        DeploymentCounts Count(Func<SeedResult, Outcome> arm) => new(
            rows.Count(r => arm(r).Deployment == Deployment.Root), rows.Count(r => arm(r).Deployment == Deployment.ExpandedE),
            rows.Count(r => arm(r).Deployment == Deployment.LocalOperator));

        MetricSummary Measure(Func<Outcome, double> mse) => new(
            new(rows.Average(r => mse(r.Continue)), rows.Average(r => mse(r.OperatorOnly)),
                rows.Average(r => mse(r.AlwaysAttempt)), rows.Average(r => mse(r.Gate))),
            new(Comparison.Measure(rows.Select(r => mse(r.Gate) - mse(r.AlwaysAttempt))),
                Comparison.Measure(rows.Select(r => mse(r.Gate) - mse(r.Continue))),
                Comparison.Measure(rows.Select(r => mse(r.Gate) - mse(r.OperatorOnly)))));
    }
}

internal sealed record DataStream(int Domain, int Samples);

internal sealed record Configuration
{
    public string Task => "interaction";
    public string Target => "L = 0.25 + 0.65*x0 - 0.35*x1; y = L + 1.1*x0*x1 + 0.45*(x0^2 - x1^2)";
    public string FixedPoint => Experiment.FixedPoint;
    public string Operator => "z + a*tanh(z)";
    public string LocalOperatorControl => "E output + c*u*v for ordered local inputs u, v; c starts at zero";
    public string PrimaryMetric => "test MSE";
    public string Pairing => "Within checkpoint and seed; checkpoints reuse seeds and are not independent.";
    public string BudgetUnit => "Proxy: (batch size + 1) * parameters per update; parameters per sample for traces and charged evaluations. Warmup and final evaluation are outside deployment budgets.";
    public string DecisionRule => "No pilot on failed handoff. After passing, keep expansion only if its decision MSE is strictly below root decision MSE. Both pilots and decision evaluations are charged.";
    public long BudgetPerArm => Experiment.Budget;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public int LocalUpdates => Experiment.LocalUpdates;
    public int CandidatePilotUpdates => Experiment.CandidatePilotUpdates;
    public int RootParameters => Experiment.RootParameters;
    public int LocalOperatorParameters => Experiment.OperatorParameters;
    public int ReplacementParameters => Experiment.ReplacementParameters;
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

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AbstentionReport))]
internal sealed partial class AbstentionJsonContext : JsonSerializerContext;
