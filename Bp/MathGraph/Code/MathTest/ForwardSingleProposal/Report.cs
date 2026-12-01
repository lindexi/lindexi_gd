using System.Text.Json.Serialization;

namespace MathGraph.ForwardSingleProposal;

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
internal sealed record AttemptResult(string Point, bool Passed, double[] PortRmse, string Deployment,
    long ProposalCost, HandoffCost Handoff, Outcome Outcome);
internal sealed record PairResult(int Seed, double CheckpointValidationMse, bool SamePoint, AttemptResult FixedE,
    AttemptResult Random, Outcome MatchedFixedE, Outcome MatchedRandom, Outcome FullBudgetContinue)
{
    public double FixedEMinusRandom => FixedE.Outcome.TestMse - Random.Outcome.TestMse;
    public double FixedEMinusMatchedContinue => FixedE.Outcome.TestMse - MatchedFixedE.TestMse;
    public double RandomMinusMatchedContinue => Random.Outcome.TestMse - MatchedRandom.TestMse;
    public double FixedEMinusFullBudgetContinue => FixedE.Outcome.TestMse - FullBudgetContinue.TestMse;
    public double RandomMinusFullBudgetContinue => Random.Outcome.TestMse - FullBudgetContinue.TestMse;
}

internal sealed record Comparison(int Pairs, double MeanCandidate, double MeanReference, double MedianCandidate,
    double MedianReference, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static Comparison Measure(IEnumerable<(double Candidate, double Reference)> observations)
    {
        var pairs = observations.ToArray();
        var candidates = pairs.Select(pair => pair.Candidate).ToArray();
        var references = pairs.Select(pair => pair.Reference).ToArray();
        var differences = pairs.Select(pair => pair.Candidate - pair.Reference).ToArray();
        return new(pairs.Length, candidates.Average(), references.Average(), Median(candidates), Median(references),
            differences.Average(), Median(differences), differences.Count(value => value < 0),
            differences.Count(value => value == 0), differences.Count(value => value > 0));
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        int mid = values.Length / 2;
        return values.Length % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
    }
}

internal sealed record PassCounts(int Attempts, int Passed)
{
    public double? Rate => Attempts == 0 ? null : (double)Passed / Attempts;

    internal static PassCounts Count(IEnumerable<AttemptResult> attempts)
    {
        var rows = attempts.ToArray();
        return new(rows.Length, rows.Count(row => row.Passed));
    }
}

internal sealed record PositionCounts(string Point, PassCounts FixedE, PassCounts Random);
internal sealed record Summary(Comparison FixedEVsRandom, Comparison FixedEVsMatchedContinue,
    Comparison RandomVsMatchedContinue, Comparison FixedEVsFullBudgetContinue, Comparison RandomVsFullBudgetContinue,
    PassCounts FixedEHandoff, PassCounts RandomHandoff, int SamePointCount, PositionCounts[] Positions)
{
    internal static Summary Create(PairResult[] pairs)
    {
        var fixedRows = pairs.Select(pair => pair.FixedE).ToArray();
        var randomRows = pairs.Select(pair => pair.Random).ToArray();
        return new(
            Compare(Fixed, pair => pair.Random.Outcome.TestMse),
            Compare(Fixed, pair => pair.MatchedFixedE.TestMse),
            Compare(pair => pair.Random.Outcome.TestMse, pair => pair.MatchedRandom.TestMse),
            Compare(Fixed, pair => pair.FullBudgetContinue.TestMse),
            Compare(pair => pair.Random.Outcome.TestMse, pair => pair.FullBudgetContinue.TestMse),
            PassCounts.Count(fixedRows), PassCounts.Count(randomRows), pairs.Count(pair => pair.SamePoint),
            Experiment.Points.Select(point => new PositionCounts(point,
                PassCounts.Count(fixedRows.Where(row => row.Point == point)),
                PassCounts.Count(randomRows.Where(row => row.Point == point)))).ToArray());

        static double Fixed(PairResult pair) => pair.FixedE.Outcome.TestMse;
        Comparison Compare(Func<PairResult, double> candidate, Func<PairResult, double> reference) =>
            Comparison.Measure(pairs.Select(pair => (candidate(pair), reference(pair))));
    }
}

internal sealed record DataSplit(int Size, int Domain);
internal sealed record Protocol(int SchemaVersion, string Task, string Direction, int[] Seeds, string Target,
    string Graph, string Operator, string Initialization, DataSplit Training, DataSplit Calibration,
    DataSplit Validation, DataSplit Test, int WarmupUpdates, int WarmupDomain, int BatchSize, double LearningRate,
    double GradientNormClip, int LocalUpdates, int LocalDomain, int TaskDomain, double PortRmseThreshold,
    string FixedPoint, string[] RandomPointsInOrder, int RandomProposalDomain, int AttemptsPerProposalArm,
    long ProposalCost, long ArmBudget, int RootParameters, long MatchedUpdateCost, string RandomRule,
    string DeploymentRule, string CostRule, string MatchingRule, string EvaluationRule, string[] PrimaryComparisons)
{
    internal static Protocol Create() => new(1, "ridge", "forward", Experiment.Seeds.ToArray(),
        "x0,x1 independently uniform on [-1,1]; y = 0.25 + 0.65*x0 - 0.35*x1 + 0.65*tanh(4*x0-2*x1) - 0.4*tanh(3*x1+x0)",
        "Ordered edges A->C,A->D,B->C,B->D,C->E,D->E; external inputs A,B, output E; mirrored modules reverse edges.",
        "z = dot(w,x) + b; output = z + a*tanh(z); independent parameters per output.",
        "Root domain 4; child domain 20 + (leaf - 'A'). Independent uniform weights scaled by 0.9/sqrt(inputs), biases by 0.15, amplitudes by 0.25; no route initialization.",
        new(Experiment.TrainSize, Experiment.TrainDomain), new(Experiment.CalibrationSize, Experiment.CalibrationDomain),
        new(Experiment.ValidationSize, Experiment.ValidationDomain), new(Experiment.TestSize, Experiment.TestDomain),
        Experiment.Warmup, Experiment.WarmupDomain, Experiment.BatchSize, Experiment.Rate, Experiment.Clip,
        Experiment.LocalUpdates, Experiment.LocalDomain, Experiment.TaskDomain, Experiment.PortThreshold,
        Experiment.FixedPoint, Experiment.Points.ToArray(), Experiment.ProposalDomain, 1, Experiment.ProposalCost,
        Experiment.Budget, Experiment.RootParameters, (Experiment.BatchSize + 1L) * Experiment.RootParameters,
        "SplitMix64 keyed by (seed, domain). Draw Index(3) once in domain 30; keep E when drawn. Batch indices sampled with replacement.",
        "Fit only the five new children to original leaf traces. Install the fitted children and remove the parent from computation if every ordered calibration port meets the threshold; otherwise continue the original warmed root. Both branches spend their remaining budget on complete task updates.",
        "Update cost = (batchSize+1)*P. Handoff = (train+calibration samples)*P_root + localUpdates*(batchSize+1)*P_local + calibration samples*P_local. Charge the handoff even on failure; proposal/search cost zero in this proxy. Excludes shared warmup and held-out MSE diagnostics; not FLOPs or wall time.",
        "Each matched root starts at the common warm checkpoint and spends floor(its proposal arm actual cost/408) updates on the same domain-6 prefix. Full-budget root uses floor(270000/408). Never transfer remainder.",
        "Freeze calibration decisions and training for every seed before constructing holdouts. Validation is diagnostic only. Compare independent test MSE across all 16 paired seeds, including failures and equal proposals. Differences are candidate minus reference; exact equality is a tie.",
        ["fixedEVsRandom", "fixedEVsMatchedContinue"]);
}

internal sealed record ProposalReport(Protocol Protocol, Summary Summary, PairResult[] Pairs)
{
    internal static ProposalReport Create(PairResult[] pairs) => new(Protocol.Create(), Summary.Create(pairs), pairs);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ProposalReport))]
internal sealed partial class ProposalJsonContext : JsonSerializerContext;
