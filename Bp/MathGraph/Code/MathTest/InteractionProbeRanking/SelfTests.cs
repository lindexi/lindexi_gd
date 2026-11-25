using System.Text.Json;
using System.Text.Json.Nodes;

namespace MathGraph.InteractionProbeRanking;

internal static class SelfTests
{
    internal static void Run()
    {
        SpearmanUsesAverageRanks();
        PairsUseBothAxes();
        LeaveOneOutRecomputesRanks();
        OldRuleUsesStrictBounds();
        ArchiveOrderDoesNotChangeResults();
        ArchiveKeepsUnrankableRowsAndTestTies();
        ArchiveKeepsNegativeScores();
        ArchiveRejectsBadInput();
    }

    private static void SpearmanUsesAverageRanks()
    {
        Near(1, Ranking.Spearman([1, 2, 3], [5, 7, 9]), "positive order");
        Near(-1, Ranking.Spearman([1, 2, 3], [9, 7, 5]), "negative order");
        Near(3 / Math.Sqrt(10), Ranking.Spearman([1, 2, 2, 4], [1, 2, 3, 4]), "known average ranks");
        Equal<double?>(null, Ranking.Spearman([1, 1, 1], [1, 2, 3]), "constant first axis");
        Equal<double?>(null, Ranking.Spearman([1, 2, 3], [1, 1, 1]), "constant second axis");
        Equal<double?>(null, Ranking.Spearman([1], [1]), "single row");
        Equal<double?>(null, Ranking.Spearman([], []), "empty group");
    }

    private static void PairsUseBothAxes()
    {
        Equal(new PairCounts(2, 2, 2, 0.5), Ranking.CountPairs([1, 1, 2, 3], [2, 3, 1, 3]), "pair signs");
        Equal(new PairCounts(0, 0, 1, null), Ranking.CountPairs([1, 1], [2, 2]), "a double tie is one pair");
        Equal(new PairCounts(0, 0, 0, null), Ranking.CountPairs([], []), "no pairs");
    }

    private static void LeaveOneOutRecomputesRanks()
    {
        Equal(new LeaveOneOut(0.5, 1, 4), Ranking.DeleteEach([1, 2, 3, 4], [1, 3, 2, 4]), "reranked deletion range");
        Equal(new LeaveOneOut(1, 1, 2), Ranking.DeleteEach([1, 1, 2], [1, 2, 3]), "constant deletion excluded");
        Equal(new LeaveOneOut(null, null, 0), Ranking.DeleteEach([1, 2], [1, 2]), "no valid deletions");
    }

    private static void OldRuleUsesStrictBounds()
    {
        Equal(ProbeSelection.Expand, Archive.Select(Archive.BaselineMseFloor, 0), "strict baseline floor");
        Equal(ProbeSelection.Quadratic, Archive.Select(Math.BitIncrement(Archive.BaselineMseFloor), 0), "above baseline floor");
        Equal(ProbeSelection.Expand, Archive.Select(1, Archive.OldFittedMseRatio), "strict fit ratio");
        Equal(ProbeSelection.Quadratic, Archive.Select(1, Math.BitDecrement(Archive.OldFittedMseRatio)), "below fit ratio");
    }

    private static void ArchiveOrderDoesNotChangeResults()
    {
        var ordered = Analyze(CreateArchive());
        var reversed = Analyze(CreateArchive(reverse: true));
        Equal(JsonSerializer.Serialize(ordered.Checkpoints), JsonSerializer.Serialize(reversed.Checkpoints),
            "checkpoints and seeds canonicalized");
        Equal(false, ordered.Input.Sha256 == reversed.Input.Sha256, "hash covers raw input order");
        Equal(64, reversed.Checkpoints[0].WarmupUpdates, "first checkpoint");
        Equal(827, reversed.Checkpoints[0].Seeds[0].Seed, "first seed");
    }

    private static void ArchiveKeepsUnrankableRowsAndTestTies()
    {
        var data = CreateArchive();
        var first = Rows(data)[0]!;
        first["probe"]!["baselineMse"] = 0;
        first["probe"]!["selection"] = "Expand";
        first["alwaysExpand"]!["testMse"] = 1;
        var second = Rows(data)[1]!;
        second["probe"]!["baselineMse"] = Archive.BaselineMseFloor;
        second["probe"]!["selection"] = "Expand";
        second["alwaysExpand"]!["testMse"] = 0.5;

        var result = Analyze(data).Checkpoints[0];
        Equal(16, result.Seeds.Length, "unrankable input rows retained");
        Equal("827,829", string.Join(',', result.ExcludedSeeds), "excluded seeds");
        Equal(14, result.RankableCount, "rankable count");
        Equal<double?>(null, result.Seeds[0].S, "zero baseline score");
        Equal<double?>(null, result.Seeds[1].S, "baseline floor score");
        Equal<double?>(null, result.SpearmanST, "constant archive scores");
        Equal<double?>(null, result.SpearmanSV, "constant validation ranks");
        Equal(new PairCounts(0, 0, 91, null), result.TestPairs, "unrankable rows excluded from pairs");
        Equal(new LeaveOneOut(null, null, 0), result.TestLeaveOneOut, "unrankable rows excluded from deletions");
        Equal(0.5, result.Seeds[2].S, "relative probe improvement");
        Equal(1d, result.Seeds[2].T, "positive test sign");
        Equal(-1d, result.Seeds[2].V, "negative validation sign");
        Equal(new OldRuleConfusion(new(14, 0, 0), new(0, 1, 1)), result.OldRuleConfusion,
            "classification includes unrankable rows and separates test ties");
    }

    private static void ArchiveKeepsNegativeScores()
    {
        var data = CreateArchive();
        var probe = Rows(data)[0]!["probe"]!;
        probe["fittedMse"] = 2;
        probe["selection"] = "Expand";
        Equal(-1d, Analyze(data).Checkpoints[0].Seeds[0].S, "negative probe improvement");
    }

    private static void ArchiveRejectsBadInput()
    {
        Reject("""{"checkpoints":[],"checkpoints":[]} """u8.ToArray(), "repeated field 'checkpoints'");
        Reject(data => Rows(data).RemoveAt(0), "missing seed 827");
        Reject(data => Rows(data)[1]!["seed"] = 827, "repeated seed 827");
        Reject(data => Rows(data)[0]!["seed"] = 900, "unexpected or repeated seed 900");
        Reject(data => data["checkpoints"]!.AsArray().RemoveAt(1), "Missing checkpoint 256");
        Reject(data => data["checkpoints"]![1]!["warmupUpdates"] = 64, "repeated checkpoint 64");
        Reject(data => Rows(data)[0]!["probe"]!["selection"] = "Expand", "probe.selection must be Quadratic");
        Reject(data => Rows(data)[0]!["probe"]!["baselineMse"] = -1, "baselineMse");
        Reject(data => Rows(data)[0]!["probe"]!["fittedMse"] = JsonNode.Parse("1e999"), "fittedMse");
        Reject(data => Rows(data)[0]!["fixedQuadratic"]!["testMse"] = -1, "testMse");
        Reject(data => Rows(data)[0]!["alwaysExpand"]!["validationMse"] = "NaN", "validationMse");
    }

    private static JsonObject CreateArchive(bool reverse = false)
    {
        var updates = Archive.ExpectedCheckpoints.ToArray();
        var seeds = Archive.ExpectedSeeds.ToArray();
        if (reverse)
        {
            Array.Reverse(updates);
            Array.Reverse(seeds);
        }

        return JsonSerializer.SerializeToNode(new
        {
            checkpoints = updates.Select(warmupUpdates => new
            {
                warmupUpdates,
                seeds = seeds.Select(seed => new
                {
                    seed,
                    probe = new { baselineMse = 1, fittedMse = 0.5, selection = "Quadratic" },
                    fixedQuadratic = new { validationMse = 2, testMse = 1 },
                    alwaysExpand = new { validationMse = 1, testMse = 2 }
                })
            })
        })?.AsObject() ?? throw new InvalidOperationException("Could not create synthetic archive.");
    }

    private static JsonArray Rows(JsonObject data) => data["checkpoints"]![0]!["seeds"]!.AsArray();

    private static RankingReport Analyze(JsonObject data) =>
        Archive.Analyze(JsonSerializer.SerializeToUtf8Bytes(data), "synthetic.json");

    private static void Reject(Action<JsonObject> alter, string expectedMessage)
    {
        var data = CreateArchive();
        alter(data);
        Reject(JsonSerializer.SerializeToUtf8Bytes(data), expectedMessage);
    }

    private static void Reject(byte[] bytes, string expectedMessage)
    {
        try
        {
            Archive.Analyze(bytes, "invalid.json");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains(expectedMessage, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException($"Expected rejection containing: {expectedMessage}");
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{label}: expected {expected}, got {actual}.");
        }
    }

    private static void Near(double expected, double? actual, string label)
    {
        if (actual is not double value || !double.IsFinite(value) || Math.Abs(expected - value) > 1e-12)
        {
            throw new InvalidOperationException($"{label}: expected {expected}, got {actual}.");
        }
    }
}
