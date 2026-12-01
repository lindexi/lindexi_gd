namespace MathGraph.RidgeIncrementalProbe;

internal sealed record HandoffCost(long TraceCost, int LocalUpdates, long LocalTrainingCost, long CalibrationCost)
{
    public long Total => TraceCost + LocalTrainingCost + CalibrationCost;
}

internal sealed record Handoff(double[] PortRmse, bool Passed, HandoffCost Cost);
internal sealed record ArmCost(long Limit, long ProbeCost, long HandoffCost, int Parameters, int TaskUpdates, long UnitCost)
{
    public long TaskTrainingCost => TaskUpdates * UnitCost;
    public long ActualCost => ProbeCost + HandoffCost + TaskTrainingCost;
    public long Remainder => Limit - ActualCost;
}

internal sealed record Outcome(Choice Selection, Deployment Deployment, Handoff? Handoff, ArmCost Cost, double ValidationMse, double TestMse);
internal sealed record Arms<T>(T Continue, T FixedQuadratic, T FixedExpand, T SingleTotal, T Incremental, T EqualCostTotal)
{
    internal Arms<TResult> Map<TResult>(Func<T, TResult> select) =>
        new(select(Continue), select(FixedQuadratic), select(FixedExpand), select(SingleTotal), select(Incremental), select(EqualCostTotal));
}

internal sealed record SeedResult(int Seed, Signals Probes, Arms<Outcome> Arms)
{
    public double T => Arms.FixedExpand.TestMse - Arms.FixedQuadratic.TestMse;
    public double V => Arms.FixedExpand.ValidationMse - Arms.FixedQuadratic.ValidationMse;
}

internal sealed record SelectionCounts(int Continue, int Quadratic, int Expand, int PaidFallbacks);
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

internal sealed record IncrementalComparisons(PairSummary VsEqualCostTotal, PairSummary VsSingleTotal,
    PairSummary VsContinue, PairSummary VsFixedQuadratic, PairSummary VsFixedExpand);
internal sealed record MetricSummary(Arms<double> MeanMse, IncrementalComparisons PairedIncremental);

internal sealed record CheckpointReport(int WarmupUpdates, int SeedCount, RankSummary Ranking, Arms<SelectionCounts> Selections,
    MetricSummary Test, MetricSummary Validation, SeedResult[] Seeds)
{
    internal static CheckpointReport Create(int warmup, SeedResult[] seeds)
    {
        Arms<Outcome[]> byArm = new(Outcomes(a => a.Continue), Outcomes(a => a.FixedQuadratic), Outcomes(a => a.FixedExpand),
            Outcomes(a => a.SingleTotal), Outcomes(a => a.Incremental), Outcomes(a => a.EqualCostTotal));
        return new(warmup, seeds.Length, RankSummary.Create(seeds), byArm.Map(Count),
            Metric(o => o.TestMse), Metric(o => o.ValidationMse), seeds);

        Outcome[] Outcomes(Func<Arms<Outcome>, Outcome> select) => seeds.Select(s => select(s.Arms)).ToArray();

        static SelectionCounts Count(Outcome[] arm) => new(arm.Count(o => o.Selection == Choice.Continue),
            arm.Count(o => o.Selection == Choice.Quadratic), arm.Count(o => o.Selection == Choice.Expand),
            arm.Count(o => o.Handoff is { Passed: false }));

        MetricSummary Metric(Func<Outcome, double> mse)
        {
            var incremental = byArm.Incremental.Select(mse).ToArray();
            return new(byArm.Map(arm => arm.Average(mse)), new(Pair(byArm.EqualCostTotal), Pair(byArm.SingleTotal),
                Pair(byArm.Continue), Pair(byArm.FixedQuadratic), Pair(byArm.FixedExpand)));

            PairSummary Pair(Outcome[] other) => PairSummary.Create(incremental.Zip(other, (i, o) => i - mse(o)));
        }
    }
}

internal sealed record Correlations(double? RhoT, double? RhoV);
internal sealed record SeedRanks(int Seed, double S, double I, double A, double T, double V);
internal sealed record RankSummary(int RankedCount, int ExcludedCount, int[] ExcludedSeeds, SeedRanks[] AverageRanks,
    Correlations S, Correlations I, Correlations A, double? RhoIMinusRhoST, double? RhoIMinusRhoSV)
{
    internal static RankSummary Create(SeedResult[] seeds)
    {
        var excluded = seeds.Where(row => !row.Probes.I.HasValue).Select(row => row.Seed).ToArray();
        var ranked = seeds.Where(row => row.Probes.I.HasValue).ToArray();
        var s = Ranks(ranked.Select(row => row.Probes.S.GetValueOrDefault()).ToArray());
        var i = Ranks(ranked.Select(row => row.Probes.I.GetValueOrDefault()).ToArray());
        var a = Ranks(ranked.Select(row => row.Probes.A.GetValueOrDefault()).ToArray());
        var t = Ranks(ranked.Select(row => row.T).ToArray());
        var v = Ranks(ranked.Select(row => row.V).ToArray());
        var sr = Correlate(s);
        var ir = Correlate(i);
        return new(ranked.Length, excluded.Length, excluded, Enumerable.Range(0, ranked.Length)
                .Select(n => new SeedRanks(ranked[n].Seed, s[n], i[n], a[n], t[n], v[n])).ToArray(),
            sr, ir, Correlate(a), ir.RhoT - sr.RhoT, ir.RhoV - sr.RhoV);

        Correlations Correlate(double[] scores) => new(RankCorrelation(scores, t), RankCorrelation(scores, v));
    }

    internal static double? RankCorrelation(double[] x, double[] y)
    {
        if (x.Length != y.Length) throw new ArgumentException("Rank vectors must have the same length.");
        if (x.Length < 2) return null;

        double mean = (x.Length + 1) / 2.0;
        double xx = 0, yy = 0, xy = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double dx = x[i] - mean;
            double dy = y[i] - mean;
            xx += dx * dx;
            yy += dy * dy;
            xy += dx * dy;
        }
        return xx == 0 || yy == 0 ? null : xy / Math.Sqrt(xx * yy);
    }

    internal static double[] Ranks(double[] values)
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
