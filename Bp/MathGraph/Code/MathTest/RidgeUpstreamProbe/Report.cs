namespace MathGraph.RidgeUpstreamProbe;

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record Handoff(double[] PortRmse, bool Passed, HandoffCost Cost);

internal sealed record ArmCost(long Limit, long ProbeCost, long HandoffCost, int Parameters, int TaskUpdates, long UnitCost)
{
    public int TaskStartUpdate => 0;
    public long TaskTrainingCost => TaskUpdates * UnitCost;
    public long ActualCost => ProbeCost + HandoffCost + TaskTrainingCost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(string Deployment, Handoff? Handoff, ArmCost Cost, double ValidationMse, double TestMse);
internal sealed record Arms<T>(T FixedQuadratic, T FixedExpand, T Continue, T PaidClosedForm, T PaidCOnly, T PaidJoint);
internal sealed record SeedResult(int Seed, Signals Probes, Arms<Outcome> Arms)
{
    public double T => Arms.FixedExpand.TestMse - Arms.FixedQuadratic.TestMse;
    public double V => Arms.FixedExpand.ValidationMse - Arms.FixedQuadratic.ValidationMse;
}

internal sealed record ProbeSelection(int Quadratic, int Expand, int PaidFallbacks);
internal sealed record Selections(ProbeSelection ClosedForm, ProbeSelection COnly, ProbeSelection Joint, int FixedExpandPaidFallbacks);
internal sealed record PairSummary(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses)
{
    internal static PairSummary Create(IEnumerable<double> differences)
    {
        var sorted = differences.Order().ToArray();
        int middle = sorted.Length / 2;
        double median = sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
        return new(sorted.Length, sorted.Average(), median, sorted.Count(d => d < 0), sorted.Count(d => d == 0), sorted.Count(d => d > 0));
    }
}

internal sealed record JointComparisons(PairSummary VsCOnly, PairSummary VsFixedQuadratic,
    PairSummary VsFixedExpand, PairSummary VsContinue);
internal sealed record MetricSummary(Arms<double> MeanMse, JointComparisons PairedJoint);
internal sealed record MeanCosts(double ProbeCost, double HandoffCost, double TaskTrainingCost, double ActualCost,
    double Remainder, double TaskUpdates);

internal sealed record CheckpointReport(int WarmupUpdates, int SeedCount, RankSummary Ranking, Selections Selections,
    MetricSummary Test, MetricSummary Validation, Arms<MeanCosts> MeanCosts, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] seeds)
    {
        return new(warmup, seeds.Length, RankSummary.Create(seeds), new(
                Count(s => s.Probes.ClosedForm, a => a.PaidClosedForm), Count(s => s.Probes.COnly, a => a.PaidCOnly),
                Count(s => s.Probes.Joint, a => a.PaidJoint), seeds.Count(s => s.Arms.FixedExpand.Handoff is { Passed: false })),
            Metric(o => o.TestMse), Metric(o => o.ValidationMse), ForArms(Costs), seeds);

        Arms<T> ForArms<T>(Func<Func<Arms<Outcome>, Outcome>, T> aggregate) => new(
            aggregate(a => a.FixedQuadratic), aggregate(a => a.FixedExpand), aggregate(a => a.Continue),
            aggregate(a => a.PaidClosedForm), aggregate(a => a.PaidCOnly), aggregate(a => a.PaidJoint));

        ProbeSelection Count(Func<SeedResult, Signal> signal, Func<Arms<Outcome>, Outcome> arm) => new(
            seeds.Count(s => signal(s).Selection == Choice.Quadratic), seeds.Count(s => signal(s).Selection == Choice.Expand),
            seeds.Count(s => arm(s.Arms).Handoff is { Passed: false }));

        MetricSummary Metric(Func<Outcome, double> mse)
        {
            return new(ForArms(arm => seeds.Average(s => mse(arm(s.Arms)))),
                new(Pair(a => a.PaidCOnly), Pair(a => a.FixedQuadratic), Pair(a => a.FixedExpand), Pair(a => a.Continue)));

            PairSummary Pair(Func<Arms<Outcome>, Outcome> other) =>
                PairSummary.Create(seeds.Select(s => mse(s.Arms.PaidJoint) - mse(other(s.Arms))));
        }

        MeanCosts Costs(Func<Arms<Outcome>, Outcome> arm)
        {
            var costs = seeds.Select(s => arm(s.Arms).Cost).ToArray();
            return new(costs.Average(c => c.ProbeCost), costs.Average(c => c.HandoffCost), costs.Average(c => c.TaskTrainingCost),
                costs.Average(c => c.ActualCost), costs.Average(c => c.Remainder), costs.Average(c => c.TaskUpdates));
        }
    }
}

internal sealed record ProbeRanks(int RankedSeeds, int[] ExcludedSeeds, double? RhoTest, double? RhoValidation);
internal sealed record RankSummary(ProbeRanks ClosedForm, ProbeRanks COnly, ProbeRanks Joint,
    double? RhoJointMinusRhoCOnlyTest, double? RhoJointMinusRhoCOnlyValidation)
{
    internal static RankSummary Create(SeedResult[] seeds)
    {
        var closedForm = Analyze(s => s.ClosedForm);
        var cOnly = Analyze(s => s.COnly);
        var joint = Analyze(s => s.Joint);
        return new(closedForm, cOnly, joint, joint.RhoTest - cOnly.RhoTest, joint.RhoValidation - cOnly.RhoValidation);

        ProbeRanks Analyze(Func<Signals, Signal> signal)
        {
            var excluded = seeds.Where(row => !signal(row.Probes).S.HasValue).Select(row => row.Seed).ToArray();
            var ranked = seeds.Where(row => signal(row.Probes).S.HasValue).ToArray();
            var scores = ranked.Select(row => signal(row.Probes).S.GetValueOrDefault()).ToArray();
            return new(ranked.Length, excluded, Spearman(scores, ranked.Select(row => row.T).ToArray()),
                Spearman(scores, ranked.Select(row => row.V).ToArray()));
        }
    }

    internal static double? Spearman(double[] x, double[] y)
    {
        if (x.Length != y.Length) throw new ArgumentException("Rank vectors must have the same length.");
        if (x.Length < 2) return null;

        var xRanks = AverageRanks(x);
        var yRanks = AverageRanks(y);
        double mean = (x.Length + 1) / 2.0;
        double xx = 0, yy = 0, xy = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double dx = xRanks[i] - mean;
            double dy = yRanks[i] - mean;
            xx += dx * dx;
            yy += dy * dy;
            xy += dx * dy;
        }
        return xx == 0 || yy == 0 ? null : xy / Math.Sqrt(xx * yy);
    }

    private static double[] AverageRanks(double[] values)
    {
        var indices = Enumerable.Range(0, values.Length).OrderBy(i => values[i]).ToArray();
        var ranks = new double[values.Length];
        for (int start = 0; start < indices.Length;)
        {
            int end = start + 1;
            while (end < indices.Length && values[indices[start]] == values[indices[end]]) end++;
            double average = (start + 1 + end) / 2.0;
            for (int i = start; i < end; i++) ranks[indices[i]] = average;
            start = end;
        }
        return ranks;
    }
}
