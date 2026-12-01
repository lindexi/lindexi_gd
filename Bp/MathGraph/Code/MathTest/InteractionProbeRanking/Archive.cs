using System.Security.Cryptography;
using System.Text.Json;

namespace MathGraph.InteractionProbeRanking;

internal enum ProbeSelection { Quadratic, Expand }

internal sealed record ActionMse(double ValidationMse, double TestMse);
internal sealed record SeedResult(int Seed, double BaselineMse, double FittedMse, double? S, double T,
    double V, string OriginalSelection, ActionMse FixedQuadratic, ActionMse AlwaysExpand);
internal sealed record RankingConfiguration(int[] WarmupUpdates, int[] Seeds, double BaselineMseFloor,
    double OldFittedMseRatio, string Score, string TestAdvantage, string ValidationAdvantage,
    string OutcomeTieRule, string LeaveOneOutScope);
internal sealed record InputIdentity(string FileName, string Sha256);
internal sealed record RankingReport(InputIdentity Input, RankingConfiguration Configuration, CheckpointReport[] Checkpoints);

internal static class Archive
{
    internal const double BaselineMseFloor = 1e-24;
    internal const double OldFittedMseRatio = 0.95;
    internal static ReadOnlySpan<int> ExpectedCheckpoints => [64, 256];
    internal static ReadOnlySpan<int> ExpectedSeeds =>
        [827, 829, 839, 853, 857, 859, 863, 877, 881, 883, 887, 907, 911, 919, 929, 937];

    internal static RankingReport Analyze(ReadOnlyMemory<byte> bytes, string fileName)
    {
        using var document = JsonDocument.Parse(bytes);
        var checkpoints = Property(document.RootElement, "checkpoints", JsonValueKind.Array, "archive");
        var groups = new SortedDictionary<int, CheckpointReport>();
        foreach (var checkpoint in checkpoints.EnumerateArray())
        {
            var updates = Integer(checkpoint, "warmupUpdates", "checkpoint");
            if (!ExpectedCheckpoints.Contains(updates) || groups.ContainsKey(updates))
            {
                throw new InvalidDataException($"Unexpected or repeated checkpoint {updates}.");
            }

            var context = $"checkpoint {updates}";
            var seeds = Property(checkpoint, "seeds", JsonValueKind.Array, context);
            var rows = new SortedDictionary<int, SeedResult>();
            foreach (var row in seeds.EnumerateArray())
            {
                var seed = Integer(row, "seed", context);
                if (!ExpectedSeeds.Contains(seed) || rows.ContainsKey(seed))
                {
                    throw new InvalidDataException($"{context}: unexpected or repeated seed {seed}.");
                }

                rows.Add(seed, ReadSeed(row, seed, $"{context}, seed {seed}"));
            }

            foreach (var expected in ExpectedSeeds)
            {
                if (!rows.ContainsKey(expected))
                {
                    throw new InvalidDataException($"{context}: missing seed {expected}.");
                }
            }

            groups.Add(updates, Ranking.Summarize(updates, rows.Values.ToArray()));
        }

        foreach (var expected in ExpectedCheckpoints)
        {
            if (!groups.ContainsKey(expected))
            {
                throw new InvalidDataException($"Missing checkpoint {expected}.");
            }
        }

        return new(new(fileName, Convert.ToHexStringLower(SHA256.HashData(bytes.Span))),
            new(ExpectedCheckpoints.ToArray(), ExpectedSeeds.ToArray(), BaselineMseFloor, OldFittedMseRatio,
                "(baselineMse - fittedMse) / baselineMse; null if baselineMse <= baselineMseFloor",
                "alwaysExpand.testMse - fixedQuadratic.testMse",
                "alwaysExpand.validationMse - fixedQuadratic.validationMse",
                "T == 0 is separate from both outcome classes",
                "Delete one rankable seed at a time and recompute ranks; this is not a confidence interval"),
            groups.Values.ToArray());
    }

    internal static ProbeSelection Select(double baselineMse, double fittedMse) =>
        baselineMse > BaselineMseFloor && fittedMse < OldFittedMseRatio * baselineMse
            ? ProbeSelection.Quadratic : ProbeSelection.Expand;

    private static SeedResult ReadSeed(JsonElement row, int seed, string context)
    {
        var probe = Property(row, "probe", JsonValueKind.Object, context);
        var baseline = Mse(probe, "baselineMse", context + ".probe");
        var fitted = Mse(probe, "fittedMse", context + ".probe");
        var selection = Property(probe, "selection", JsonValueKind.String, context + ".probe").GetString();
        var expected = Select(baseline, fitted).ToString();
        if (selection != expected)
        {
            throw new InvalidDataException($"{context}: probe.selection must be {expected}, got '{selection}'.");
        }

        double? score = baseline > BaselineMseFloor ? (baseline - fitted) / baseline : null;
        if (score is double value && !double.IsFinite(value))
        {
            throw new InvalidDataException($"{context}: probe score is not finite.");
        }

        var quadratic = ReadAction(row, "fixedQuadratic", context);
        var expand = ReadAction(row, "alwaysExpand", context);
        return new(seed, baseline, fitted, score, expand.TestMse - quadratic.TestMse,
            expand.ValidationMse - quadratic.ValidationMse, expected, quadratic, expand);
    }

    private static ActionMse ReadAction(JsonElement row, string name, string context)
    {
        var action = Property(row, name, JsonValueKind.Object, context);
        return new(Mse(action, "validationMse", $"{context}.{name}"), Mse(action, "testMse", $"{context}.{name}"));
    }

    private static JsonElement Property(JsonElement element, string name, JsonValueKind kind, string context)
    {
        JsonElement value = default;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals(name))
                {
                    if (value.ValueKind != JsonValueKind.Undefined)
                    {
                        throw new InvalidDataException($"{context}: repeated field '{name}'.");
                    }

                    value = property.Value;
                }
            }
        }

        return value.ValueKind == kind ? value : throw new InvalidDataException($"{context}: '{name}' must be {kind}.");
    }

    private static int Integer(JsonElement element, string name, string context)
    {
        if (!Property(element, name, JsonValueKind.Number, context).TryGetInt32(out var value))
        {
            throw new InvalidDataException($"{context}: '{name}' must be a 32-bit integer.");
        }

        return value;
    }

    private static double Mse(JsonElement element, string name, string context)
    {
        if (!Property(element, name, JsonValueKind.Number, context).TryGetDouble(out var value)
            || !double.IsFinite(value) || value < 0)
        {
            throw new InvalidDataException($"{context}: '{name}' must be a finite nonnegative MSE.");
        }

        return value;
    }
}
