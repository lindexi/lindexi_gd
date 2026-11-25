using System.Text.Json;

namespace MathGraph.RidgeDuelGap;

internal sealed record Loss(double Q, double X, double D, double P, double O, double K, double R, double G)
{
    internal static Loss Measure(double q, double x, double d, bool selectedExpansion)
    {
        double p = selectedExpansion ? x : q;
        double o = Math.Min(q, x);
        var result = new Loss(q, x, d, p, o, d - p, p - o, d - o);
        Archive.Require(result.R >= 0, "R must be nonnegative.");
        GapAnalysis.CheckClose(result.G, result.K + result.R, "Seed G = K + R");
        return result;
    }
}

internal sealed record Row(int Seed, string DuelSelection, string Group, string SelectedFixedStrategy, bool HandoffPassed,
    double PortRmse, bool FixedExpansionFellBackToRoot, Pilot? Pilot, Deployment FixedOperatorDeployment,
    Deployment FixedExpansionDeployment, Deployment SelectedFixedDeployment, Deployment DuelDeployment, Loss Test, Loss DiagnosticValidation)
{
    internal static Row Measure(Seed seed)
    {
        bool expansion = seed.Decision == Archive.ExpansionWon;
        string group = seed.Decision switch
        {
            Archive.Forced => GapAnalysis.ForcedGroup,
            Archive.ExpansionWon => GapAnalysis.ExpansionGroup,
            Archive.OperatorWon or Archive.OperatorTie => GapAnalysis.OperatorGroup,
            _ => throw new InvalidDataException($"Unknown decision: {seed.Decision}.")
        };
        return new(seed.Number, seed.Decision, group, expansion ? "fixedExpansion" : "fixedOperator", seed.HandoffPassed,
            seed.PortRmse, seed.FixedExpansion.Deployment.Model == "root", seed.Pilot, seed.FixedOperator.Deployment,
            seed.FixedExpansion.Deployment, (expansion ? seed.FixedExpansion : seed.FixedOperator).Deployment, seed.Duel.Deployment,
            Loss.Measure(seed.FixedOperator.Test, seed.FixedExpansion.Test, seed.Duel.Test, expansion),
            Loss.Measure(seed.FixedOperator.Validation, seed.FixedExpansion.Validation, seed.Duel.Validation, expansion));
    }
}

internal sealed record Component(double Sum, double? Mean, double? Median, double ContributionToCheckpointMean);
internal sealed record Summary(string Group, int N, Component K, Component R, Component G,
    int KNegative, int KZero, int KPositive, int RPositive, int RZero, int FixedActionTies);
internal sealed record Partition(Summary All, Summary[] Groups, PilotComparisonCounts PilotComparison);
internal sealed record PilotComparisonCounts(int Compared, int SelectedLower, int SelectedHigher, int FixedActionTies);
internal sealed record PairedCheck(double RecomputedFromRows, double ArchivedPairedMean, double ArchivedMeanMseDifference);
internal sealed record TestCrossCheck(double AbsoluteTolerance, PairedCheck DuelMinusFixedOperator, PairedCheck DuelMinusFixedExpansion);
internal sealed record Checkpoint(int WarmupUpdates, Row[] Seeds, Partition Test, Partition DiagnosticValidation, TestCrossCheck TestCrossCheck);

internal static class GapAnalysis
{
    internal const string ForcedGroup = "forcedOperator";
    internal const string OperatorGroup = "qualifiedSelectedOperator";
    internal const string ExpansionGroup = "qualifiedSelectedExpansion";
    internal const double AbsoluteTolerance = 1e-12;

    internal static Checkpoint Summarize(int warmup, Seed[] seeds, JsonElement checkpoint)
    {
        var rows = seeds.Select(Row.Measure).ToArray();
        var test = PartitionRows(rows, row => row.Test);
        var validation = PartitionRows(rows, row => row.DiagnosticValidation);
        var agreement = checkpoint.GetProperty("pilotAgreementDescriptive");
        Archive.Expect(agreement, "compared", test.PilotComparison.Compared);
        Archive.Expect(agreement, "selectedLower", test.PilotComparison.SelectedLower);
        Archive.Expect(agreement, "selectedHigher", test.PilotComparison.SelectedHigher);
        Archive.Expect(agreement, "fixedTestTies", test.PilotComparison.FixedActionTies);
        var publishedTest = checkpoint.GetProperty("test");
        var means = publishedTest.GetProperty("meanMse");
        double duelMean = Archive.Mse(means.GetProperty("duel"));
        var paired = publishedTest.GetProperty("paired");
        return new(warmup, rows, test, validation, new(AbsoluteTolerance,
            CheckPaired(rows.Select(row => row.Test.D - row.Test.Q), paired.GetProperty("duelMinusFixedOperator"),
                duelMean - Archive.Mse(means.GetProperty("fixedOperator"))),
            CheckPaired(rows.Select(row => row.Test.D - row.Test.X), paired.GetProperty("duelMinusFixedExpansion"),
                duelMean - Archive.Mse(means.GetProperty("fixedExpansion")))));
    }

    private static PairedCheck CheckPaired(IEnumerable<double> differences, JsonElement paired, double archivedMeanDifference)
    {
        double recomputed = differences.Average();
        double published = paired.GetProperty("meanDifference").GetDouble();
        Archive.Expect(paired, "pairs", Archive.SeedCount);
        CheckClose(recomputed, published, "Raw vs archived test paired mean");
        CheckClose(recomputed, archivedMeanDifference, "Raw vs difference of archived test means");
        return new(recomputed, published, archivedMeanDifference);
    }

    internal static Partition PartitionRows(Row[] rows, Func<Row, Loss> loss)
    {
        int n = Archive.SeedCount;
        Archive.Require(rows.Length == n, "A checkpoint partition must have all 16 seeds.");
        var all = SummarizeGroup("all", rows.Select(loss).ToArray(), n);
        var groups = new[] { ForcedGroup, OperatorGroup, ExpansionGroup }.Select(group =>
            SummarizeGroup(group, rows.Where(row => row.Group == group).Select(loss).ToArray(), n)).ToArray();
        Archive.Require(groups.Sum(group => group.N) == n, "Group counts do not partition the checkpoint.");
        CheckComponents(all.K, groups.Select(group => group.K));
        CheckComponents(all.R, groups.Select(group => group.R));
        CheckComponents(all.G, groups.Select(group => group.G));
        Archive.Require(groups.Sum(group => group.KNegative) == all.KNegative && groups.Sum(group => group.KZero) == all.KZero
            && groups.Sum(group => group.KPositive) == all.KPositive && groups.Sum(group => group.RPositive) == all.RPositive
            && groups.Sum(group => group.RZero) == all.RZero && groups.Sum(group => group.FixedActionTies) == all.FixedActionTies,
            "Group sign/tie counts do not reconcile.");
        var compared = rows.Where(row => row.Pilot is not null).Select(loss).ToArray();
        int higher = compared.Count(value => value.R > 0);
        int ties = compared.Count(value => value.Q == value.X);
        var qualified = groups.Where(group => group.Group != ForcedGroup).ToArray();
        Archive.Require(compared.Length == qualified.Sum(group => group.N) && higher == qualified.Sum(group => group.RPositive)
            && ties == qualified.Sum(group => group.FixedActionTies), "Pilot comparisons must exclude forced decisions.");
        return new(all, groups, new(compared.Length, compared.Length - higher - ties, higher, ties));
    }

    private static Summary SummarizeGroup(string group, Loss[] rows, int checkpointN)
    {
        var k = SummarizeComponent(rows.Select(row => row.K), checkpointN);
        var r = SummarizeComponent(rows.Select(row => row.R), checkpointN);
        var g = SummarizeComponent(rows.Select(row => row.G), checkpointN);
        CheckClose(g.Sum, k.Sum + r.Sum, $"{group}: summed G = K + R");
        return new(group, rows.Length, k, r, g, rows.Count(row => row.K < 0), rows.Count(row => row.K == 0),
            rows.Count(row => row.K > 0), rows.Count(row => row.R > 0), rows.Count(row => row.R == 0), rows.Count(row => row.Q == row.X));
    }

    private static Component SummarizeComponent(IEnumerable<double> values, int checkpointN)
    {
        var ordered = values.Order().ToArray();
        int n = ordered.Length;
        if (n == 0) return new(0, null, null, 0);
        int mid = n / 2;
        double sum = ordered.Sum();
        double median = n % 2 == 0 ? ordered[mid - 1] / 2 + ordered[mid] / 2 : ordered[mid];
        return new(sum, sum / n, median, sum / checkpointN);
    }

    private static void CheckComponents(Component all, IEnumerable<Component> groups)
    {
        var components = groups.ToArray();
        CheckClose(all.Sum, components.Sum(component => component.Sum), "Group sums = checkpoint sum");
        CheckClose(all.Mean.GetValueOrDefault(), components.Sum(component => component.ContributionToCheckpointMean),
            "Group contributions = checkpoint mean");
    }

    internal static void CheckClose(double left, double right, string context) =>
        Archive.Require(double.IsFinite(left) && double.IsFinite(right) && Math.Abs(left - right) <= AbsoluteTolerance,
            $"{context}: {left:G17} vs {right:G17} (absolute tolerance {AbsoluteTolerance:G17}).");
}
