using System.Security.Cryptography;
using System.Text.Json;

namespace MathGraph.RidgeProbeRanking;

internal sealed record ActionMse(double TestMse, double ValidationMse);
internal sealed record SeedRow(int Seed, double BaselineMse, double FittedMse, double? S, double T, double V,
    string Selection, ActionMse FixedQuadratic, ActionMse FixedExpand, bool FixedExpandPaidFallback);
internal sealed record ActionCheckpoint(int WarmupUpdates, SeedRow[] Seeds);
internal sealed record ActionArchive(string InputSha256, ActionCheckpoint[] Checkpoints)
{
    internal const double Epsilon = 1e-24;
    internal const double MseRatio = 0.95;
    internal const string Quadratic = "quadratic";
    internal const string Expand = "expand";

    private static readonly int[] ExpectedWarmups = [64, 256];
    private static readonly int[] ExpectedSeeds =
        [827, 829, 839, 853, 857, 859, 863, 877, 881, 883, 887, 907, 911, 919, 929, 937];

    internal static ActionArchive Parse(byte[] input)
    {
        using var document = JsonDocument.Parse(input);
        var checkpoints = new Dictionary<int, ActionCheckpoint>();
        foreach (var checkpoint in Array(Field(document.RootElement, "checkpoints", "root"), "checkpoints"))
        {
            int warmup = Integer(checkpoint, "warmupUpdates", "checkpoint");
            if (!ExpectedWarmups.Contains(warmup))
                throw new InvalidDataException($"Unexpected warmupUpdates: {warmup}.");
            if (checkpoints.ContainsKey(warmup))
                throw new InvalidDataException($"Duplicate warmupUpdates: {warmup}.");

            string scope = $"warmupUpdates {warmup}";
            var rows = new Dictionary<int, SeedRow>();
            foreach (var item in Array(Field(checkpoint, "seeds", scope), $"{scope}.seeds"))
            {
                int seed = Integer(item, "seed", scope);
                if (!ExpectedSeeds.Contains(seed))
                    throw new InvalidDataException($"{scope}: unexpected seed {seed}.");
                if (rows.ContainsKey(seed))
                    throw new InvalidDataException($"{scope}: duplicate seed {seed}.");
                rows.Add(seed, ReadRow(item, seed, $"{scope}, seed {seed}"));
            }

            RequireAll(ExpectedSeeds, rows.Keys, $"{scope}: missing seeds");
            checkpoints.Add(warmup, new(warmup, ExpectedSeeds.Select(seed => rows[seed]).ToArray()));
        }

        RequireAll(ExpectedWarmups, checkpoints.Keys, "Missing warmupUpdates");
        return new(Convert.ToHexStringLower(SHA256.HashData(input)),
            ExpectedWarmups.Select(warmup => checkpoints[warmup]).ToArray());
    }

    internal static string Select(double baseline, double fitted) =>
        baseline > Epsilon && fitted < MseRatio * baseline ? Quadratic : Expand;

    private static SeedRow ReadRow(JsonElement row, int seed, string scope)
    {
        double baseline = Mse(row, "baselineMse", scope);
        double fitted = Mse(row, "fittedMse", scope);
        var selection = Field(row, "selection", scope);
        string expected = Select(baseline, fitted);
        if (selection.ValueKind != JsonValueKind.String || selection.GetString() != expected)
            throw new InvalidDataException($"{scope}.selection: expected '{expected}' from the archived rule.");

        double? score = baseline > Epsilon ? (baseline - fitted) / baseline : null;
        if (score is double s && !double.IsFinite(s))
            throw new InvalidDataException($"{scope}: relative probe improvement is not finite.");

        var quadratic = ReadAction(Field(row, "fixedQuadratic", scope), $"{scope}.fixedQuadratic");
        var expanded = Field(row, "fixedExpand", scope);
        string expandScope = $"{scope}.fixedExpand";
        var expand = ReadAction(expanded, expandScope);
        var passed = Field(Field(expanded, "handoff", expandScope), "passed", $"{expandScope}.handoff");
        if (passed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException($"{expandScope}.handoff.passed: expected a boolean.");

        return new(seed, baseline, fitted, score, expand.TestMse - quadratic.TestMse,
            expand.ValidationMse - quadratic.ValidationMse, expected, quadratic, expand, !passed.GetBoolean());
    }

    private static ActionMse ReadAction(JsonElement action, string scope) =>
        new(Mse(action, "testMse", scope), Mse(action, "validationMse", scope));

    private static double Mse(JsonElement parent, string name, string scope)
    {
        var value = Field(parent, name, scope);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double mse) ||
            !double.IsFinite(mse) || mse < 0)
            throw new InvalidDataException($"{scope}.{name}: expected a finite nonnegative MSE.");
        return mse;
    }

    private static int Integer(JsonElement parent, string name, string scope)
    {
        var value = Field(parent, name, scope);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
            throw new InvalidDataException($"{scope}.{name}: expected a JSON integer.");
        return number;
    }

    private static JsonElement.ArrayEnumerator Array(JsonElement value, string scope)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{scope}: expected an array.");
        return value.EnumerateArray();
    }

    private static JsonElement Field(JsonElement parent, string name, string scope)
    {
        if (parent.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{scope}: expected an object.");
        JsonElement result = default;
        foreach (var field in parent.EnumerateObject())
        {
            if (!field.NameEquals(name))
                continue;
            if (result.ValueKind != JsonValueKind.Undefined)
                throw new InvalidDataException($"{scope}.{name}: duplicate field.");
            result = field.Value;
        }
        return result.ValueKind != JsonValueKind.Undefined ? result :
            throw new InvalidDataException($"{scope}.{name}: missing field.");
    }

    private static void RequireAll(int[] expected, IEnumerable<int> actual, string message)
    {
        int[] missing = expected.Except(actual).ToArray();
        if (missing.Length != 0)
            throw new InvalidDataException($"{message}: {string.Join(", ", missing)}.");
    }
}
