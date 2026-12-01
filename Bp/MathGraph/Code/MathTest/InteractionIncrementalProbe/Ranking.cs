namespace MathGraph.InteractionIncrementalProbe;

internal static class Ranking
{
    internal static double? Spearman(double[] x, double[] y)
    {
        if (x.Length != y.Length) throw new ArgumentException("Ranks require paired observations.", nameof(y));
        if (x.Length < 2) return null;
        var rx = Ranks(x);
        var ry = Ranks(y);
        double mean = (x.Length + 1) / 2.0;
        double cross = 0, xx = 0, yy = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double dx = rx[i] - mean, dy = ry[i] - mean;
            cross += dx * dy;
            xx += dx * dx;
            yy += dy * dy;
        }
        return xx == 0 || yy == 0 ? null : cross / Math.Sqrt(xx * yy);
    }

    private static double[] Ranks(double[] values)
    {
        var sorted = Enumerable.Range(0, values.Length).OrderBy(i => values[i]).ToArray();
        var ranks = new double[values.Length];
        for (int first = 0; first < sorted.Length;)
        {
            int end = first + 1;
            while (end < sorted.Length && values[sorted[end]] == values[sorted[first]]) end++;
            double rank = (first + 1 + end) / 2.0;
            for (int i = first; i < end; i++) ranks[sorted[i]] = rank;
            first = end;
        }
        return ranks;
    }
}
