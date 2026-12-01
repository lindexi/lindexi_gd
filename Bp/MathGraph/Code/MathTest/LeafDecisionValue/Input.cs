using System.Text.Json;

namespace LeafDecisionValue;

internal static class Input
{
    internal const int ArmBudget = 270_000;
    internal const string Expand = "expand";
    internal const string Continue = "continue";
    internal const string Quadratic = "quadratic";
    internal const string Long = "long";
    internal static readonly string[] Tasks = ["affine", "interaction", "ridge"];
    internal static readonly int[] Seeds = [11, 23, 37, 53, 71, 89, 107, 127];
    internal static readonly (string Name, string[] Points)[] Directions =
        [("forward", ["C", "D", "E"]), ("reverse", ["A", "B"])];

    internal static Dictionary<RowKey, Run> Read(Stream stream, bool isHandoff)
    {
        using var document = JsonDocument.Parse(stream);
        var source = isHandoff ? "handoff" : "controls";
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"{source}: expected an array.");
        }

        var rows = new Dictionary<RowKey, Run>();
        var index = 0;
        foreach (var row in document.RootElement.EnumerateArray())
        {
            var context = $"{source}[{index++}]";
            if (row.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"{context}: expected an object.");
            }

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var field in row.EnumerateObject())
            {
                if (!fields.TryAdd(field.Name, field.Value))
                {
                    throw new InvalidDataException($"{context}: duplicate field '{field.Name}'.");
                }
            }

            var key = new RowKey(Text("task"), Integer("seed"), Text("arm"), Text("point"));
            context += $" ({key})";
            if (!Tasks.Contains(key.Task) || !Seeds.Contains(key.Seed))
            {
                throw new InvalidDataException($"{context}: unexpected task or seed.");
            }

            var leafCount = Directions.FirstOrDefault(direction => direction.Points.Contains(key.Point)).Points?.Length;
            var budget = (isHandoff, key.Arm, key.Point) switch
            {
                (true, Expand, _) when leafCount.HasValue => ArmBudget,
                (false, Continue, "root") => ArmBudget,
                (false, Quadratic, _) when leafCount.HasValue => ArmBudget,
                (false, Long, _) when Directions.Any(direction => direction.Name == key.Point) =>
                    BudgetCap(Directions.Single(direction => direction.Name == key.Point).Points.Length),
                _ => throw new InvalidDataException($"{context}: unexpected arm or point.")
            };

            var eligible = Field("eligible").ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw InvalidField("eligible", "expected a boolean")
            };
            if (!isHandoff && !eligible)
            {
                throw InvalidField("eligible", "control arms must be eligible");
            }

            var validationMse = FinalMse("validationMse");
            var testMse = FinalMse("testMse");
            var checkpoint = Nonnegative(Field("checkpointValidationMse"), "checkpointValidationMse");
            var cost = Integer("cost");
            if (cost <= 0 || cost > budget)
            {
                throw InvalidField("cost", $"expected a positive integer at most {budget}");
            }

            var handoffCost = 0;
            if (isHandoff)
            {
                var ports = Field("portRmse");
                var portCount = Directions[0].Points.Contains(key.Point) ? 1 : 2;
                if (ports.ValueKind != JsonValueKind.Array || ports.GetArrayLength() != portCount)
                {
                    throw InvalidField("portRmse", $"expected {portCount} output ports");
                }

                var rmses = ports.EnumerateArray().Select(port => Nonnegative(port, "portRmse")).ToArray();
                if (eligible != rmses.All(rmse => rmse <= 0.1))
                {
                    throw InvalidField("eligible", "must match the per-port RMSE threshold of 0.1");
                }

                handoffCost = Integer("handoffCost");
                if (handoffCost <= 0 || (eligible ? handoffCost >= cost : handoffCost != cost))
                {
                    throw InvalidField("handoffCost", "must be positive; failed handoff pays only this cost, successful handoff must also pay for training");
                }
            }

            if ((cost - handoffCost) % 17 != 0)
            {
                throw InvalidField("cost", "training cost must be a multiple of 17 after subtracting handoff cost");
            }

            if (!rows.TryAdd(key, new Run(key.Arm, key.Point, validationMse, testMse, checkpoint, cost, handoffCost)))
            {
                throw new InvalidDataException($"{context}: duplicate row.");
            }

            JsonElement Field(string name) => fields.TryGetValue(name, out var field)
                ? field
                : throw InvalidField(name, "required field is missing");

            string Text(string name) => Field(name) is { ValueKind: JsonValueKind.String } field && field.GetString() is { } text
                ? text
                : throw InvalidField(name, "expected a string");

            int Integer(string name) => Field(name) is { ValueKind: JsonValueKind.Number } field && field.TryGetInt32(out var value)
                ? value
                : throw InvalidField(name, "expected an integer");

            double Nonnegative(JsonElement field, string name) =>
                field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out var value) && double.IsFinite(value) && value >= 0
                    ? value
                    : throw InvalidField(name, "expected a finite, nonnegative number");

            double? FinalMse(string name)
            {
                var field = Field(name);
                if (eligible)
                {
                    return Nonnegative(field, name);
                }

                if (field.ValueKind != JsonValueKind.Null)
                {
                    throw InvalidField(name, "failed handoff must have a null final MSE");
                }

                return null;
            }

            InvalidDataException InvalidField(string name, string message) => new($"{context}: {name}: {message}.");
        }

        return rows;
    }

    internal static int BudgetCap(int leafCount) => (1 + 2 * leafCount) * ArmBudget;
}

internal readonly record struct RowKey(string Task, int Seed, string Arm, string Point)
{
    public override string ToString() => $"{Task}/{Seed}/{Arm}/{Point}";
}

internal sealed record Run(string Arm, string Point, double? ValidationMse, double? TestMse, double Checkpoint, int Cost, int HandoffCost)
{
    internal ObservedAction Observe() => new(Arm, Point,
        ValidationMse ?? throw new InvalidOperationException("Cannot observe an ineligible arm."),
        TestMse ?? throw new InvalidOperationException("Cannot observe an ineligible arm."), Cost);
}
