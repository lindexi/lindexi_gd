using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MathGraph.RidgeProbeRanking;

internal static class SelfTests
{
    internal static void Run()
    {
        double[] ascending = [1, 2, 3, 4];
        double[] descending = [4, 3, 2, 1];
        Equal(1.0, Ranking.Spearman(ascending, ascending).Rho, "positive rank order");
        Equal(-1.0, Ranking.Spearman(ascending, descending).Rho, "negative rank order");
        Equal(new PairCounts(6, 0, 6, 0, 0), Ranking.CountPairs(ascending, descending), "discordant pairs");
        Equal(5.0 / 6, Ranking.Spearman([1, 1, 2, 3], [1, 2, 2, 3]).Rho, "hand-calculated average ranks");
        Equal(new PairCounts(6, 4, 0, 2, 1), Ranking.CountPairs([1, 1, 2, 3], [1, 2, 2, 3]), "ties on either axis");
        Equal(new Correlation(null, "insufficientSamples"), Ranking.Spearman([1], [2]), "insufficient sample");
        Equal(new Correlation(null, "constantScoreAndOutcome"), Ranking.Spearman([0, 0], [0, 0]), "neutral constants");
        Equal(new Correlation(null, "constantScore"), Ranking.Spearman([0, 0], [1, 2]), "constant score");
        Equal(new Correlation(null, "constantOutcome"), Ranking.Spearman([1, 2], [0, 0]), "constant outcome");
        Equal(new PairCounts(1, 0, 0, 1, null), Ranking.CountPairs([1, 2], [0, 0]), "no non-tied pairs");
        Equal(new LeaveOneOut(0.5, 1, 4), Ranking.DeleteOneAtATime(ascending, [1, 3, 2, 4]), "rerank after deleting");
        Equal(new LeaveOneOut(1, 1, 2), Ranking.DeleteOneAtATime([1, 1, 2], [1, 2, 3]), "skip constant deletions");
        Equal(new LeaveOneOut(null, null, 0), Ranking.DeleteOneAtATime([1, 2], [1, 2]), "no valid deletions");

        double boundary = ActionArchive.MseRatio * 2;
        Equal("expand", ActionArchive.Select(2, boundary), "strict five percent boundary");
        Equal("quadratic", ActionArchive.Select(2, Math.BitDecrement(boundary)), "just below F boundary");
        Equal("expand", ActionArchive.Select(2, Math.BitIncrement(boundary)), "just above F boundary");
        Equal("expand", ActionArchive.Select(ActionArchive.Epsilon, 0), "epsilon boundary");
        Equal("quadratic", ActionArchive.Select(Math.BitIncrement(ActionArchive.Epsilon), 0), "just above epsilon");

        var archive = Parse(MakeArchive());
        var ranking = Ranking.Analyze(archive.Checkpoints[0]);
        var zero = ranking.Seeds[0];
        Equal(0.0, zero.BaselineMse, "zero baseline retained");
        Equal(1.0, zero.FittedMse, "fitted value for zero baseline retained");
        Equal<double?>(null, zero.S, "zero baseline excluded from scoring");
        Equal(1, ranking.ExcludedSeedCount, "zero baseline exclusion count");
        Equal(827, ranking.ExcludedSeeds.Single(), "zero baseline exclusion seed");
        Equal(105, ranking.TestPairs.Total, "ranked pairs exclude zero baseline");
        Equal(new WinnerCounts(1, 1, 13), ranking.SelectionByTestWinner.SelectedExpand, "all seeds in actual-winner table");
        Equal(new WinnerCounts(1, 0, 0), ranking.SelectionByTestWinner.SelectedQuadratic, "quadratic beats fixed expansion");
        Equal(2.0, zero.T, "positive T favors quadratic, including on a fallback");
        Equal(-2.0, zero.V, "negative V favors expand");
        Equal(1, ranking.FixedExpandPaidFallbackCount, "fallback kept");
        Equal(0.5, ranking.Seeds[1].S, "relative improvement");
        Equal(256, archive.Checkpoints[1].WarmupUpdates, "two separate checkpoints");

        var reordered = Parse(MakeArchive(reverse: true));
        Equal(JsonSerializer.Serialize(archive.Checkpoints.Select(Ranking.Analyze)),
            JsonSerializer.Serialize(reordered.Checkpoints.Select(Ranking.Analyze)), "record order does not affect analysis");
        Reject((_, seeds) => seeds.RemoveAt(0), "missing seeds: 827");
        Reject((_, seeds) => seeds.Add(seeds[0]!.DeepClone()), "duplicate seed 827");
        Reject((_, seeds) => seeds[0]!["seed"] = 828, "unexpected seed 828");
        Reject((_, seeds) => seeds[0]!["seed"] = 827.5, "expected a JSON integer");
        Reject((_, seeds) => seeds[0]!["fittedMse"] = JsonNode.Parse("1e9999"), "finite nonnegative MSE");
        Reject((_, seeds) => seeds[0]!["fixedExpand"]!["testMse"] = -1, "finite nonnegative MSE");
        Reject((_, seeds) => seeds[0]!.AsObject().Remove("baselineMse"), "baselineMse: missing field");
        Reject((_, seeds) => seeds[0]!["selection"] = "quadratic", "expected 'expand'");
        Reject((checkpoints, _) => checkpoints.RemoveAt(1), "Missing warmupUpdates: 256");
        Reject((checkpoints, _) => checkpoints.Add(checkpoints[0]!.DeepClone()), "Duplicate warmupUpdates: 64");
        Reject((checkpoints, _) => checkpoints[0]!["warmupUpdates"] = 65, "Unexpected warmupUpdates: 65");
    }

    private static JsonObject MakeArchive(bool reverse = false)
    {
        int[] seedIds = [827, 829, 839, 853, 857, 859, 863, 877, 881, 883, 887, 907, 911, 919, 929, 937];
        int[] warmups = reverse ? [256, 64] : [64, 256];
        var checkpoints = new JsonArray();
        foreach (int warmup in warmups)
        {
            var seeds = new JsonArray();
            foreach (int i in reverse ? Enumerable.Range(0, seedIds.Length).Reverse() : Enumerable.Range(0, seedIds.Length))
            {
                seeds.Add(new JsonObject
                {
                    ["seed"] = seedIds[i],
                    ["baselineMse"] = i == 0 ? 0 : 2,
                    ["fittedMse"] = i is 0 or 1 ? 1 : 2,
                    ["selection"] = i == 1 ? "quadratic" : "expand",
                    ["fixedQuadratic"] = new JsonObject { ["testMse"] = 4, ["validationMse"] = 4 },
                    ["fixedExpand"] = new JsonObject
                    {
                        ["testMse"] = i switch { 0 or 1 => 6, 2 => 3, _ => 4 },
                        ["validationMse"] = 2,
                        ["handoff"] = new JsonObject { ["passed"] = i != 0 }
                    },
                    ["paidRule"] = new JsonObject { ["testMse"] = 999, ["validationMse"] = 999 }
                });
            }
            checkpoints.Add(new JsonObject { ["warmupUpdates"] = warmup, ["seeds"] = seeds });
        }
        return new() { ["checkpoints"] = checkpoints };
    }

    private static ActionArchive Parse(JsonObject archive) =>
        ActionArchive.Parse(Encoding.UTF8.GetBytes(archive.ToJsonString()));

    private static void Reject(Action<JsonArray, JsonArray> change, string expectedMessage)
    {
        var archive = MakeArchive();
        var checkpoints = archive["checkpoints"]!.AsArray();
        change(checkpoints, checkpoints[0]!["seeds"]!.AsArray());
        try
        {
            Parse(archive);
        }
        catch (InvalidDataException ex) when (ex.Message.Contains(expectedMessage, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidDataException($"Expected validation error: {expectedMessage}.");
    }

    private static void Equal<T>(T expected, T actual, string behavior)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidDataException($"{behavior}: expected {expected}, got {actual}.");
    }
}
