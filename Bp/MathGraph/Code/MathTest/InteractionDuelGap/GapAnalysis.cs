using System.Text.Json;
using System.Text.Json.Serialization;

namespace MathGraph.InteractionDuelGap;

internal sealed record Gap(
    [property: JsonPropertyName("Q")] double Q, [property: JsonPropertyName("X")] double X,
    [property: JsonPropertyName("D")] double D, [property: JsonPropertyName("P")] double P,
    [property: JsonPropertyName("O")] double O, [property: JsonPropertyName("K")] double K,
    [property: JsonPropertyName("R")] double R, [property: JsonPropertyName("G")] double G);
internal sealed record SeedGap(int Seed, Decision Group, bool HandoffPassed, double PortRmse,
    double? ExpansionPilotMse, double? OperatorPilotMse, bool DecisionTie, bool FixedExpansionFellBack,
    string SelectedAction, DeploymentCost SelectedFixed, DeploymentCost Duel, Gap Test, Gap Validation);
internal sealed record Statistic(double Sum, double? Mean, double? Median, double ContributionToCheckpointMean);
internal sealed record Summary(int N,
    [property: JsonPropertyName("K")] Statistic K, [property: JsonPropertyName("R")] Statistic R,
    [property: JsonPropertyName("G")] Statistic G, int KNegative, int KZero, int KPositive,
    int RPositive, int RZero, int FixedActionTies);
internal sealed record BySplit(Summary Test, Summary Validation);
internal sealed record GroupSummary(Decision Group, Summary Test, Summary Validation);
internal sealed record ArchiveTestCheck(PairSummary DuelMinusFixedOperator, PairSummary DuelMinusFixedExpansion);
internal sealed record CheckpointGap(int WarmupUpdates, SeedGap[] Seeds, BySplit Overall, GroupSummary[] Groups, ArchiveTestCheck ArchiveTestCheck);

internal static class GapAnalysis
{
    internal static CheckpointGap Analyze(Checkpoint checkpoint)
    {
        var rows = checkpoint.Seeds.OrderBy(seed => seed.Seed).Select(ToGap).ToArray();
        var overall = new BySplit(Summarize(rows.Select(row => row.Test)), Summarize(rows.Select(row => row.Validation)));
        var groups = Enum.GetValues<Decision>().Select(decision =>
        {
            var group = rows.Where(row => row.Group == decision).ToArray();
            return new GroupSummary(decision, Summarize(group.Select(row => row.Test)), Summarize(group.Select(row => row.Validation)));
        }).ToArray();
        CheckPartition(overall.Test, groups.Select(x => x.Test).ToArray());
        CheckPartition(overall.Validation, groups.Select(x => x.Validation).ToArray());
        var test = new ArchiveTestCheck(
            CheckPair(checkpoint.WarmupUpdates, "D-Q", checkpoint.DuelMinusFixedOperator, rows.Select(row => row.Test.D - row.Test.Q)),
            CheckPair(checkpoint.WarmupUpdates, "D-X", checkpoint.DuelMinusFixedExpansion, rows.Select(row => row.Test.D - row.Test.X)));
        return new(checkpoint.WarmupUpdates, rows, overall, groups, test);
    }

    private static SeedGap ToGap(SeedRow row)
    {
        var expansion = row.Decision == Decision.QualifiedSelectedExpansion;
        var selected = expansion ? row.FixedExpansion : row.FixedOperator;
        return new(row.Seed, row.Decision, row.HandoffPassed, row.PortRmse, row.ExpansionPilotMse, row.OperatorPilotMse,
            row.DecisionTie, row.FixedExpansion.Ledger.Deployment == "Root", expansion ? "Expansion" : "Operator",
            selected.Ledger, row.Duel.Ledger,
            Decompose(row.FixedOperator.TestMse, row.FixedExpansion.TestMse, row.Duel.TestMse, expansion),
            Decompose(row.FixedOperator.ValidationMse, row.FixedExpansion.ValidationMse, row.Duel.ValidationMse, expansion));
    }

    internal static Gap Decompose(double q, double x, double d, bool expansion)
    {
        var p = expansion ? x : q;
        var o = Math.Min(q, x);
        var k = d - p;
        var r = p - o;
        var g = d - o;
        CheckIdentity(k, r, g);
        return new(q, x, d, p, o, k, r, g);
    }

    internal static void CheckIdentity(double k, double r, double g)
    {
        if (r < 0 || !Close(g, k + r, Math.Max(Math.Abs(k), r)))
            throw new JsonException("Row identity G = K + R or nonnegativity of R failed.");
    }

    private static Summary Summarize(IEnumerable<Gap> values)
    {
        var rows = values.ToArray();
        var k = rows.Select(row => row.K).Order().ToArray();
        var r = rows.Select(row => row.R).Order().ToArray();
        var g = rows.Select(row => row.G).Order().ToArray();
        return new(rows.Length, Stats(k), Stats(r), Stats(g), k.Count(x => x < 0), k.Count(x => x == 0), k.Count(x => x > 0),
            r.Count(x => x > 0), r.Count(x => x == 0), rows.Count(row => row.Q == row.X));
    }

    private static Statistic Stats(double[] sorted)
    {
        if (sorted.Length == 0) return new(0, null, null, 0);
        var sum = sorted.Sum();
        if (!double.IsFinite(sum)) throw new JsonException("Nonfinite aggregate.");
        return new(sum, sum / sorted.Length, Median(sorted), sum / Archive.SeedCount);
    }

    private static double Median(double[] sorted)
    {
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? sorted[mid - 1] / 2 + sorted[mid] / 2 : sorted[mid];
    }

    private static void CheckPartition(Summary overall, Summary[] groups)
    {
        if (overall.N != Archive.SeedCount || overall.N != groups.Sum(group => group.N))
            throw new JsonException("Groups do not partition the checkpoint seeds.");
        foreach (var select in new Func<Summary, Statistic>[] { s => s.K, s => s.R, s => s.G })
        {
            var all = select(overall);
            var parts = groups.Select(select).ToArray();
            var scale = parts.Max(part => Math.Abs(part.Sum));
            for (var i = 0; i < parts.Length; i++)
                if (!Close(parts[i].ContributionToCheckpointMean, (parts[i].Mean ?? 0) * groups[i].N / Archive.SeedCount))
                    throw new JsonException("A group's mean and weighted contribution disagree.");
            if (all.Mean is not double mean || !Close(mean, parts.Sum(x => x.ContributionToCheckpointMean), scale)
                || !Close(all.Sum, parts.Sum(x => x.Sum), scale))
                throw new JsonException("Group contributions do not reproduce the checkpoint mean and sum.");
        }
    }

    private static PairSummary CheckPair(int warmup, string label, PairSummary archived, IEnumerable<double> differences)
    {
        var sorted = differences.Order().ToArray();
        var actual = new PairSummary(sorted.Length, sorted.Average(), Median(sorted), sorted.Count(x => x < 0),
            sorted.Count(x => x == 0), sorted.Count(x => x > 0));
        if (archived.Pairs != actual.Pairs || archived.Wins != actual.Wins || archived.Ties != actual.Ties
            || archived.Losses != actual.Losses || !Close(archived.MeanDifference, actual.MeanDifference)
            || !Close(archived.MedianDifference, actual.MedianDifference))
            throw new JsonException($"Checkpoint {warmup}: archive test comparison {label} disagrees with seed rows.");
        return actual;
    }

    private static bool Close(double a, double b, double scale = 0) => double.IsFinite(a) && double.IsFinite(b)
        && Math.Abs(a - b) <= 1e-12 * Math.Max(1, Math.Max(scale, Math.Max(Math.Abs(a), Math.Abs(b))));
}
