namespace MathGraph.InteractionProbeRanking;

internal sealed record PairCounts(int Concordant, int Discordant, int TiedOnEitherAxis, double? AgreementRate);
internal sealed record LeaveOneOut(double? MinRho, double? MaxRho, int ValidDeletions);
internal sealed record OutcomeCounts(int TPositive, int TNegative, int TZero);
internal sealed record OldRuleConfusion(OutcomeCounts SelectedQuadratic, OutcomeCounts SelectedExpand);
internal sealed record CheckpointReport(int WarmupUpdates, int RankableCount, int[] ExcludedSeeds,
    double? SpearmanST, double? SpearmanSV, PairCounts TestPairs, LeaveOneOut TestLeaveOneOut,
    OldRuleConfusion OldRuleConfusion, SeedResult[] Seeds);

internal static class Ranking
{
    internal static CheckpointReport Summarize(int updates, SeedResult[] rows)
    {
        var rankable = rows.Where(row => row.S.HasValue).ToArray();
        var scores = rankable.Select(row => row.S.GetValueOrDefault()).ToArray();
        var test = rankable.Select(row => row.T).ToArray();
        var validation = rankable.Select(row => row.V).ToArray();
        return new(updates, rankable.Length, rows.Where(row => !row.S.HasValue).Select(row => row.Seed).ToArray(),
            Spearman(scores, test), Spearman(scores, validation), CountPairs(scores, test), DeleteEach(scores, test),
            new(CountOutcomes(rows, ProbeSelection.Quadratic), CountOutcomes(rows, ProbeSelection.Expand)), rows);
    }

    internal static double? Spearman(double[] x, double[] y)
    {
        if (x.Length < 2)
        {
            return null;
        }

        var rankX = AverageRanks(x);
        var rankY = AverageRanks(y);
        var mean = (x.Length + 1) / 2.0;
        double cross = 0, squareX = 0, squareY = 0;
        for (int i = 0; i < x.Length; i++)
        {
            var dx = rankX[i] - mean;
            var dy = rankY[i] - mean;
            cross += dx * dy;
            squareX += dx * dx;
            squareY += dy * dy;
        }

        return squareX == 0 || squareY == 0 ? null : cross / Math.Sqrt(squareX * squareY);
    }

    internal static PairCounts CountPairs(double[] x, double[] y)
    {
        int concordant = 0, discordant = 0, tied = 0;
        for (int i = 0; i < x.Length; i++)
        {
            for (int j = i + 1; j < x.Length; j++)
            {
                int dx = x[i].CompareTo(x[j]);
                int dy = y[i].CompareTo(y[j]);
                if (dx == 0 || dy == 0)
                {
                    tied++;
                }
                else if (dx == dy)
                {
                    concordant++;
                }
                else
                {
                    discordant++;
                }
            }
        }

        int nonTied = concordant + discordant;
        return new(concordant, discordant, tied, nonTied == 0 ? null : (double)concordant / nonTied);
    }

    internal static LeaveOneOut DeleteEach(double[] scores, double[] test)
    {
        if (scores.Length < 3)
        {
            return new(null, null, 0);
        }

        var x = new double[scores.Length - 1];
        var y = new double[test.Length - 1];
        double? min = null, max = null;
        int valid = 0;
        for (int omitted = 0; omitted < scores.Length; omitted++)
        {
            scores.AsSpan(0, omitted).CopyTo(x);
            scores.AsSpan(omitted + 1).CopyTo(x.AsSpan(omitted));
            test.AsSpan(0, omitted).CopyTo(y);
            test.AsSpan(omitted + 1).CopyTo(y.AsSpan(omitted));
            if (Spearman(x, y) is double rho)
            {
                min = Math.Min(min ?? rho, rho);
                max = Math.Max(max ?? rho, rho);
                valid++;
            }
        }

        return new(min, max, valid);
    }

    private static double[] AverageRanks(double[] values)
    {
        var order = Enumerable.Range(0, values.Length).OrderBy(i => values[i]).ToArray();
        var ranks = new double[values.Length];
        for (int start = 0; start < order.Length;)
        {
            int end = start + 1;
            while (end < order.Length && values[order[end]] == values[order[start]])
            {
                end++;
            }

            double rank = (start + 1 + end) / 2.0;
            for (int i = start; i < end; i++)
            {
                ranks[order[i]] = rank;
            }

            start = end;
        }

        return ranks;
    }

    private static OutcomeCounts CountOutcomes(SeedResult[] rows, ProbeSelection selection)
    {
        int positive = 0, negative = 0, zero = 0;
        foreach (var row in rows)
        {
            if (Archive.Select(row.BaselineMse, row.FittedMse) != selection)
            {
                continue;
            }

            if (row.T > 0) positive++;
            else if (row.T < 0) negative++;
            else zero++;
        }

        return new(positive, negative, zero);
    }
}
