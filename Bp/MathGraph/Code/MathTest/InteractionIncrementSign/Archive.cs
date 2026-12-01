using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MathGraph.InteractionIncrementSign;

internal static class Archive
{
    internal const string Target = "0.25 + 0.65*x0 - 0.35*x1 + 1.1*x0*x1 + 0.45*(x0*x0 - x1*x1)";
    internal const double PortThreshold = 0.10;
    internal const int HandoffCost = 59_136;
    internal const int IncrementProbeCost = 15_968;

    internal static IReadOnlyList<int> Checkpoints { get; } = Array.AsReadOnly<int>([64, 256]);
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [1049, 1051, 1061, 1063, 1069, 1087, 1091, 1093, 1097, 1103, 1109, 1117, 1123, 1129, 1151, 1153]);

    internal static SignReport Read(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = new Field(document.RootElement, "$");
        var configuration = root.Get("configuration");
        configuration.Get("target").Expect(Target);
        configuration.Get("fixedPoint").Expect("E");
        configuration.Get("baselineMseFloor").Expect(Increment.BaselineMseFloor);
        configuration.Get("requiredIncrement").Expect(Increment.GateFraction);
        configuration.Get("portRmseThreshold").Expect(PortThreshold);
        CheckSet(configuration.Get("seeds"), Seeds, field => field.Integer());
        CheckSet(configuration.Get("warmupUpdates"), Checkpoints, field => field.Integer());

        var checkpoints = CheckSet(root.Get("checkpoints"), Checkpoints, field => field.Get("warmupUpdates").Integer());
        return new(Convert.ToHexStringLower(SHA256.HashData(bytes.Span)),
            Checkpoints.Select(warmup => ReadCheckpoint(warmup, checkpoints[warmup])).ToArray());
    }

    private static Checkpoint ReadCheckpoint(int warmup, Field checkpoint)
    {
        var seeds = CheckSet(checkpoint.Get("seeds"), Seeds, field => field.Get("seed").Integer());
        var report = Checkpoint.Summarize(warmup, Seeds.Select(seed => ReadSeed(warmup, seed, seeds[seed])).ToArray());
        var arms = checkpoint.Get("arms");
        CheckSelections(arms.Get("increment"), report.OldGateHits, report.OldGateMisses, report.OriginalPaidFallbacks);
        CheckSelections(arms.Get("fixedExpand"), 0, report.SeedCount, report.FixedExpandPaidFallbacks);
        CheckSelections(arms.Get("fixedQuadratic"), report.SeedCount, 0, 0);
        return report;
    }

    private static void CheckSelections(Field summary, int quadratic, int expand, int fallback)
    {
        summary.Get("selectedContinue").Expect(0);
        summary.Get("selectedQuadratic").Expect(quadratic);
        summary.Get("selectedExpand").Expect(expand);
        summary.Get("handoffPassed").Expect(expand - fallback);
        summary.Get("fallbacks").Expect(fallback);
    }

    private static SeedRow ReadSeed(int warmup, int seed, Field row)
    {
        row.Get("warmupUpdates").Expect(warmup);
        var scores = row.Get("scores");
        double b = scores.Get("b").Nonnegative();
        double u = scores.Get("u").Nonnegative();
        double j = scores.Get("j").Nonnegative();
        double delta = u - j;
        var increment = Increment.From(b, delta);
        var archivedI = scores.Get("i");
        if (increment.I is not double i)
            archivedI.RequireNull();
        else
        {
            if (!double.IsFinite(i)) throw archivedI.Error("NonfiniteIncrement");
            archivedI.Expect(i);
        }

        bool gateHit = increment.Bucket == IncrementBucket.AboveGate;
        string selection = gateHit ? "Quadratic" : "Expand";
        scores.Get("incrementDecision").Expect(selection);

        var arms = row.Get("arms");
        // The paid selector supplies action metadata only; its losses are not part of this comparison.
        var original = ReadAction(arms.Get("increment"), selection, IncrementProbeCost);
        var expand = ReadFixed(arms.Get("fixedExpand"), "Expand");
        var quadratic = ReadFixed(arms.Get("fixedQuadratic"), "Quadratic");
        if (!gateHit && original.PortRmse != expand.Action.PortRmse)
            throw arms.Get("increment").Error("FallbackMismatch");

        double t = expand.TestMse - quadratic.TestMse;
        double v = expand.ValidationMse - quadratic.ValidationMse;
        row.Get("t").Expect(t);
        row.Get("v").Expect(v);
        return new(seed, b, u, j, delta, increment.I, t, v, increment.Bucket, gateHit, original, expand, quadratic);
    }

    private static FixedOutcome ReadFixed(Field arm, string selection) =>
        new(ReadAction(arm, selection, 0), arm.Get("testMse").Nonnegative(), arm.Get("validationMse").Nonnegative());

    private static ArchivedAction ReadAction(Field arm, string selection, int probeCost)
    {
        arm.Get("selected").Expect(selection);
        var rmse = arm.Get("portRmse");
        var handoffPassed = arm.Get("handoffPassed");
        var cost = arm.Get("cost");
        var probe = cost.Get("probe");
        if (probeCost == 0) probe.RequireNull();
        else probe.Get("total").Expect(probeCost);

        var handoff = cost.Get("handoff");
        if (selection == "Quadratic")
        {
            rmse.RequireNull();
            handoffPassed.RequireNull();
            handoff.RequireNull();
            arm.Get("deployment").Expect("QuadraticE");
            cost.Get("upfront").Expect(probeCost);
            return new(selection, "QuadraticE", null, null, false, probeCost, 0);
        }

        double portRmse = rmse.Nonnegative();
        bool passed = portRmse <= PortThreshold;
        handoffPassed.Expect(passed);
        string deployment = passed ? "ExpandedE" : "Root";
        arm.Get("deployment").Expect(deployment);
        handoff.Get("total").Expect(HandoffCost);
        cost.Get("upfront").Expect(probeCost + HandoffCost);
        return new(selection, deployment, portRmse, passed, !passed, probeCost, HandoffCost);
    }

    private static Dictionary<int, Field> CheckSet(Field field, IReadOnlyList<int> expected, Func<Field, int> key)
    {
        var found = new Dictionary<int, Field>();
        foreach (var item in field.Items())
        {
            int value = key(item);
            if (!expected.Contains(value) || !found.TryAdd(value, item)) throw item.Error("InvalidSet");
        }
        if (found.Count != expected.Count) throw field.Error("InvalidSet");
        return found;
    }

    private readonly record struct Field(JsonElement Value, string Path)
    {
        internal Field Get(string name)
        {
            if (Value.ValueKind != JsonValueKind.Object) throw Error("ExpectedObject");
            var child = new Field(default, $"{Path}.{name}");
            foreach (var property in Value.EnumerateObject())
            {
                if (!property.NameEquals(name)) continue;
                if (child.Value.ValueKind != JsonValueKind.Undefined) throw child.Error("DuplicateProperty");
                child = new(property.Value, child.Path);
            }
            return child.Value.ValueKind != JsonValueKind.Undefined ? child : throw child.Error("MissingProperty");
        }

        internal IEnumerable<Field> Items()
        {
            if (Value.ValueKind != JsonValueKind.Array) throw Error("ExpectedArray");
            int index = 0;
            foreach (var item in Value.EnumerateArray()) yield return new(item, $"{Path}[{index++}]");
        }

        internal int Integer() => Value.ValueKind == JsonValueKind.Number && Value.TryGetInt32(out int number)
            ? number : throw Error("ExpectedInteger");

        private double Number() => Value.ValueKind == JsonValueKind.Number && Value.TryGetDouble(out double number) && double.IsFinite(number)
            ? number : throw Error("ExpectedNumber");

        internal double Nonnegative()
        {
            double number = Number();
            return number >= 0 ? number : throw Error("ExpectedMse");
        }

        internal void Expect(int expected) => Match(Integer() == expected, expected);
        internal void Expect(double expected) => Match(Number() == expected, expected);
        internal void Expect(bool expected) => Match(Value.ValueKind == (expected ? JsonValueKind.True : JsonValueKind.False), expected);
        internal void Expect(string expected) => Match(Value.ValueKind == JsonValueKind.String && Value.ValueEquals(expected), expected);

        internal void RequireNull()
        {
            if (Value.ValueKind != JsonValueKind.Null) throw Error("ExpectedNull");
        }

        private void Match(bool matches, object expected)
        {
            if (!matches)
                throw Error("InvalidValue", Convert.ToString(expected, CultureInfo.InvariantCulture), Value.GetRawText());
        }

        internal InvalidDataException Error(string key, params object?[] args) => new(string.Format(CultureInfo.CurrentCulture,
            Cli.Text("InvalidArchive"), Path, string.Format(CultureInfo.CurrentCulture, Cli.Text(key), args)));
    }
}
