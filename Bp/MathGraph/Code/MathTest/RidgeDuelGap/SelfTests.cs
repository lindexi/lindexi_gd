using System.Text.Json;
using System.Text.Json.Nodes;

namespace MathGraph.RidgeDuelGap;

internal static class SelfTests
{
    private static readonly int[] SeedNumbers =
        [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279];

    internal static void Run()
    {
        CheckLoss(2, 1, 4, false, 2, 1, 3);
        CheckLoss(2, 1, 0.5, false, -1.5, 1, -0.5);
        CheckLoss(2, 1, 3, true, 2, 0, 2);
        CheckLoss(2, 1, 0.5, true, -0.5, 0, -0.5);

        var forced = Row.Measure(Archive.ReadSeed(Element(Fixture(1163, false))));
        Archive.Require(forced.DuelSelection == Archive.Forced && forced.Group == GapAnalysis.ForcedGroup && forced.Pilot is null
            && forced.Test.R == 1 && forced.Test.P == 2 && forced.Test.O == 1 && forced.FixedExpansionFellBackToRoot
            && forced.FixedExpansionDeployment.DeployedTaskUpdates == 516 && forced.DuelDeployment.DeployedTaskUpdates == 496
            && forced.DuelDeployment.ActualCost == 269_936, "Forced operator still compares against the fixed expansion fallback.");

        var tie = Row.Measure(Archive.ReadSeed(Element(Fixture(1171, true))));
        Archive.Require(tie.DuelSelection == Archive.OperatorTie && tie.Group == GapAnalysis.OperatorGroup && tie.Test.Q == tie.Test.X
            && tie.Test.K == 0 && tie.Test.R == 0 && tie.DuelDeployment.DeployedTaskUpdates == 434,
            "The decision tie deploys operator; the fixed tie is tracked separately.");
        var expand = Row.Measure(Archive.ReadSeed(Element(Fixture(1181, true, true))));
        Archive.Require(expand.DuelSelection == Archive.ExpansionWon && expand.Group == GapAnalysis.ExpansionGroup
            && expand.DuelDeployment.DeployedTaskUpdates == 168 && expand.SelectedFixedDeployment.DeployedTaskUpdates == 281,
            "Qualified expansion continues from the winning pilot.");

        var rows = Enumerable.Repeat(forced, 10).Concat(Enumerable.Repeat(tie, 6)).ToArray();
        var partition = GapAnalysis.PartitionRows(rows, row => row.Test);
        var empty = partition.Groups.Single(group => group.Group == GapAnalysis.ExpansionGroup);
        Archive.Require(empty.N == 0 && new[] { empty.K, empty.R, empty.G }.All(c => c == new Component(0, null, null, 0)),
            "Empty groups must have null means/medians and zero sums/contributions.");
        Archive.Require(partition.PilotComparison == new PilotComparisonCounts(6, 0, 0, 6) && partition.All.RPositive == 10,
            "The 10 forced gaps must not count as pilot errors.");
        foreach (var (component, expected) in new (Func<Summary, Component>, double)[] { (s => s.K, 1.25), (s => s.R, 0.625), (s => s.G, 1.875) })
        {
            GapAnalysis.CheckClose(partition.Groups.Sum(g => component(g).ContributionToCheckpointMean), expected, "Group weighted contribution");
            GapAnalysis.CheckClose(component(partition.All).Mean.GetValueOrDefault(), expected, "Checkpoint arithmetic mean");
        }
        Archive.Require(partition.All.KPositive == 10 && partition.All.KZero == 6 && partition.All.FixedActionTies == 6,
            "Signs and ties must be counted from rows.");

        var unordered = Archive.OrderSeeds(SeedArray(SeedNumbers.Reverse()));
        Archive.Require(unordered.Select(row => row.GetProperty("seed").GetInt32()).SequenceEqual(SeedNumbers), "Seed ordering.");
        Reject(() => Archive.OrderSeeds(SeedArray(SeedNumbers.SkipLast(1).Append(1163))), "Duplicate seed");
        Reject(() => Archive.OrderSeeds(SeedArray(SeedNumbers.SkipLast(1))), "Missing seed");
        Reject(() => Archive.OrderSeeds(SeedArray(SeedNumbers.SkipLast(1).Append(1278))), "Unexpected seed");
        using var badLoss = JsonDocument.Parse("1e999");
        Reject(() => Archive.Mse(badLoss.RootElement), "finite nonnegative");
        Reject(() => Archive.Mse(Element(JsonValue.Create(-1))), "finite nonnegative");

        var wrong = Fixture(1171, true);
        wrong["duelSelection"] = Archive.ExpansionWon;
        Reject(() => Archive.ReadSeed(Element(wrong)), "disagrees with handoff/pilot");
        wrong = Fixture(1163, false);
        ((JsonObject)((JsonObject)wrong["duel"]!)["cost"]!)["pilot"] = new JsonObject();
        Reject(() => Archive.ReadSeed(Element(wrong)), "must not have a pilot");
        wrong = Fixture(1163, false);
        ((JsonObject)wrong["fixedExpansion"]!)["deployment"] = "expandedE";
        Reject(() => Archive.ReadSeed(Element(wrong)), "Expected deployment 'root'");
        wrong = Fixture(1171, true);
        ((JsonObject)((JsonObject)wrong["duel"]!)["cost"]!)["operatorPilotMse"] = null;
        Reject(() => Archive.ReadSeed(Element(wrong)), "finite nonnegative");
        Console.WriteLine("SELF-TEST OK: gaps, signs, decisions, fallback, ties, empty groups, seed integrity, finite data and weighted identities.");
    }

    private static void CheckLoss(double q, double x, double d, bool expansion, double k, double r, double g)
    {
        var loss = Loss.Measure(q, x, d, expansion);
        Archive.Require((loss.K, loss.R, loss.G) == (k, r, g), "Incorrect gap decomposition.");
    }

    private static void Reject(Action action, string diagnostic)
    {
        try
        {
            action();
        }
        catch (InvalidDataException ex) when (ex.Message.Contains(diagnostic, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidOperationException($"Self-test expected rejection: {diagnostic}.");
    }

    private static JsonElement SeedArray(IEnumerable<int> seeds) => JsonSerializer.SerializeToElement(seeds.Select(seed => new { seed }));
    private static JsonElement Element(JsonNode? node) => JsonSerializer.SerializeToElement(node);

    private static JsonObject Fixture(int seed, bool passed, bool expand = false)
    {
        var handoff = new
        {
            portRmse = new[] { passed ? 0.1 : 0.12 }, passed,
            cost = new { trainTraceCost = 2304, calibrationTraceCost = 2304, localTraining = Segment(24, 7, 0, 128),
                calibrationEvaluationCost = 2304, total = 59136 }
        };
        var pilot = new
        {
            expansion = new { limit = 83072, upfrontCost = 59136, training = Segment(44, 6, 0, 32),
                decisionMse = expand ? 0.5 : 1, cost = 83072, remainder = 0 },
            @operator = new { limit = 83072, upfrontCost = 0, training = Segment(25, 6, 0, 195),
                decisionMse = 1, cost = 82875, remainder = 197 },
            evaluation = new { domain = 32, samples = 32, expansionCost = 1408, operatorCost = 800, total = 2208 }
        };
        return JsonSerializer.SerializeToNode(new
        {
            seed,
            duelSelection = passed ? expand ? Archive.ExpansionWon : Archive.OperatorTie : Archive.Forced,
            pilotAgreement = passed ? new { fixedTestWinner = expand ? "Expansion" : "Tie", selectedLowerTestMse = expand ? (bool?)true : null } : null,
            fixedOperator = Arm(25, 0, 635, 0, false, false, 2),
            fixedExpansion = Arm(passed ? 44 : 24, 0, passed ? 281 : 516, 59136, true, false, passed && !expand ? 2 : 1),
            duel = Arm(expand ? 44 : 25, passed ? expand ? 32 : 195 : 0, passed ? expand ? 136 : 239 : 496,
                passed ? 168155 : 59136, true, passed, passed ? 2 : 4)
        })!.AsObject();

        object Arm(int parameters, int start, int updates, int committed, bool hasHandoff, bool hasPilot, double mse)
        {
            int followupCost = updates * 17 * parameters;
            int charged = updates + (hasPilot ? 227 : 0);
            return new
            {
                cost = new
                {
                    limit = 270000, handoff = hasHandoff ? handoff : null, pilot = hasPilot ? pilot : null,
                    followup = Segment(parameters, 6, start, updates), decisionSamples = hasPilot ? 32 : 0,
                    decisionEvaluationCost = hasPilot ? 2208 : 0,
                    expansionPilotMse = hasPilot ? pilot.expansion.decisionMse : (double?)null,
                    operatorPilotMse = hasPilot ? pilot.@operator.decisionMse : (double?)null,
                    committedBeforeFollowup = committed, availableForFollowup = 270000 - committed,
                    chargedTaskUpdates = charged, chargedUpdatesIncludingLocal = charged + (hasHandoff ? 128 : 0),
                    deployedTaskUpdates = start + updates, actualCost = committed + followupCost, remainder = 270000 - committed - followupCost
                },
                validationMse = mse, testMse = mse,
                deployment = parameters == 44 ? "expandedE" : parameters == 25 ? "localProductE" : "root"
            };
        }
    }

    private static object Segment(int parameters, int domain, int startUpdate, int updates) => new
    {
        parameters, domain, startUpdate, updates, endUpdateExclusive = startUpdate + updates,
        unitCost = 17 * parameters, cost = updates * 17 * parameters
    };
}
