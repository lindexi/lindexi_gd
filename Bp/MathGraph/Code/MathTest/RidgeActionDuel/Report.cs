using System.Text.Json.Serialization;

namespace MathGraph.RidgeActionDuel;

internal sealed record Segment(int Parameters, int Domain, int StartUpdate, int Updates)
{
    public int EndUpdateExclusive => StartUpdate + Updates;
    public long UnitCost => Experiment.UpdateCost(Parameters);
    public long Cost => Updates * UnitCost;
}

internal sealed record HandoffCost(long TrainTraceCost, long CalibrationTraceCost, Segment LocalTraining, long CalibrationEvaluationCost)
{
    public long Total => TrainTraceCost + CalibrationTraceCost + LocalTraining.Cost + CalibrationEvaluationCost;
}

internal sealed record HandoffAttempt(double[] PortRmse, HandoffCost Cost)
{
    public bool Passed => PortRmse.All(rmse => rmse <= Experiment.PortThreshold);
}

internal sealed record PilotCandidate(long Limit, long UpfrontCost, Segment Training, double DecisionMse)
{
    public long Cost => UpfrontCost + Training.Cost;
    public long Remainder => Limit - Cost;
}

internal sealed record EvaluationCost(int Domain, int Samples, long ExpansionCost, long OperatorCost)
{
    public long Total => ExpansionCost + OperatorCost;
}

internal sealed record PilotComparison(PilotCandidate Expansion, PilotCandidate Operator, EvaluationCost Evaluation);

internal sealed record ArmCost(long Limit, HandoffAttempt? Handoff, PilotComparison? Pilot, Segment Followup)
{
    internal static long UpfrontCost(HandoffAttempt? handoff, PilotComparison? pilot) => pilot is null
        ? handoff?.Cost.Total ?? 0
        : pilot.Expansion.Cost + pilot.Operator.Cost + pilot.Evaluation.Total;

    public int DecisionSamples => Pilot?.Evaluation.Samples ?? 0;
    public long DecisionEvaluationCost => Pilot?.Evaluation.Total ?? 0;
    public double? ExpansionPilotMse => Pilot?.Expansion.DecisionMse;
    public double? OperatorPilotMse => Pilot?.Operator.DecisionMse;
    public long CommittedBeforeFollowup => UpfrontCost(Handoff, Pilot);
    public long AvailableForFollowup => Limit - CommittedBeforeFollowup;
    public int ChargedTaskUpdates => Followup.Updates + (Pilot?.Expansion.Training.Updates ?? 0) + (Pilot?.Operator.Training.Updates ?? 0);
    public int ChargedUpdatesIncludingLocal => ChargedTaskUpdates + (Handoff?.Cost.LocalTraining.Updates ?? 0);
    public int DeployedTaskUpdates => Followup.EndUpdateExclusive;
    public long ActualCost => CommittedBeforeFollowup + Followup.Cost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(ArmCost Cost, double ValidationMse, double TestMse)
{
    public string Deployment => Cost.Followup.Parameters switch
    {
        24 => "root",
        25 => "localProductE",
        44 => "expandedE",
        _ => throw new InvalidOperationException("Unexpected deployment parameter count.")
    };
}

internal enum DuelSelection { ForcedOperatorHandoffFailed, ExpansionWon, OperatorWon, OperatorWonTie }
internal enum FixedTestWinner { Operator, Expansion, Tie }

internal sealed record PilotAgreement(FixedTestWinner FixedTestWinner, bool? SelectedLowerTestMse)
{
    internal static PilotAgreement? Measure(DuelSelection selection, double operatorTest, double expansionTest)
    {
        if (selection == DuelSelection.ForcedOperatorHandoffFailed) return null;
        if (operatorTest == expansionTest) return new(FixedTestWinner.Tie, null);
        bool expansionWins = expansionTest < operatorTest;
        return new(expansionWins ? FixedTestWinner.Expansion : FixedTestWinner.Operator,
            expansionWins == (selection == DuelSelection.ExpansionWon));
    }
}

internal sealed record SeedResult(int Seed, DuelSelection DuelSelection, PilotAgreement? PilotAgreement,
    Outcome Continue, Outcome FixedOperator, Outcome FixedExpansion, Outcome Duel);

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

internal sealed record ArmMeans(double Continue, double FixedOperator, double FixedExpansion, double Duel);
internal sealed record PairedComparisons(Comparison DuelMinusFixedOperator, Comparison DuelMinusFixedExpansion, Comparison DuelMinusContinue);
internal sealed record TestSummary(ArmMeans MeanMse, ArmMeans WorstFourMeanMse, PairedComparisons Paired);
internal sealed record SelectionCounts(int ExpansionWins, int OperatorWinsAfterComparison, int PilotTiesSelectedOperator, int HandoffFailuresForcedOperator);
internal sealed record AgreementCounts(int Compared, int SelectedLower, int SelectedHigher, int FixedTestTies);

internal sealed record CheckpointReport(int WarmupUpdates, SelectionCounts Selections, AgreementCounts PilotAgreementDescriptive,
    TestSummary Test, ArmMeans DiagnosticValidationMeanMse, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] rows)
    {
        var selections = new SelectionCounts(Count(DuelSelection.ExpansionWon), Count(DuelSelection.OperatorWon),
            Count(DuelSelection.OperatorWonTie), Count(DuelSelection.ForcedOperatorHandoffFailed));
        var agreement = new AgreementCounts(rows.Count(r => r.PilotAgreement is not null),
            rows.Count(r => r.PilotAgreement?.SelectedLowerTestMse == true), rows.Count(r => r.PilotAgreement?.SelectedLowerTestMse == false),
            rows.Count(r => r.PilotAgreement?.FixedTestWinner == FixedTestWinner.Tie));
        var paired = new PairedComparisons(
            Comparison.Measure(rows.Select(r => r.Duel.TestMse - r.FixedOperator.TestMse)),
            Comparison.Measure(rows.Select(r => r.Duel.TestMse - r.FixedExpansion.TestMse)),
            Comparison.Measure(rows.Select(r => r.Duel.TestMse - r.Continue.TestMse)));
        return new(warmup, selections, agreement, new(
            Measure(arm => arm.Average(o => o.TestMse)),
            Measure(arm => arm.Select(o => o.TestMse).OrderDescending().Take(4).Average()), paired),
            Measure(arm => arm.Average(o => o.ValidationMse)), rows);

        int Count(DuelSelection selection) => rows.Count(r => r.DuelSelection == selection);
        ArmMeans Measure(Func<IEnumerable<Outcome>, double> measure) => new(measure(rows.Select(r => r.Continue)),
            measure(rows.Select(r => r.FixedOperator)), measure(rows.Select(r => r.FixedExpansion)), measure(rows.Select(r => r.Duel)));
    }
}

internal sealed record SampleSet(int Domain, int Size);

internal sealed record Protocol
{
    public string Task => "ridge";
    public string FixedPoint => Experiment.FixedPoint;
    public long BudgetPerArm => Experiment.Budget;
    public long PilotLimitPerCandidate => Experiment.PilotLimit;
    public int BatchSize => Experiment.BatchSize;
    public double LearningRate => Experiment.Rate;
    public double GradientNormClip => Experiment.Clip;
    public double PortRmseThreshold => Experiment.PortThreshold;
    public string CostUnit => "parameter-count proxy; updates charge (batchSize+1)*parameters; evaluations charge samples*parameters";
    public string BudgetScope => "post-checkpoint per arm, excluding final diagnostic validation and test";
    public string PilotRule => "strictly lower expansion decision MSE wins; ties and failed handoffs deploy the operator";
    public string AgreementScope => "descriptive only, compared pilots vs the two full-budget fixed policies on test; never used for deployment";
    public SampleSet Train => new(Experiment.TrainDomain, Experiment.TrainSize);
    public SampleSet Calibration => new(Experiment.CalibrationDomain, Experiment.CalibrationSize);
    public SampleSet Decision => new(Experiment.DecisionDomain, Experiment.DecisionSize);
    public SampleSet Validation => new(Experiment.ValidationDomain, Experiment.ValidationSize);
    public SampleSet Test => new(Experiment.TestDomain, Experiment.TestSize);
    public int RootInitializationDomain => Experiment.RootInitializationDomain;
    public int ReplacementInitializationDomain => Experiment.ReplacementInitializationDomain;
    public int WarmupDomain => Experiment.WarmupDomain;
    public int TaskDomain => Experiment.TaskDomain;
    public int LocalDomain => Experiment.LocalDomain;
}

internal sealed record DuelReport(Protocol Protocol, CheckpointReport[] Checkpoints);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(DuelReport))]
internal sealed partial class DuelJsonContext : JsonSerializerContext;
