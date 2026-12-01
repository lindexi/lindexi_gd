using System.Text.Json.Serialization;

namespace MathGraph.InteractionActionDuel;

internal enum Deployment { Root, LocalOperator, ExpandedE }
internal enum Decision { HandoffFailedForcedOperator, QualifiedSelectedExpansion, QualifiedSelectedOperator }
internal enum FixedActionWinner { Expansion, Operator, Tie }

internal sealed record DataStream(int Domain, int Samples);

internal sealed record Configuration
{
    public string Task => "interaction";
    public string Target => Experiment.Target;
    public string FixedPoint => Experiment.FixedPoint;
    public string BaseOperator => "z + a*tanh(z)";
    public string OperatorAction => "Add c*u*v at E only, using its ordered input ports and c=0 initially.";
    public string ExpansionAction => "Replace E with five independently initialized nodes with the same base operator.";
    public string PrimaryMetric => "Test MSE; paired within seed and checkpoint; checkpoints share a warmup prefix.";
    public string BudgetUnit => "(batch size + 1) * parameters per update; parameters per sample for charged traces and evaluations. Warmup and final holdouts are not charged.";
    public string DecisionRule => "Failed handoff forces the local operator without pilots. Otherwise choose expansion only if its decision MSE is strictly lower, then resume the trained winner.";
    public long BudgetPerStrategy => Experiment.Budget;
    public long PilotLimitPerCandidate => Experiment.PilotLimit;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientClip => Experiment.Clip;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public int LocalUpdates => Experiment.LocalUpdates;
    public int RootParameters => Experiment.RootParameters;
    public int OperatorParameters => Experiment.OperatorParameters;
    public int ExpansionParameters => Experiment.ExpansionParameters;
    public DataStream Train => new(Experiment.TrainDomain, Experiment.TrainSize);
    public DataStream Handoff => new(Experiment.HandoffDomain, Experiment.HandoffSize);
    public DataStream Decision => new(Experiment.DecisionDomain, Experiment.DecisionSize);
    public DataStream Validation => new(Experiment.ValidationDomain, Experiment.ValidationSize);
    public DataStream Test => new(Experiment.TestDomain, Experiment.TestSize);
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int ReplacementInitializationDomain => Experiment.ReplacementInitializationDomain;
    public int WarmupBatchDomain => Experiment.WarmupDomain;
    public int TaskBatchDomain => Experiment.TaskDomain;
    public int LocalBatchDomain => Experiment.LocalDomain;
}

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long PortEvaluationCost)
{
    public long Total => TraceCost + LocalTrainingCost + PortEvaluationCost;
}

internal sealed record Segment(int Parameters, int StartUpdate, int Updates, long UnitCost)
{
    public int EndUpdateExclusive => StartUpdate + Updates;
    public long Cost => Updates * UnitCost;
}

internal sealed record PilotCost(long LimitPerCandidate, Segment Expansion, Segment Operator, int DecisionSamples,
    long ExpansionEvaluationCost, long OperatorEvaluationCost)
{
    public long EvaluationCost => ExpansionEvaluationCost + OperatorEvaluationCost;
    public long Total => Expansion.Cost + Operator.Cost + EvaluationCost;
}

internal sealed record ArmCost(long Limit, HandoffCost? Handoff, PilotCost? Pilot, Segment Followup)
{
    public long? ExpansionPilotCostIncludingHandoff => Pilot is null ? null : Pilot.Expansion.Cost + (Handoff?.Total ?? 0);
    public long? ExpansionPilotRemainder => Pilot?.LimitPerCandidate - ExpansionPilotCostIncludingHandoff;
    public long? OperatorPilotRemainder => Pilot is null ? null : Pilot.LimitPerCandidate - Pilot.Operator.Cost;
    public long CommittedBeforeFollowup => (Handoff?.Total ?? 0) + (Pilot?.Total ?? 0);
    public long BudgetBeforeFollowup => Limit - CommittedBeforeFollowup;
    public int ChargedTaskUpdates => (Pilot?.Expansion.Updates ?? 0) + (Pilot?.Operator.Updates ?? 0) + Followup.Updates;
    public int ChargedUpdatesIncludingLocal => ChargedTaskUpdates + (Handoff?.LocalUpdates ?? 0);
    public int DeployedTaskUpdates => Followup.EndUpdateExclusive;
    public long ActualCost => CommittedBeforeFollowup + Followup.Cost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(Deployment Deployment, ArmCost Cost, double ValidationMse, double TestMse);

internal sealed record FixedActionDiagnostic(FixedActionWinner FullBudgetTestWinner, bool? MatchesDecision)
{
    internal static FixedActionDiagnostic Create(double expansion, double localOperator, Deployment selection)
    {
        if (expansion == localOperator) return new(FixedActionWinner.Tie, null);
        return expansion < localOperator
            ? new(FixedActionWinner.Expansion, selection == Deployment.ExpandedE)
            : new(FixedActionWinner.Operator, selection == Deployment.LocalOperator);
    }
}

internal sealed record SeedResult(int Seed, int WarmupUpdates, double PortRmse, bool HandoffPassed, Decision DuelDecision,
    double? ExpansionPilotMse, double? OperatorPilotMse, Outcome Continue, Outcome FixedOperator, Outcome FixedExpansion, Outcome Duel,
    FixedActionDiagnostic? PostHocFixedActions)
{
    public bool DecisionTie => HandoffPassed && ExpansionPilotMse == OperatorPilotMse;
}

internal sealed record Comparison(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison Create(IEnumerable<double> differences)
    {
        var sorted = differences.Order().ToArray();
        int mid = sorted.Length / 2;
        double median = sorted.Length % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2 : sorted[mid];
        return new(sorted.Length, sorted.Average(), median, sorted.Count(x => x < 0), sorted.Count(x => x == 0), sorted.Count(x => x > 0));
    }
}

internal sealed record StrategyMse(double Continue, double FixedOperator, double FixedExpansion, double Duel);
internal sealed record PrimaryComparisons(Comparison DuelMinusFixedOperator, Comparison DuelMinusFixedExpansion);
internal sealed record SecondaryComparisons(Comparison DuelMinusContinue);
internal sealed record SelectionCounts(int HandoffFailedForcedOperator, int Qualified, int QualifiedSelectedExpansion,
    int QualifiedSelectedOperator, int PilotDecisionTies);
internal sealed record AgreementCounts(int Qualified, int Matches, int Mismatches, int FullBudgetTestTies);

internal sealed record MetricSummary(StrategyMse MeanMse, StrategyMse WorstFourMseMean,
    PrimaryComparisons Primary, SecondaryComparisons Secondary)
{
    internal static MetricSummary Create(SeedResult[] rows, Func<Outcome, double> measure)
    {
        var continued = rows.Select(row => measure(row.Continue)).ToArray();
        var fixedOperator = rows.Select(row => measure(row.FixedOperator)).ToArray();
        var fixedExpansion = rows.Select(row => measure(row.FixedExpansion)).ToArray();
        var duel = rows.Select(row => measure(row.Duel)).ToArray();
        return new(Summarize(values => values.Average()), Summarize(values => values.OrderDescending().Take(4).Average()),
            new(CompareWith(fixedOperator), CompareWith(fixedExpansion)), new(CompareWith(continued)));

        StrategyMse Summarize(Func<double[], double> aggregate) =>
            new(aggregate(continued), aggregate(fixedOperator), aggregate(fixedExpansion), aggregate(duel));
        Comparison CompareWith(double[] baseline) => Comparison.Create(duel.Zip(baseline, (x, y) => x - y));
    }
}

internal sealed record CheckpointReport(int WarmupUpdates, SelectionCounts Selections, AgreementCounts PostHocTestAgreement,
    MetricSummary Test, MetricSummary Validation, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] rows)
    {
        int qualified = rows.Count(row => row.HandoffPassed);
        var selections = new SelectionCounts(rows.Length - qualified, qualified,
            rows.Count(row => row.DuelDecision == Decision.QualifiedSelectedExpansion),
            rows.Count(row => row.DuelDecision == Decision.QualifiedSelectedOperator), rows.Count(row => row.DecisionTie));
        var diagnostics = rows.Where(row => row.PostHocFixedActions is not null).Select(row => row.PostHocFixedActions).ToArray();
        var agreement = new AgreementCounts(qualified, diagnostics.Count(x => x is { MatchesDecision: true }),
            diagnostics.Count(x => x is { MatchesDecision: false }), diagnostics.Count(x => x is { FullBudgetTestWinner: FixedActionWinner.Tie }));
        return new(warmup, selections, agreement, MetricSummary.Create(rows, x => x.TestMse),
            MetricSummary.Create(rows, x => x.ValidationMse), rows);
    }
}

internal sealed record DuelReport(Configuration Configuration, CheckpointReport[] Checkpoints);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DuelReport))]
internal sealed partial class DuelJsonContext : JsonSerializerContext;
