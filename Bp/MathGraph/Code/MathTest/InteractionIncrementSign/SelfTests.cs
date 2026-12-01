using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MathGraph.InteractionIncrementSign;

internal static class SelfTests
{
    internal static void Run()
    {
        CheckBoundaries();
        CheckTablesAndMedians();
        CheckOrdering();
        CheckIntegrity();
    }

    private static void CheckBoundaries()
    {
        Equal(IncrementBucket.Undefined, Increment.From(0, 1).Bucket, "zero baseline");
        Equal<double?>(null, Increment.From(Increment.BaselineMseFloor, -1).I, "baseline floor has no score");
        Equal(IncrementBucket.Zero, Increment.From(double.BitIncrement(Increment.BaselineMseFloor), 0).Bucket, "baseline just above floor");
        Equal(IncrementBucket.Negative, Increment.From(1, -0.05).Bucket, "negative delta");
        Equal(IncrementBucket.Zero, Increment.From(1, 0).Bucket, "zero delta");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(1, double.Epsilon).Bucket, "tiny positive delta");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(double.MaxValue, double.Epsilon).Bucket, "tiny positive even when I rounds to zero");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(1, 0.05).Bucket, "exact 5 percent");
        Equal(IncrementBucket.AboveGate, Increment.From(1, double.BitIncrement(0.05)).Bucket, "strictly above 5 percent");
        double boundary = 0.05 * 3;
        Equal(true, boundary / 3 > 0.05, "division rounds above the gate");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(3, boundary).Bucket, "compare products at equality");
    }

    private static void CheckTablesAndMedians()
    {
        var checkpoint = Read(Fixture()).Checkpoints[0];
        Equal(16, checkpoint.SeedCount, "all expected seeds included");
        Equal(1, checkpoint.OldGateHits, "old gate only accepts above 5 percent");
        Equal(5, checkpoint.TestWinners.Length, "all test buckets emitted");
        Equal(5, checkpoint.ValidationWinners.Length, "all validation buckets emitted");
        Equal(16, PairCount(checkpoint.TestWinners), "test counts reconcile");
        Equal(16, PairCount(checkpoint.ValidationWinners), "validation counts reconcile");
        Equal(new WinnerCounts(IncrementBucket.Undefined, 1, 0, 0), checkpoint.TestWinners[0], "undefined retained in test");
        Equal(new WinnerCounts(IncrementBucket.Negative, 1, 0, 0), checkpoint.TestWinners[1], "test direction");
        Equal(new WinnerCounts(IncrementBucket.Negative, 0, 1, 0), checkpoint.ValidationWinners[1], "separate validation direction");
        Equal(new WinnerCounts(IncrementBucket.Zero, 0, 0, 10), checkpoint.TestWinners[2], "test ties");
        Equal(new WinnerCounts(IncrementBucket.PositiveBelowOrEqualGate, 1, 1, 1), checkpoint.TestWinners[3], "three test outcomes in one bucket");
        var fallback = checkpoint.Seeds[6];
        Equal(1d, fallback.T, "test gap uses fixed paid fallback, not the selector loss");
        Equal(-2d, fallback.V, "validation gap uses fixed paid fallback");
        Equal(true, fallback.FixedExpand.Action.PaidFallback, "fixed expansion fallback");
        Equal(Archive.HandoffCost, fallback.FixedExpand.Action.HandoffCost, "fixed expansion retains the charge");
        Equal(true, fallback.OriginalSelection.PaidFallback, "original selection fallback");
        Equal(Archive.Seeds[6], checkpoint.TestFixedQuadraticWins.SeedsByBucket[3].Seeds.Single(), "subgate winner membership");
        Equal(0, checkpoint.TestFixedQuadraticWins.SeedsByBucket[2].Seeds.Length, "empty bucket emitted");
        Equal(new Distribution(15, -0.125, 0, 0.125), checkpoint.I, "odd median including zero scores");
        Equal(new Distribution(3, -0.125, 0.025, 0.125), checkpoint.TestFixedQuadraticWins.I, "winner median excludes undefined");
        Equal(new Distribution(4, 1, 6, 100), Distribution.Of(new[] { 100d, 9, 1, 3 }.Select(i => fallback with { I = i })), "even median");
        Equal(new Distribution(0, null, null, null), Distribution.Of(checkpoint.Seeds[..1]), "all undefined");
        Equal(new Distribution(0, null, null, null), Distribution.Of([]), "empty subset");
    }

    private static int PairCount(WinnerCounts[] table) => table.Sum(entry => entry.FixedQuadraticWins + entry.FixedExpandWins + entry.Ties);

    private static void CheckOrdering()
    {
        var fixture = Fixture();
        var original = Read(fixture);
        var checkpoints = Array(fixture, "checkpoints");
        Reverse(checkpoints);
        foreach (var checkpoint in checkpoints.OfType<JsonObject>()) Reverse(Array(checkpoint, "seeds"));
        Reverse(Array(Object(fixture, "configuration"), "seeds"));
        Reverse(Array(Object(fixture, "configuration"), "warmupUpdates"));
        var reordered = Read(fixture);
        Equal(JsonSerializer.Serialize(original.Checkpoints, SignReport.JsonOptions),
            JsonSerializer.Serialize(reordered.Checkpoints, SignReport.JsonOptions), "output order independent of archive array order");
        Equal(true, original.InputSha256 != reordered.InputSha256, "hash tracks archive bytes, not normalized data");
        var padded = Archive.Read(Encoding.UTF8.GetBytes(fixture.ToJsonString() + "\n"));
        Equal(true, padded.InputSha256 != reordered.InputSha256, "hash includes trailing whitespace");
    }

    private static void CheckIntegrity()
    {
        Reject(root => Object(root, "configuration")["target"] = "ridge", "wrong task");
        Reject(root => Object(root, "configuration")["fixedPoint"] = "D", "wrong fixed point");
        Reject(root => Object(root, "configuration")["requiredIncrement"] = 0.04, "wrong gate");
        Reject(root => Array(root, "checkpoints").RemoveAt(1), "missing checkpoint");
        Reject(root => Array(root, "checkpoints")[1] = Array(root, "checkpoints")[0]?.DeepClone(), "duplicate checkpoint");
        Reject(root => Rows(root).RemoveAt(0), "missing seed");
        Reject(root => Row(root, 1)["seed"] = Archive.Seeds[0], "duplicate seed");
        Reject(root => Row(root, 0)["seed"] = 1000, "unexpected seed");
        Reject(root => Row(root, 0)["warmupUpdates"] = 256, "seed in wrong checkpoint");
        Reject(root => Scores(root, 0)["i"] = 1, "undefined I must archive null");
        Reject(root => Scores(root, 1)["i"] = 0.125, "wrong archived I");
        Reject(root => Scores(root, 0).Remove("b"), "missing baseline");
        Reject(root => Scores(root, 0)["b"] = "0.001", "wrong MSE type");
        Reject(root => Scores(root, 0)["u"] = -1, "negative MSE");
        Reject(root => Scores(root, 0)["j"] = JsonNode.Parse("1e999"), "nonfinite probe loss");
        Reject(root => Arm(root, 0, "fixedExpand")["testMse"] = -1, "negative fixed test loss");
        Reject(root => Arm(root, 0, "fixedQuadratic")["validationMse"] = JsonNode.Parse("1e999"), "nonfinite fixed validation loss");
        Reject(root => Scores(root, 3)["incrementDecision"] = "Quadratic", "equal products must archive expansion");
        Reject(root => Arm(root, 5, "increment")["selected"] = "Expand", "wrong original arm selection");
        Reject(root => Arm(root, 6, "fixedExpand")["handoffPassed"] = true, "wrong failed handoff flag");
        Reject(root => Arm(root, 6, "increment")["deployment"] = "ExpandedE", "wrong failed deployment");
        Reject(root => Object(Object(Arm(root, 6, "fixedExpand"), "cost"), "handoff")["total"] = 0, "unpaid fallback");
        Reject(root => Row(root, 6)["t"] = -1, "wrong archived test gap");
        Reject(root => Row(root, 6)["v"] = 2, "wrong archived validation gap");
        string duplicate = Fixture().ToJsonString().Replace("\"seed\":1049", "\"seed\":1049,\"seed\":1049", StringComparison.Ordinal);
        Reject(() => Archive.Read(Encoding.UTF8.GetBytes(duplicate)), "duplicate JSON property");
    }

    private static JsonObject Fixture() => (JsonObject)JsonSerializer.SerializeToNode(new
    {
        configuration = new
        {
            target = Archive.Target, fixedPoint = "E", baselineMseFloor = Increment.BaselineMseFloor,
            requiredIncrement = Increment.GateFraction, portRmseThreshold = Archive.PortThreshold,
            seeds = Archive.Seeds, warmupUpdates = Archive.Checkpoints
        },
        checkpoints = Archive.Checkpoints.Select(warmupUpdates => new
        {
            warmupUpdates,
            arms = new { increment = Summary(1, 15, 1), fixedExpand = Summary(0, 16, 1), fixedQuadratic = Summary(16, 0, 0) },
            seeds = Archive.Seeds.Select((seed, index) => FixtureSeed(warmupUpdates, seed, index)).ToArray()
        }).ToArray()
    })!;

    private static object FixtureSeed(int warmupUpdates, int seed, int index)
    {
        var (b, u, j, i, t, v, quadratic, fallback) = index switch
        {
            0 => (0.0, 1.0, 0.0, (double?)null, 1, 0, false, false),
            1 => (1.0, 0.0, 0.125, -0.125, 1, -1, false, false),
            2 => (1.0, 1.0, 1.0, 0.0, 0, 1, false, false),
            3 => (3.0, 0.05 * 3, 0.0, (0.05 * 3) / 3, -1, 1, false, false),
            4 => (1.0, double.Epsilon, 0.0, double.Epsilon, 0, 0, false, false),
            5 => (1.0, 0.125, 0.0, 0.125, 1, -1, true, false),
            6 => (1.0, 0.025, 0.0, 0.025, 1, -2, false, true),
            _ => (1.0, 1.0, 1.0, 0.0, 0, 0, false, false)
        };
        return new
        {
            seed, warmupUpdates, scores = new { b, u, j, i, incrementDecision = quadratic ? "Quadratic" : "Expand" },
            arms = new
            {
                fixedQuadratic = Outcome(true, false, 0, 3, 3),
                fixedExpand = Outcome(false, fallback, 0, 3 + t, 3 + v),
                increment = Outcome(quadratic, fallback, Archive.IncrementProbeCost, 9, 10)
            },
            t, v
        };
    }

    private static object Outcome(bool quadratic, bool fallback, int probeCost, double testMse, double validationMse) => new
    {
        selected = quadratic ? "Quadratic" : "Expand",
        deployment = quadratic ? "QuadraticE" : fallback ? "Root" : "ExpandedE",
        portRmse = quadratic ? (double?)null : fallback ? 0.2 : 0.10,
        handoffPassed = quadratic ? (bool?)null : !fallback,
        cost = new
        {
            probe = probeCost == 0 ? null : new { total = probeCost },
            handoff = quadratic ? null : new { total = Archive.HandoffCost },
            upfront = probeCost + (quadratic ? 0 : Archive.HandoffCost)
        },
        testMse, validationMse
    };

    private static object Summary(int selectedQuadratic, int selectedExpand, int fallbacks) =>
        new { selectedContinue = 0, selectedQuadratic, selectedExpand, handoffPassed = selectedExpand - fallbacks, fallbacks };

    private static SignReport Read(JsonObject fixture) => Archive.Read(Encoding.UTF8.GetBytes(fixture.ToJsonString()));
    private static JsonArray Rows(JsonObject root) => Array(Array(root, "checkpoints")[0]!.AsObject(), "seeds");
    private static JsonObject Row(JsonObject root, int index) => Rows(root)[index]!.AsObject();
    private static JsonObject Scores(JsonObject root, int index) => Object(Row(root, index), "scores");
    private static JsonObject Arm(JsonObject root, int index, string name) => Object(Object(Row(root, index), "arms"), name);
    private static JsonObject Object(JsonObject parent, string key) => parent[key]!.AsObject();
    private static JsonArray Array(JsonObject parent, string key) => parent[key]!.AsArray();

    private static void Reverse(JsonArray values)
    {
        var reverse = values.Reverse().ToArray();
        values.Clear();
        foreach (var value in reverse) values.Add(value);
    }

    private static void Reject(Action<JsonObject> mutate, string label)
    {
        var fixture = Fixture();
        mutate(fixture);
        Reject(() => Read(fixture), label);
    }

    private static void Reject(Action read, string label)
    {
        try { read(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException(string.Format(Cli.Text("SelfTestFailed"), label));
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException(string.Format(Cli.Text("SelfTestFailed"), label));
    }
}
