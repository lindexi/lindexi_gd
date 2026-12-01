using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MathGraph.RidgeIncrementSign;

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
        Equal<double?>(null, Increment.From(Increment.Epsilon, -1).I, "epsilon baseline has no score");
        Equal(IncrementBucket.Negative, Increment.From(1, -0.05).Bucket, "negative delta");
        Equal(IncrementBucket.Zero, Increment.From(1, 0).Bucket, "exact zero delta");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(1, double.Epsilon).Bucket, "tiny positive delta");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(1, 0.05).Bucket, "exact 5 percent");
        Equal(IncrementBucket.AboveGate, Increment.From(1, double.BitIncrement(0.05)).Bucket, "strictly above 5 percent");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(2, 0.1).Bucket, "relative gate on a non-unit baseline");
        double b = 3;
        double delta = 0.05 * b;
        Equal(true, delta / b > 0.05, "division can round above the gate");
        Equal(IncrementBucket.PositiveBelowOrEqualGate, Increment.From(b, delta).Bucket, "use products at the gate");
    }

    private static void CheckTablesAndMedians()
    {
        var checkpoint = Read(Fixture()).Checkpoints[0];
        Equal(16, checkpoint.SeedCount, "all expected seeds included");
        Equal(1, checkpoint.RejectedInvalidB, "epsilon baseline rejected");
        Equal(1, checkpoint.OldGateHits, "old gate only accepts above 5 percent");
        Equal(new WinnerCounts(IncrementBucket.Undefined, 1, 0, 0), checkpoint.TestWinners[0], "undefined included in test");
        Equal(new WinnerCounts(IncrementBucket.Negative, 1, 0, 0), checkpoint.TestWinners[1], "test direction");
        Equal(new WinnerCounts(IncrementBucket.Negative, 0, 1, 0), checkpoint.ValidationWinners[1], "validation can point the other way");
        Equal(new WinnerCounts(IncrementBucket.Zero, 0, 0, 10), checkpoint.TestWinners[2], "test ties");
        Equal(new WinnerCounts(IncrementBucket.PositiveBelowOrEqualGate, 1, 1, 1), checkpoint.TestWinners[3], "all three outcomes in one bucket");
        Equal(1d, checkpoint.Seeds[6].T, "fixed-action test gap includes the paid expansion fallback, not the original rule loss");
        Equal(-2d, checkpoint.Seeds[6].V, "fixed-action validation gap is computed separately");
        Equal(true, checkpoint.Seeds[6].FixedExpand.PaidFallback, "fixed expansion fallback");
        Equal(true, checkpoint.Seeds[6].OriginalSelection.PaidFallback, "original selection fallback");
        Equal(Archive.Seeds[6], checkpoint.TestFixedQuadraticWins.SeedsByBucket[3].Seeds.Single(), "winning subgate seed membership");
        Equal(new Distribution(15, -0.125, 0, 0.125), checkpoint.I, "odd median including zero scores");
        Equal(new Distribution(3, -0.125, 0.025, 0.125), checkpoint.TestFixedQuadraticWins.I, "winner median excludes undefined");
        Equal(new Distribution(4, 1, 6, 100), Distribution.Of(new[] { 100d, 9, 1, 3 }.Select(i => checkpoint.Seeds[0] with { I = i })),
            "even median of the two central values");
        Equal(new Distribution(0, null, null, null), Distribution.Of(checkpoint.Seeds[..1]), "null distribution for all undefined");
        Equal(new Distribution(0, null, null, null), Distribution.Of([]), "null distribution for empty subset");
    }

    private static void CheckOrdering()
    {
        var reversed = Fixture();
        Reverse(Array(reversed, "checkpoints"));
        foreach (var checkpoint in Array(reversed, "checkpoints").OfType<JsonObject>()) Reverse(Array(checkpoint, "seeds"));
        var configuration = Object(reversed, "configuration");
        Reverse(Array(configuration, "warmupUpdates"));
        Reverse(Array(configuration, "seeds"));
        var expected = Read(Fixture());
        var actual = Read(reversed);
        Equal(false, expected.InputSha256 == actual.InputSha256, "input hash covers archive bytes");
        Equal(JsonSerializer.Serialize(expected.Checkpoints, SignReport.JsonOptions),
            JsonSerializer.Serialize(actual.Checkpoints, SignReport.JsonOptions), "report analysis independent of array ordering");
    }

    private static void CheckIntegrity()
    {
        Reject(root => Object(root, "configuration")["task"] = "interaction", "wrong task");
        Reject(root => Object(root, "configuration")["fixedPoint"] = "D", "wrong fixed leaf");
        Reject(root => Array(root, "checkpoints").RemoveAt(1), "missing checkpoint");
        Reject(root => Array(root, "checkpoints")[1] = Array(root, "checkpoints")[0]?.DeepClone(), "duplicate checkpoint");
        Reject(root => Rows(root).RemoveAt(0), "missing seed");
        Reject(root => Row(root, 1)["seed"] = Archive.Seeds[0], "duplicate seed");
        Reject(root => Row(root, 0)["seed"] = 1000, "unexpected seed");
        Reject(root => Object(Row(root, 0), "probes")["i"] = 1, "undefined score must archive null");
        Reject(root => Object(Row(root, 1), "probes")["i"] = 0.125, "wrong archived increment");
        Reject(root => Object(Row(root, 0), "probes").Remove("b"), "missing baseline");
        Reject(root => Object(Row(root, 0), "probes")["b"] = "0.001", "wrong MSE type");
        Reject(root => Object(Row(root, 0), "probes")["u"] = -1, "negative MSE");
        Reject(root => Object(Row(root, 0), "probes")["j"] = JsonNode.Parse("1e999"), "nonfinite MSE");
        Reject(root => Object(Row(root, 5), "probes")["incrementalSelection"] = "expand", "wrong archived rule selection");
        Reject(root => Arm(root, 5, "incremental")["selection"] = "expand", "wrong original arm selection");
        Reject(root => Arm(root, 0, "fixedQuadratic")["selection"] = "expand", "wrong fixed arm selection");
        Reject(root => Object(Arm(root, 6, "fixedExpand"), "handoff")["passed"] = true, "wrong failure flag at calibration");
        Reject(root => Arm(root, 6, "incremental")["deployment"] = "expandedE", "wrong failure deployment");
        Reject(root => Object(Arm(root, 6, "fixedExpand"), "cost")["handoffCost"] = 0, "unpaid fallback");
        Reject(root => Row(root, 6)["t"] = -1, "wrong archived test gap");
        Reject(root => Row(root, 6)["v"] = 2, "wrong archived validation gap");
    }

    private static JsonObject Fixture()
    {
        var rows = Archive.Seeds.Select((seed, index) =>
        {
            var (b, u, j, i, t, v, quadratic, fallback) = index switch
            {
                0 => (Increment.Epsilon, 1.0, 0.0, (double?)null, 1, 0, false, false),
                1 => (1.0, 0.0, 0.125, -0.125, 1, -1, false, false),
                2 => (1.0, 1.0, 1.0, 0.0, 0, 1, false, false),
                3 => (1.0, 0.05, 0.0, 0.05, -1, 1, false, false),
                4 => (1.0, double.Epsilon, 0.0, double.Epsilon, 0, 0, false, false),
                5 => (1.0, 0.125, 0.0, 0.125, 1, -1, true, false),
                6 => (1.0, 0.025, 0.0, 0.025, 1, -2, false, true),
                _ => (1.0, 1.0, 1.0, 0.0, 0, 0, false, false)
            };
            return new
            {
                seed,
                probes = new { b, u, j, i, incrementalSelection = quadratic ? "quadratic" : "expand" },
                arms = new
                {
                    fixedQuadratic = Outcome(true, false, 0, 3, 3),
                    fixedExpand = Outcome(false, fallback, 0, 3 + t, 3 + v),
                    incremental = Outcome(quadratic, fallback, 15968, 9, 10)
                },
                t,
                v
            };
        }).ToArray();
        return (JsonObject)JsonSerializer.SerializeToNode(new
        {
            schema = "ridge-incremental-probe/v1",
            configuration = new
            {
                task = "ridge", fixedPoint = "E", epsilon = Increment.Epsilon, threshold = 0.05, portRmseThreshold = 0.1,
                seeds = Archive.Seeds, warmupUpdates = Archive.Checkpoints
            },
            checkpoints = Archive.Checkpoints.Select(warmupUpdates => new
            {
                warmupUpdates,
                seedCount = 16,
                seeds = rows,
                selections = new
                {
                    incremental = new { @continue = 0, quadratic = 1, expand = 15, paidFallbacks = 1 },
                    fixedExpand = new { @continue = 0, quadratic = 0, expand = 16, paidFallbacks = 1 }
                }
            })
        })!;
    }

    private static object Outcome(bool quadratic, bool fallback, int probeCost, double testMse, double validationMse) => new
    {
        selection = quadratic ? "quadratic" : "expand",
        deployment = quadratic ? "quadratic" : fallback ? "root" : "expandedE",
        handoff = quadratic ? null : new { passed = !fallback, portRmse = new[] { fallback ? 0.2 : 0.1 }, cost = new { total = 59136 } },
        cost = new { probeCost, handoffCost = quadratic ? 0 : 59136 },
        testMse,
        validationMse
    };

    private static SignReport Read(JsonObject root) => Archive.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
    private static JsonObject Object(JsonObject node, string key) => (JsonObject)node[key]!;
    private static JsonArray Array(JsonObject node, string key) => (JsonArray)node[key]!;
    private static JsonArray Rows(JsonObject root) => Array((JsonObject)Array(root, "checkpoints")[0]!, "seeds");
    private static JsonObject Row(JsonObject root, int index) => (JsonObject)Rows(root)[index]!;
    private static JsonObject Arm(JsonObject root, int index, string arm) => Object(Object(Row(root, index), "arms"), arm);

    private static void Reverse(JsonArray array)
    {
        var reversed = array.Reverse().ToArray();
        array.Clear();
        foreach (var element in reversed) array.Add(element);
    }

    private static void Reject(Action<JsonObject> change, string label)
    {
        var root = Fixture();
        change(root);
        try { Read(root); }
        catch (InvalidDataException) { return; }
        throw Failure(label);
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw Failure($"{label}: expected {expected}, got {actual}");
    }

    private static InvalidOperationException Failure(string label) =>
        new(string.Format(CultureInfo.CurrentCulture, Cli.Text("SelfTestFailed"), label));
}
