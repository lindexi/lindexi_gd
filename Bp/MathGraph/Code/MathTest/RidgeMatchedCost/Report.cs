using System.Text.Json.Serialization;

namespace MathGraph.RidgeMatchedCost;

internal sealed record CandidateResult(ActionLabel Label, bool Eligible, int Parameters, int TaskUpdates, long HandoffCost,
    long ActualCost, double[]? PortRmse, double? ValidationMse, double? TestMse);
internal sealed record PairCosts(long EnumerationActual, long MatchedActual, long Remainder, int MatchedUpdates, long FailedHandoffCost);
internal sealed record AuxiliaryTestMse(double ExpansionOnly, double RandomAllLeaves, double? SameLeafQuad, double ShortContinue, double BestQuad);
internal sealed record TestDifferences(double DeploymentMinusMatched, double DeploymentMinusShortContinue,
    double ExpansionMinusRandom, double? ExpansionMinusSameLeafQuad, double ExpansionMinusShortContinue, double ExpansionMinusBestQuad);
internal sealed record PairResult(int Seed, double CheckpointValidationMse, Selection Selection, PairCosts Costs,
    CandidateResult[] Candidates, CandidateResult MatchedContinue, double DeploymentTestMse,
    AuxiliaryTestMse AuxiliaryTestMse, TestDifferences TestDifferences);

internal sealed record Comparison(int Pairs, double? MeanCandidate, double? MeanReference, double? MeanDifference,
    double? MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison Measure(IEnumerable<(double Candidate, double? Reference)> observations)
    {
        var pairs = observations.Where(pair => pair.Reference.HasValue).ToArray();
        if (pairs.Length == 0) return new(0, null, null, null, null, 0, 0, 0);
        var differences = pairs.Select(pair => pair.Candidate - pair.Reference.GetValueOrDefault()).Order().ToArray();
        int mid = differences.Length / 2;
        double median = differences.Length % 2 == 0 ? (differences[mid - 1] + differences[mid]) / 2 : differences[mid];
        return new(pairs.Length, pairs.Average(pair => pair.Candidate), pairs.Average(pair => pair.Reference.GetValueOrDefault()),
            differences.Average(), median, differences.Count(value => value < 0), differences.Count(value => value == 0),
            differences.Count(value => value > 0));
    }
}

internal sealed record CostRange(long Min, long Max);
internal sealed record CostSummary(CostRange EnumerationActual, CostRange MatchedActual, CostRange Remainder, CostRange MatchedUpdates);
internal sealed record ArmFrequency(Arm Arm, int Count);
internal sealed record ActionFrequency(ActionLabel Label, int Count);
internal sealed record AuxiliarySummary(Comparison DeploymentVsShortContinue, Comparison ExpansionVsRandom,
    Comparison ExpansionVsSameLeafQuad, Comparison ExpansionVsShortContinue, Comparison ExpansionVsBestQuad);
internal sealed record Summary(Comparison DeploymentVsMatched, ArmFrequency[] DeploymentArmFrequency,
    ActionFrequency[] DeploymentActionFrequency, int EligibleExpansions, int ExpansionAttempts, int ExpansionFallbacks,
    CostSummary PairedCosts, AuxiliarySummary Auxiliary)
{
    internal static Summary Create(PairResult[] pairs)
    {
        var labels = pairs[0].Candidates.Select(candidate => candidate.Label).ToArray();
        var counts = pairs.ToLookup(pair => pair.Selection.Deployment);
        var expansions = pairs.SelectMany(pair => pair.Candidates).Where(candidate => candidate.Label.Arm == Arm.Expand).ToArray();
        return new(
            Compare(pair => pair.DeploymentTestMse, pair => pair.MatchedContinue.TestMse),
            labels.GroupBy(label => label.Arm).Select(group => new ArmFrequency(group.Key, group.Sum(label => counts[label].Count()))).ToArray(),
            labels.Select(label => new ActionFrequency(label, counts[label].Count())).ToArray(),
            expansions.Count(candidate => candidate.Eligible), expansions.Length, pairs.Count(pair => pair.Selection.ExpansionFellBack),
            new(Range(costs => costs.EnumerationActual), Range(costs => costs.MatchedActual), Range(costs => costs.Remainder),
                Range(costs => costs.MatchedUpdates)),
            new(Compare(pair => pair.DeploymentTestMse, pair => pair.AuxiliaryTestMse.ShortContinue),
                Compare(Expansion, pair => pair.AuxiliaryTestMse.RandomAllLeaves),
                Compare(Expansion, pair => pair.AuxiliaryTestMse.SameLeafQuad),
                Compare(Expansion, pair => pair.AuxiliaryTestMse.ShortContinue),
                Compare(Expansion, pair => pair.AuxiliaryTestMse.BestQuad)));

        static double Expansion(PairResult pair) => pair.AuxiliaryTestMse.ExpansionOnly;
        Comparison Compare(Func<PairResult, double> candidate, Func<PairResult, double?> reference) =>
            Comparison.Measure(pairs.Select(pair => (candidate(pair), reference(pair))));
        CostRange Range(Func<PairCosts, long> select) => new(pairs.Min(pair => select(pair.Costs)), pairs.Max(pair => select(pair.Costs)));
    }
}

internal sealed record DataSplit(int Size, int Domain);
internal sealed record Protocol(int SchemaVersion, string Task, string Direction, int[] Seeds, string[] CandidateLeaves,
    string Target, string Graph, string Operator, string Quadratic, string Initialization, string Expansion,
    DataSplit Training, DataSplit Validation, DataSplit Test, DataSplit Calibration, string RandomStream,
    int BatchSize, double LearningRate, double GradientNormClip, int WarmupUpdates, int WarmupDomain, int TaskDomain,
    int LocalUpdates, int LocalDomain, double PortRmseThreshold, long ArmBudget, int RootParameters, long MatchedUpdateCost,
    string CostRule, string MatchingRule, string SelectionRule, string AuxiliaryRule, string PrimaryMetric)
{
    internal static Protocol Create() => new(1, "ridge", "forward", Experiment.Seeds.ToArray(), Experiment.Points.ToArray(),
        "x0,x1 independently uniform on [-1,1]; y = 0.25 + 0.65*x0 - 0.35*x1 + 0.65*tanh(4*x0-2*x1) - 0.4*tanh(3*x1+x0)",
        "Ordered edges A->C,A->D,B->C,B->D,C->E,D->E; external inputs A,B, output E; mirrored modules reverse the ordered edges",
        "z = dot(w,x) + b; output = z + a*tanh(z); independent parameters per output",
        "Only the chosen leaf adds c*x0*x1, c=0 initially",
        "Network.Create(seed) uses domain 4; children use domain 20 + (leaf - 'A'); independent uniform weights scaled by 0.9/sqrt(inputCount), bias by 0.15, amplitude by 0.25; no route initialization",
        "Parent removed; fit only its five new children to the original leaf traces; require every ordered output RMSE <= threshold on calibration",
        new(Experiment.TrainSize, Experiment.TrainDomain), new(Experiment.ValidationSize, Experiment.ValidationDomain),
        new(Experiment.TestSize, Experiment.TestDomain), new(Experiment.CalibrationSize, Experiment.CalibrationDomain),
        "SplitMix64 keyed by (seed,domain); batch indices sampled with replacement",
        Experiment.BatchSize, Experiment.Rate, Experiment.Clip, Experiment.Warmup, Experiment.WarmupDomain, Experiment.TaskDomain,
        Experiment.LocalUpdates, Experiment.LocalDomain, Experiment.PortThreshold, Experiment.Budget, Experiment.RootParameters,
        Experiment.UpdateCost(Experiment.RootParameters),
        "Task: 17*P/update. Handoff: (train+calibration)*P_root + localUpdates*17*P_local + calibration*P_local; failure pays handoff only. Excludes common warmup and validation/test MSE measurement. Proxy, not FLOPs or elapsed time.",
        "S is the sum of all seven actual costs for this seed. Fork the warmed, otherwise untouched root and run floor(S/408) updates on the same domain-6 prefix; no remainder transfer.",
        "Minimize validation MSE among continue, quad and eligible expand; exact ties: continue, then quad, then expand, then ordinal leaf. Lock every seed's choices before generating test samples.",
        "Validation-best eligible expansion otherwise short continue; uniform over C,D,E with failures using short continue; same-leaf quad only when an expansion is eligible; validation-best quad and short continue.",
        "Paired test MSE deployment minus matched continue; negative favors deployment; exact ties; descriptive across seeds.");
}

internal sealed record RidgeReport(Protocol Protocol, Summary Summary, PairResult[] Pairs);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RidgeReport))]
internal sealed partial class RidgeJsonContext : JsonSerializerContext;
