using System.Text.Json;

namespace MathGraph.FixedECalibration;

internal static class ReportComparison
{
    private static readonly string[] ArmCostLongFields =
        ["limit", "taskUpdateCost", "taskCost", "upfrontCost", "actualCost", "remainder"];
    private static readonly string[] ArmCostIntFields = ["parameters", "taskUpdates"];
    private static readonly string[] HandoffLongFields = ["traceCost", "localTrainingCost", "calibrationCost", "total"];

    internal static int CompareFiles(string actionsPath, string calibrationPath)
    {
        using var actions = Read(actionsPath);
        using var calibration = Read(calibrationPath);
        return Compare(actions.RootElement, calibration.RootElement);

        static JsonDocument Read(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                return JsonDocument.Parse(stream);
            }
            catch (IOException error) { throw ReadError(error); }
            catch (UnauthorizedAccessException error) { throw ReadError(error); }
            catch (ArgumentException error) { throw ReadError(error); }
            catch (NotSupportedException error) { throw ReadError(error); }
            catch (JsonException error) { throw ReadError(error); }

            InvalidDataException ReadError(Exception error) => new($"Cannot read '{path}': {error.Message}", error);
        }
    }

    internal static int Compare(JsonElement actions, JsonElement calibration)
    {
        var actionRows = IndexSeeds(new Field(actions, "actions").Property("seeds"));
        var calibrationRows = IndexSeeds(new Field(calibration, "calibration").Property("seeds"));
        foreach (int seed in Experiment.Seeds)
        {
            Field action = actionRows[seed];
            Field calibrated = calibrationRows[seed];
            Field domain4 = calibrated.Property("domain4");
            Equal(action.Property("passed"), domain4.Property("passed"), field => field.Boolean());
            var leftPorts = action.Property("calibrationRmse").Array(expectedLength: 1);
            var rightPorts = domain4.Property("portRmse").Array(expectedLength: 1);
            for (int port = 0; port < leftPorts.Length; port++)
                EqualDouble(leftPorts[port], rightPorts[port]);

            CompareOutcome(action.Property("continue"), calibrated.Property("continueRoot"));
            CompareOutcome(action.Property("quadratic"), calibrated.Property("changeFamily"));
            CompareOutcome(action.Property("expand"), domain4.Property("outcome"));
            CompareCost(action.Property("handoff"), calibrated.Property("handoffPerView"), HandoffLongFields, ["localUpdates"]);
        }

        return Experiment.Seeds.Count;
    }

    private static Dictionary<int, Field> IndexSeeds(Field seeds)
    {
        var rows = new Dictionary<int, Field>();
        string source = seeds.Path;
        foreach (Field row in seeds.Array())
        {
            int seed = row.Property("seed").Int32();
            string path = $"{source}[seed={seed}]";
            if (!Experiment.Seeds.Contains(seed)) throw new InvalidDataException($"{path}.seed: unexpected seed.");
            if (!rows.TryAdd(seed, new(row.Value, path))) throw new InvalidDataException($"{path}.seed: duplicate seed.");
        }

        foreach (int seed in Experiment.Seeds)
            if (!rows.ContainsKey(seed)) throw new InvalidDataException($"{source}[seed={seed}].seed: missing seed.");
        return rows;
    }

    private static void CompareOutcome(Field action, Field calibration)
    {
        EqualDouble(action.Property("validationMse"), calibration.Property("validationMse"));
        EqualDouble(action.Property("testMse"), calibration.Property("testMse"));
        CompareCost(action.Property("cost"), calibration.Property("cost"), ArmCostLongFields, ArmCostIntFields);
    }

    private static void CompareCost(Field action, Field calibration, string[] longFields, string[] intFields)
    {
        foreach (string name in longFields) Equal(action.Property(name), calibration.Property(name), field => field.Int64());
        foreach (string name in intFields) Equal(action.Property(name), calibration.Property(name), field => field.Int32());
    }

    private static void EqualDouble(Field left, Field right)
    {
        double a = left.FiniteDouble();
        double b = right.FiniteDouble();
        if (BitConverter.DoubleToInt64Bits(a) != BitConverter.DoubleToInt64Bits(b))
            throw Mismatch(left, right);
    }

    private static void Equal<T>(Field left, Field right, Func<Field, T> read) where T : IEquatable<T>
    {
        if (!read(left).Equals(read(right))) throw Mismatch(left, right);
    }

    private static InvalidDataException Mismatch(Field left, Field right) =>
        new($"{left.Path} != {right.Path}: {left.Value.GetRawText()} vs. {right.Value.GetRawText()}.");

    private readonly record struct Field(JsonElement Value, string Path)
    {
        internal Field Property(string name)
        {
            if (Value.ValueKind != JsonValueKind.Object) throw Error("expected an object");
            string path = $"{Path}.{name}";
            JsonElement value = default;
            foreach (var property in Value.EnumerateObject())
            {
                if (!property.NameEquals(name)) continue;
                if (value.ValueKind != JsonValueKind.Undefined) throw new InvalidDataException($"{path}: duplicate field.");
                value = property.Value;
            }
            if (value.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException($"{path}: missing field.");
            return new(value, path);
        }

        internal Field[] Array(int? expectedLength = null)
        {
            if (Value.ValueKind != JsonValueKind.Array) throw Error("expected an array");
            if (expectedLength is int length && Value.GetArrayLength() != length)
                throw Error($"expected {length} output port(s), found {Value.GetArrayLength()}");
            string path = Path;
            return Value.EnumerateArray().Select((element, index) => new Field(element, $"{path}[{index}]")).ToArray();
        }

        internal bool Boolean() => Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Error("expected a boolean")
        };

        internal int Int32() => Value.ValueKind == JsonValueKind.Number && Value.TryGetInt32(out int n)
            ? n : throw Error("expected a 32-bit integer");

        internal long Int64() => Value.ValueKind == JsonValueKind.Number && Value.TryGetInt64(out long n)
            ? n : throw Error("expected a 64-bit integer");

        internal double FiniteDouble() => Value.ValueKind == JsonValueKind.Number && Value.TryGetDouble(out double n) && double.IsFinite(n)
            ? n : throw Error("expected a finite number");

        private InvalidDataException Error(string message) => new($"{Path}: {message}.");
    }
}
