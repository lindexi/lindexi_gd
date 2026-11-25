namespace MathGraph.RidgeProbeRanking;

internal sealed record Correlation(double? Rho, string? UndefinedReason);
internal sealed record PairCounts(int Total, int Concordant, int Discordant, int Tied, double? NonTiedAgreement);
internal sealed record LeaveOneOut(double? MinimumRho, double? MaximumRho, int ValidDeletions);
internal sealed record WinnerCounts(int QuadraticWins, int ExpandWins, int Ties);
internal sealed record SelectionTable(WinnerCounts SelectedQuadratic, WinnerCounts SelectedExpand);
internal sealed record CheckpointRanking(int WarmupUpdates, int SeedCount, int RankedSeedCount, int ExcludedSeedCount,
    int[] ExcludedSeeds, int FixedExpandPaidFallbackCount, Correlation SpearmanTest, PairCounts TestPairs,
    Correlation SpearmanValidation, LeaveOneOut LeaveOneOutTest, SelectionTable SelectionByTestWinner, SeedRow[] Seeds);

internal static class Ranking
{
    internal static CheckpointRanking Analyze(ActionCheckpoint checkpoint)
    {
        var rows = checkpoint.Seeds;
        var excluded = rows.Where(row => !row.S.HasValue).Select(row => row.Seed).ToArray();
        var ranked = rows.Where(row => row.S.HasValue).ToArray();
        var scores = ranked.Select(row => row.S.GetValueOrDefault()).ToArray();
        var test = ranked.Select(row => row.T).ToArray();
        var validation = ranked.Select(row => row.V).ToArray();
        return new(checkpoint.WarmupUpdates, rows.Length, ranked.Length, excluded.Length, excluded,
            rows.Count(row => row.FixedExpandPaidFallback), Spearman(scores, test), CountPairs(scores, test),
            Spearman(scores, validation), DeleteOneAtATime(scores, test),
            new(CountWinners(rows, ActionArchive.Quadratic), CountWinners(rows, ActionArchive.Expand)), rows);
    }

    internal static Correlation Spearman(double[] x, double[] y)
    {
        if (x.Length < 2)
            return new(null, "insufficientSamples");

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

        if (xx == 0 && yy == 0)
            return new(null, "constantScoreAndOutcome");
        if (xx == 0)
            return new(null, "constantScore");
        if (yy == 0)
            return new(null, "constantOutcome");
        return new(xy / Math.Sqrt(xx * yy), null);
    }

    private static double[] AverageRanks(double[] values)
    {
        var indices = Enumerable.Range(0, values.Length).OrderBy(i => values[i]).ToArray();
        var ranks = new double[values.Length];
        for (int start = 0; start < indices.Length;)
        {
            int end = start + 1;
            while (end < indices.Length && values[indices[start]] == values[indices[end]])
                end++;

            double average = (start + 1 + end) / 2.0;
            for (int i = start; i < end; i++)
                ranks[indices[i]] = average;
            start = end;
        }
        return ranks;
    }

    internal static PairCounts CountPairs(double[] x, double[] y)
    {
        int concordant = 0, discordant = 0, tied = 0;
        for (int i = 0; i < x.Length; i++)
        for (int j = i + 1; j < x.Length; j++)
        {
            int sx = x[i].CompareTo(x[j]);
            int sy = y[i].CompareTo(y[j]);
            if (sx == 0 || sy == 0)
                tied++;
            else if (sx == sy)
                concordant++;
            else
                discordant++;
        }
        int nonTied = concordant + discordant;
        return new(nonTied + tied, concordant, discordant, tied,
            nonTied > 0 ? concordant / (double)nonTied : null);
    }

    internal static LeaveOneOut DeleteOneAtATime(double[] x, double[] y)
    {
        var valid = new List<double>();
        for (int omitted = 0; omitted < x.Length; omitted++)
        {
            var reducedX = x.Where((_, i) => i != omitted).ToArray();
            var reducedY = y.Where((_, i) => i != omitted).ToArray();
            if (Spearman(reducedX, reducedY).Rho is double rho)
                valid.Add(rho);
        }
        return valid.Count == 0 ? new(null, null, 0) : new(valid.Min(), valid.Max(), valid.Count);
    }

    private static WinnerCounts CountWinners(SeedRow[] rows, string selection)
    {
        var selected = rows.Where(row => row.Selection == selection).ToArray();
        return new(selected.Count(row => row.T > 0), selected.Count(row => row.T < 0), selected.Count(row => row.T == 0));
    }
}
