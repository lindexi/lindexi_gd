using System.Text.Json;

namespace MathGraph.RidgeDuelGap;

internal sealed record Deployment(string Model, int Parameters, int DeployedTaskUpdates, int FollowupUpdates,
    int ChargedTaskUpdates, int ChargedUpdatesIncludingLocal, int HandoffCost, int CommittedBeforeFollowup,
    int FollowupCost, int ActualCost, int Remainder);
internal sealed record Arm(double Test, double Validation, Deployment Deployment);
internal sealed record Pilot(double ExpansionMse, double OperatorMse, int ExpansionUpdates, int OperatorUpdates,
    int ExpansionCostIncludingHandoff, int OperatorCost, int DecisionEvaluationCost, int DecisionSamples);
internal sealed record Seed(int Number, string Decision, bool HandoffPassed, double PortRmse, Pilot? Pilot,
    Arm FixedOperator, Arm FixedExpansion, Arm Duel);

internal static class Archive
{
    private static readonly int[] Seeds =
        [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279];
    private static readonly int[] Checkpoints = [64, 256];

    private const int Budget = 270_000;
    private const int PilotBudget = 83_072;
    private const int BatchSize = 16;
    private const int DecisionSamples = 32;
    private const int RootParameters = 24;
    private const int OperatorParameters = 25;
    private const int ExpansionParameters = 44;
    private const int TaskDomain = 6;
    private const int LocalDomain = 7;
    private const int DecisionDomain = 32;
    private const double PortThreshold = 0.1;

    internal const string Forced = "ForcedOperatorHandoffFailed";
    internal const string ExpansionWon = "ExpansionWon";
    internal const string OperatorWon = "OperatorWon";
    internal const string OperatorTie = "OperatorWonTie";
    internal static int SeedCount => Seeds.Length;

    internal static Checkpoint[] Read(JsonElement root)
    {
        var protocol = root.GetProperty("protocol");
        Require(protocol.GetProperty("task").GetString() == "ridge" && protocol.GetProperty("fixedPoint").GetString() == "E",
            "Expected the ridge task with fixed E.");
        Expect(protocol, "budgetPerArm", Budget);
        Expect(protocol, "pilotLimitPerCandidate", PilotBudget);
        Expect(protocol, "batchSize", BatchSize);
        Expect(protocol, "taskDomain", TaskDomain);
        Expect(protocol, "localDomain", LocalDomain);
        Require(Mse(protocol.GetProperty("portRmseThreshold")) == PortThreshold, "Unexpected handoff threshold.");
        foreach (var (name, domain, size) in new[] { ("train", 1, 96), ("calibration", 31, 96),
                     ("decision", DecisionDomain, DecisionSamples), ("validation", 2, 192), ("test", 3, 512) })
        {
            var set = protocol.GetProperty(name);
            Expect(set, "domain", domain);
            Expect(set, "size", size);
        }

        return Order(root.GetProperty("checkpoints"), "warmupUpdates", Checkpoints).Select(checkpoint =>
        {
            int warmup = checkpoint.GetProperty("warmupUpdates").GetInt32();
            var rows = OrderSeeds(checkpoint.GetProperty("seeds")).Select(row =>
            {
                try
                {
                    return ReadSeed(row);
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException)
                {
                    throw new InvalidDataException($"Checkpoint {warmup}, seed {row.GetProperty("seed")}: {ex.Message}", ex);
                }
            }).ToArray();
            var selections = checkpoint.GetProperty("selections");
            Expect(selections, "expansionWins", rows.Count(row => row.Decision == ExpansionWon));
            Expect(selections, "operatorWinsAfterComparison", rows.Count(row => row.Decision == OperatorWon));
            Expect(selections, "pilotTiesSelectedOperator", rows.Count(row => row.Decision == OperatorTie));
            Expect(selections, "handoffFailuresForcedOperator", rows.Count(row => row.Decision == Forced));
            return GapAnalysis.Summarize(warmup, rows, checkpoint);
        }).ToArray();
    }

    internal static JsonElement[] OrderSeeds(JsonElement rows) => Order(rows, "seed", Seeds);

    private static JsonElement[] Order(JsonElement array, string key, int[] expected)
    {
        var byKey = new Dictionary<int, JsonElement>();
        foreach (var item in array.EnumerateArray())
        {
            int value = item.GetProperty(key).GetInt32();
            Require(expected.Contains(value), $"Unexpected {key}: {value}.");
            Require(byKey.TryAdd(value, item), $"Duplicate {key}: {value}.");
        }
        Require(byKey.Count == expected.Length, $"Missing {key}: {string.Join(", ", expected.Except(byKey.Keys))}.");
        return expected.Select(value => byKey[value]).ToArray();
    }

    internal static Seed ReadSeed(JsonElement row)
    {
        int seed = row.GetProperty("seed").GetInt32();
        string? decision = row.GetProperty("duelSelection").GetString();
        var q = row.GetProperty("fixedOperator");
        var x = row.GetProperty("fixedExpansion");
        var d = row.GetProperty("duel");
        var fixedHandoff = ReadHandoff(x.GetProperty("cost").GetProperty("handoff"));
        var duelCost = d.GetProperty("cost");
        var duelHandoff = ReadHandoff(duelCost.GetProperty("handoff"));
        Require(fixedHandoff == duelHandoff, "The fixed expansion and duel handoffs differ.");
        var pilot = ReadPilot(duelCost.GetProperty("pilot"), duelHandoff);
        string expected = pilot is null ? Forced : pilot.ExpansionMse < pilot.OperatorMse ? ExpansionWon
            : pilot.ExpansionMse == pilot.OperatorMse ? OperatorTie : OperatorWon;
        Require(decision == expected, $"Archived decision '{decision}' disagrees with handoff/pilot; expected '{expected}'.");
        bool selectExpansion = decision == ExpansionWon;
        var fixedOperator = ReadArm(q, OperatorParameters, null, null, 0);
        var fixedExpansion = ReadArm(x, fixedHandoff.Passed ? ExpansionParameters : RootParameters, fixedHandoff, null, 0);
        var duel = ReadArm(d, selectExpansion ? ExpansionParameters : OperatorParameters, duelHandoff, pilot,
            (selectExpansion ? pilot?.ExpansionUpdates : pilot?.OperatorUpdates) ?? 0);
        var agreement = row.GetProperty("pilotAgreement");
        if (pilot is null)
        {
            Require(agreement.ValueKind == JsonValueKind.Null, "Forced operator must have no pilot agreement.");
        }
        else
        {
            bool tie = fixedOperator.Test == fixedExpansion.Test;
            bool expansionLower = fixedExpansion.Test < fixedOperator.Test;
            Require(agreement.GetProperty("fixedTestWinner").GetString() == (tie ? "Tie" : expansionLower ? "Expansion" : "Operator"),
                "Archived agreement has a different fixed test winner.");
            var selectedLower = agreement.GetProperty("selectedLowerTestMse");
            Require(tie ? selectedLower.ValueKind == JsonValueKind.Null : selectedLower.GetBoolean() == (expansionLower == selectExpansion),
                "Archived agreement disagrees with actual selection.");
        }
        return new(seed, expected, duelHandoff.Passed, duelHandoff.Rmse, pilot, fixedOperator, fixedExpansion, duel);
    }

    private sealed record Handoff(double Rmse, bool Passed, int Cost, int LocalUpdates);

    private static Handoff ReadHandoff(JsonElement handoff)
    {
        var port = handoff.GetProperty("portRmse");
        Require(port.GetArrayLength() == 1, "Fixed E must have one handoff port.");
        double rmse = Mse(port[0]);
        bool passed = handoff.GetProperty("passed").GetBoolean();
        Require(passed == (rmse <= PortThreshold), "Archived handoff flag disagrees with port RMSE.");
        var cost = handoff.GetProperty("cost");
        const int trace = 96 * RootParameters;
        const int localUpdates = 128;
        Expect(cost, "trainTraceCost", trace);
        Expect(cost, "calibrationTraceCost", trace);
        Expect(cost, "calibrationEvaluationCost", trace);
        int total = 3 * trace + Segment(cost.GetProperty("localTraining"), RootParameters, LocalDomain, 0, localUpdates);
        Expect(cost, "total", total);
        return new(rmse, passed, total, localUpdates);
    }

    private static Pilot? ReadPilot(JsonElement pilot, Handoff handoff)
    {
        if (!handoff.Passed)
        {
            Require(pilot.ValueKind == JsonValueKind.Null, "Failed handoff must not have a pilot.");
            return null;
        }
        var x = Candidate(pilot.GetProperty("expansion"), ExpansionParameters, handoff.Cost);
        var q = Candidate(pilot.GetProperty("operator"), OperatorParameters, 0);
        var evaluation = pilot.GetProperty("evaluation");
        Expect(evaluation, "domain", DecisionDomain);
        Expect(evaluation, "samples", DecisionSamples);
        Expect(evaluation, "expansionCost", DecisionSamples * ExpansionParameters);
        Expect(evaluation, "operatorCost", DecisionSamples * OperatorParameters);
        int decisionCost = DecisionSamples * (ExpansionParameters + OperatorParameters);
        Expect(evaluation, "total", decisionCost);
        return new(x.Mse, q.Mse, x.Updates, q.Updates, x.Cost, q.Cost, decisionCost, DecisionSamples);
    }

    private static (double Mse, int Updates, int Cost) Candidate(JsonElement entry, int parameters, int upfront)
    {
        int updates = (PilotBudget - upfront) / UnitCost(parameters);
        int total = upfront + Segment(entry.GetProperty("training"), parameters, TaskDomain, 0, updates);
        Expect(entry, "limit", PilotBudget);
        Expect(entry, "upfrontCost", upfront);
        Expect(entry, "cost", total);
        Expect(entry, "remainder", PilotBudget - total);
        return (Mse(entry.GetProperty("decisionMse")), updates, total);
    }

    private static Arm ReadArm(JsonElement arm, int parameters, Handoff? handoff, Pilot? pilot, int start)
    {
        var cost = arm.GetProperty("cost");
        if (handoff is null) Require(cost.GetProperty("handoff").ValueKind == JsonValueKind.Null, "Operator baseline has a handoff.");
        if (pilot is null) Require(cost.GetProperty("pilot").ValueKind == JsonValueKind.Null, "Unexpected pilot.");
        Expect(cost, "decisionSamples", pilot?.DecisionSamples ?? 0);
        Expect(cost, "decisionEvaluationCost", pilot?.DecisionEvaluationCost ?? 0);
        CheckPilotMse(cost, "expansionPilotMse", pilot?.ExpansionMse);
        CheckPilotMse(cost, "operatorPilotMse", pilot?.OperatorMse);
        int committed = pilot is null ? handoff?.Cost ?? 0
            : pilot.ExpansionCostIncludingHandoff + pilot.OperatorCost + pilot.DecisionEvaluationCost;
        int available = Budget - committed;
        int followup = available / UnitCost(parameters);
        int followupCost = Segment(cost.GetProperty("followup"), parameters, TaskDomain, start, followup);
        int chargedUpdates = followup + (pilot?.ExpansionUpdates ?? 0) + (pilot?.OperatorUpdates ?? 0);
        int chargedWithLocal = chargedUpdates + (handoff?.LocalUpdates ?? 0);
        int actualCost = committed + followupCost;
        Expect(cost, "limit", Budget);
        Expect(cost, "committedBeforeFollowup", committed);
        Expect(cost, "availableForFollowup", available);
        Expect(cost, "chargedTaskUpdates", chargedUpdates);
        Expect(cost, "chargedUpdatesIncludingLocal", chargedWithLocal);
        Expect(cost, "deployedTaskUpdates", start + followup);
        Expect(cost, "actualCost", actualCost);
        Expect(cost, "remainder", Budget - actualCost);
        string model = parameters == RootParameters ? "root" : parameters == ExpansionParameters ? "expandedE" : "localProductE";
        Require(arm.GetProperty("deployment").GetString() == model, $"Expected deployment '{model}'.");
        return new(Mse(arm.GetProperty("testMse")), Mse(arm.GetProperty("validationMse")),
            new(model, parameters, start + followup, followup, chargedUpdates, chargedWithLocal, handoff?.Cost ?? 0,
                committed, followupCost, actualCost, Budget - actualCost));
    }

    private static void CheckPilotMse(JsonElement cost, string name, double? expected)
    {
        var value = cost.GetProperty(name);
        Require(expected is null ? value.ValueKind == JsonValueKind.Null : Mse(value) == expected.Value,
            $"Unexpected {name}: {value}.");
    }

    private static int UnitCost(int parameters) => (BatchSize + 1) * parameters;

    private static int Segment(JsonElement segment, int parameters, int domain, int start, int updates)
    {
        int unit = UnitCost(parameters);
        Expect(segment, "parameters", parameters);
        Expect(segment, "domain", domain);
        Expect(segment, "startUpdate", start);
        Expect(segment, "updates", updates);
        Expect(segment, "endUpdateExclusive", start + updates);
        Expect(segment, "unitCost", unit);
        Expect(segment, "cost", updates * unit);
        return updates * unit;
    }

    internal static double Mse(JsonElement value)
    {
        Require(value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double mse) && double.IsFinite(mse) && mse >= 0,
            $"Expected a finite nonnegative loss/RMSE, found {value}.");
        return value.GetDouble();
    }

    internal static void Expect(JsonElement item, string field, int expected)
    {
        int actual = item.GetProperty(field).GetInt32();
        Require(actual == expected, $"{field}: expected {expected}, got {actual}.");
    }

    internal static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }
}
