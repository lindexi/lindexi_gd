using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MathGraph.RidgeIncrementSign;

internal static class Archive
{
    private const double PortThreshold = 0.10;
    private const int HandoffCost = 59_136;
    private const int IncrementalProbeCost = 15_968;

    internal static IReadOnlyList<int> Checkpoints { get; } = Array.AsReadOnly<int>([64, 256]);
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [1049, 1051, 1061, 1063, 1069, 1087, 1091, 1093, 1097, 1103, 1109, 1117, 1123, 1129, 1151, 1153]);

    internal static SignReport Read(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = new Field(document.RootElement, "$");
        root.Get("schema").Expect("ridge-incremental-probe/v1");
        var configuration = root.Get("configuration");
        configuration.Get("task").Expect("ridge");
        configuration.Get("fixedPoint").Expect("E");
        configuration.Get("epsilon").Expect(Increment.Epsilon);
        configuration.Get("threshold").Expect(Increment.GateFraction);
        configuration.Get("portRmseThreshold").Expect(PortThreshold);
        CheckSet(configuration.Get("seeds"), Seeds, field => field.Integer());
        CheckSet(configuration.Get("warmupUpdates"), Checkpoints, field => field.Integer());

        var checkpoints = CheckSet(root.Get("checkpoints"), Checkpoints, field => field.Get("warmupUpdates").Integer());
        return new(Convert.ToHexStringLower(SHA256.HashData(bytes.Span)),
            Checkpoints.Select(warmup => ReadCheckpoint(warmup, checkpoints[warmup])).ToArray());
    }

    private static Checkpoint ReadCheckpoint(int warmup, Field checkpoint)
    {
        checkpoint.Get("seedCount").Expect(Seeds.Count);
        var seeds = CheckSet(checkpoint.Get("seeds"), Seeds, field => field.Get("seed").Integer());
        var report = Checkpoint.Summarize(warmup, Seeds.Select(seed => ReadSeed(seed, seeds[seed])).ToArray());
        var selections = checkpoint.Get("selections");
        CheckSelections(selections.Get("incremental"), report.OldGateHits, report.OldGateMisses, report.OriginalPaidFallbacks);
        CheckSelections(selections.Get("fixedExpand"), 0, report.SeedCount, report.FixedExpandPaidFallbacks);
        return report;
    }

    private static SeedRow ReadSeed(int seed, Field row)
    {
        var probes = row.Get("probes");
        double b = probes.Get("b").Nonnegative();
        double u = probes.Get("u").Nonnegative();
        double j = probes.Get("j").Nonnegative();
        double delta = u - j;
        var increment = Increment.From(b, delta);
        var archivedI = probes.Get("i");
        if (increment.I is not double i)
            archivedI.RequireNull();
        else
        {
            if (!double.IsFinite(i)) throw archivedI.Error("NonfiniteIncrement");
            archivedI.Expect(i);
        }

        bool gateHit = increment.Bucket == IncrementBucket.AboveGate;
        string selection = gateHit ? "quadratic" : "expand";
        probes.Get("incrementalSelection").Expect(selection);

        var arms = row.Get("arms");
        var original = ReadAction(arms.Get("incremental"), selection, IncrementalProbeCost);
        var expand = ReadAction(arms.Get("fixedExpand"), "expand", 0);
        var quadratic = ReadAction(arms.Get("fixedQuadratic"), "quadratic", 0);
        if (!gateHit && original.Action.PaidFallback != expand.Action.PaidFallback)
            throw arms.Get("incremental").Error("FallbackMismatch");

        double t = expand.TestMse - quadratic.TestMse;
        double v = expand.ValidationMse - quadratic.ValidationMse;
        row.Get("t").Expect(t);
        row.Get("v").Expect(v);
        return new(seed, b, u, j, delta, increment.I, t, v, increment.Bucket, gateHit, b <= Increment.Epsilon,
            original.Action, expand.Action);
    }

    private static (ArchivedAction Action, double TestMse, double ValidationMse) ReadAction(Field arm, string selection, int probeCost)
    {
        arm.Get("selection").Expect(selection);
        bool attempted = selection == "expand";
        bool fallback = false;
        string deployment = "quadratic";
        var handoff = arm.Get("handoff");
        if (attempted)
        {
            var ports = handoff.Get("portRmse");
            var values = ports.Items();
            if (values.Length != 1) throw ports.Error("InvalidSet");
            var passed = handoff.Get("passed");
            bool expectedPass = values[0].Nonnegative() <= PortThreshold;
            bool passedValue = passed.Boolean();
            if (passedValue != expectedPass) throw passed.Mismatch(expectedPass, passedValue);
            fallback = !passedValue;
            deployment = fallback ? "root" : "expandedE";
            handoff.Get("cost").Get("total").Expect(HandoffCost);
        }
        else
            handoff.RequireNull();

        arm.Get("deployment").Expect(deployment);
        var cost = arm.Get("cost");
        cost.Get("probeCost").Expect(probeCost);
        cost.Get("handoffCost").Expect(attempted ? HandoffCost : 0);
        return (new(selection, deployment, fallback), arm.Get("testMse").Nonnegative(), arm.Get("validationMse").Nonnegative());
    }

    private static void CheckSelections(Field selections, int quadratic, int expand, int paidFallbacks)
    {
        selections.Get("continue").Expect(0);
        selections.Get("quadratic").Expect(quadratic);
        selections.Get("expand").Expect(expand);
        selections.Get("paidFallbacks").Expect(paidFallbacks);
    }

    private static Dictionary<int, Field> CheckSet(Field array, IReadOnlyList<int> expected, Func<Field, int> key)
    {
        var found = new Dictionary<int, Field>();
        foreach (var item in array.Items())
        {
            int id = key(item);
            if (!expected.Contains(id) || !found.TryAdd(id, item)) throw item.Error("InvalidSet");
        }
        if (found.Count != expected.Count) throw array.Error("InvalidSet");
        return found;
    }

    private readonly record struct Field(JsonElement Value, string Path)
    {
        internal Field Get(string name)
        {
            if (Value.ValueKind != JsonValueKind.Object) throw Error("ExpectedObject");
            string path = $"{Path}.{name}";
            Field? found = null;
            foreach (var property in Value.EnumerateObject())
            {
                if (!property.NameEquals(name)) continue;
                if (found is not null) throw ErrorAt(path, Cli.Text("DuplicateProperty"));
                found = new(property.Value, path);
            }
            return found ?? throw ErrorAt(path, Cli.Text("MissingProperty"));
        }

        internal Field[] Items()
        {
            if (Value.ValueKind != JsonValueKind.Array) throw Error("ExpectedArray");
            string path = Path;
            return Value.EnumerateArray().Select((item, index) => new Field(item, $"{path}[{index}]")).ToArray();
        }

        internal int Integer() => Value.ValueKind == JsonValueKind.Number && Value.TryGetInt32(out int value)
            ? value : throw Error("ExpectedInteger");

        internal bool Boolean() => Value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? Value.GetBoolean() : throw Error("ExpectedBoolean");

        private double Finite() => Value.ValueKind == JsonValueKind.Number && Value.TryGetDouble(out double value) && double.IsFinite(value)
            ? value : throw Error("ExpectedNumber");

        internal double Nonnegative()
        {
            double value = Finite();
            return value >= 0 ? value : throw Error("ExpectedMse");
        }

        internal void RequireNull()
        {
            if (Value.ValueKind != JsonValueKind.Null) throw Error("ExpectedNull");
        }

        internal void Expect(string expected)
        {
            if (Value.ValueKind != JsonValueKind.String || !Value.ValueEquals(expected))
                throw Mismatch(expected, Value.GetRawText());
        }

        internal void Expect(int expected)
        {
            int actual = Integer();
            if (actual != expected) throw Mismatch(expected, actual);
        }

        internal void Expect(double expected)
        {
            double actual = Finite();
            if (actual != expected) throw Mismatch(expected, actual);
        }

        internal InvalidDataException Mismatch(object expected, object actual) => ErrorAt(Path,
            string.Format(CultureInfo.InvariantCulture, Cli.Text("InvalidValue"), expected, actual));

        internal InvalidDataException Error(string key) => ErrorAt(Path, Cli.Text(key));

        private static InvalidDataException ErrorAt(string path, string reason) =>
            new(string.Format(CultureInfo.CurrentCulture, Cli.Text("InvalidArchive"), path, reason));
    }
}
