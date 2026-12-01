using System.Text.Json;

namespace MathGraph.InteractionDuelGap;

internal enum Decision { HandoffFailedForcedOperator, QualifiedSelectedOperator, QualifiedSelectedExpansion }

internal sealed record DeploymentCost(string Deployment, int DeployedTaskUpdates, int ChargedTaskUpdates,
    int ChargedUpdatesIncludingLocal, int ActualCost, int CommittedBeforeFollowup, int Remainder);
internal sealed record Outcome(DeploymentCost Ledger, double TestMse, double ValidationMse);
internal sealed record SeedRow(int Seed, Decision Decision, bool HandoffPassed, double PortRmse, double? ExpansionPilotMse,
    double? OperatorPilotMse, bool DecisionTie, Outcome FixedOperator, Outcome FixedExpansion, Outcome Duel);
internal sealed record PairSummary(int Pairs, double MeanDifference, double MedianDifference, int Wins, int Ties, int Losses);
internal sealed record Checkpoint(int WarmupUpdates, SeedRow[] Seeds, PairSummary DuelMinusFixedOperator, PairSummary DuelMinusFixedExpansion);

internal static class Archive
{
    private static readonly int[] Seeds = [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279];
    internal const int SeedCount = 16;
    private const int Budget = 270000, PilotLimit = 83072, BatchSize = 16, LocalUpdates = 128, HandoffSamples = 96, DecisionSamples = 32;
    private const int Root = 24, Operator = 25, Expansion = 44;
    private const double PortThreshold = 0.1;
    private const int TraceCost = HandoffSamples * Root * 2, PortCost = HandoffSamples * Root;
    private const int HandoffTotal = TraceCost + PortCost + LocalUpdates * Root * (BatchSize + 1);
    private const int ExpansionPilotUpdates = (PilotLimit - HandoffTotal) / (Expansion * (BatchSize + 1));
    private const int OperatorPilotUpdates = PilotLimit / (Operator * (BatchSize + 1));
    private const int ExpansionPilotCost = ExpansionPilotUpdates * Expansion * (BatchSize + 1);
    private const int OperatorPilotCost = OperatorPilotUpdates * Operator * (BatchSize + 1);
    private const int PilotTotal = ExpansionPilotCost + OperatorPilotCost + DecisionSamples * (Expansion + Operator);

    internal static Checkpoint[] Read(ReadOnlyMemory<byte> utf8)
    {
        using var document = JsonDocument.Parse(utf8);
        var archive = new Field(document.RootElement, "$");
        archive.CheckJson();
        var config = archive.Get("configuration");
        config.Get("task").Expect("interaction");
        config.Get("fixedPoint").Expect("E");
        config.Get("budgetPerStrategy").Expect(Budget);
        config.Get("pilotLimitPerCandidate").Expect(PilotLimit);
        config.Get("batchSize").Expect(BatchSize);
        config.Get("portRmseThreshold").Expect(PortThreshold);
        config.Get("localUpdates").Expect(LocalUpdates);
        config.Get("rootParameters").Expect(Root);
        config.Get("operatorParameters").Expect(Operator);
        config.Get("expansionParameters").Expect(Expansion);
        config.Get("handoff").Get("samples").Expect(HandoffSamples);
        config.Get("decision").Get("samples").Expect(DecisionSamples);

        var checkpoints = archive.Get("checkpoints").Items().Select(ReadCheckpoint).OrderBy(x => x.WarmupUpdates).ToArray();
        if (!checkpoints.Select(x => x.WarmupUpdates).SequenceEqual([64, 256]))
            throw new JsonException("Expected one checkpoint each at 64 and 256 updates.");
        return checkpoints;
    }

    private static Checkpoint ReadCheckpoint(Field field)
    {
        var warmup = field.Get("warmupUpdates").Int();
        var rows = field.Get("seeds").Items().Select(row => ReadRow(row, warmup)).OrderBy(row => row.Seed).ToArray();
        if (!rows.Select(row => row.Seed).SequenceEqual(Seeds))
            throw field.Error("expected exactly the 16 distinct protocol seeds");

        var selections = field.Get("selections");
        foreach (var decision in Enum.GetValues<Decision>())
        {
            var key = JsonNamingPolicy.CamelCase.ConvertName(decision.ToString());
            selections.Get(key).Expect(rows.Count(row => row.Decision == decision));
        }
        selections.Get("qualified").Expect(rows.Count(row => row.HandoffPassed));
        selections.Get("pilotDecisionTies").Expect(rows.Count(row => row.DecisionTie));

        var primary = field.Get("test").Get("primary");
        return new(warmup, rows, ReadPair(primary.Get("duelMinusFixedOperator")), ReadPair(primary.Get("duelMinusFixedExpansion")));
    }

    private static SeedRow ReadRow(Field row, int warmup)
    {
        var seed = row.Get("seed").Int();
        row.Get("warmupUpdates").Expect(warmup);
        var portRmse = row.Get("portRmse").Mse();
        var passed = portRmse <= PortThreshold;
        row.Get("handoffPassed").Expect(passed);
        var expansionPilot = row.Get("expansionPilotMse");
        var operatorPilot = row.Get("operatorPilotMse");
        double? e = null, q = null;
        if (passed)
        {
            e = expansionPilot.Mse();
            q = operatorPilot.Mse();
        }
        else
        {
            expansionPilot.ExpectNull();
            operatorPilot.ExpectNull();
        }

        var decision = Decide(passed, e, q);
        var tie = passed && e == q;
        row.Get("duelDecision").Expect(decision.ToString());
        row.Get("decisionTie").Expect(tie);
        var selectedExpansion = decision == Decision.QualifiedSelectedExpansion;
        _ = ReadOutcome(row.Get("continue"), Root, handoff: false, pilot: false);
        var fixedOperator = ReadOutcome(row.Get("fixedOperator"), Operator, handoff: false, pilot: false);
        var fixedExpansion = ReadOutcome(row.Get("fixedExpansion"), passed ? Expansion : Root, handoff: true, pilot: false);
        var duel = ReadOutcome(row.Get("duel"), selectedExpansion ? Expansion : Operator, handoff: true, pilot: passed);

        var postHoc = row.Get("postHocFixedActions");
        if (!passed)
            postHoc.ExpectNull();
        else
        {
            var eq = fixedExpansion.TestMse == fixedOperator.TestMse;
            var expansionWins = fixedExpansion.TestMse < fixedOperator.TestMse;
            postHoc.Get("fullBudgetTestWinner").Expect(eq ? "Tie" : expansionWins ? "Expansion" : "Operator");
            var match = postHoc.Get("matchesDecision");
            if (eq) match.ExpectNull();
            else match.Expect(selectedExpansion == expansionWins);
        }

        return new(seed, decision, passed, portRmse, e, q, tie, fixedOperator, fixedExpansion, duel);
    }

    internal static Decision Decide(bool passed, double? expansion, double? localOperator) => !passed
        ? Decision.HandoffFailedForcedOperator
        : expansion < localOperator ? Decision.QualifiedSelectedExpansion : Decision.QualifiedSelectedOperator;

    private static Outcome ReadOutcome(Field field, int parameters, bool handoff, bool pilot)
    {
        var deployment = parameters switch { Root => "Root", Operator => "LocalOperator", _ => "ExpandedE" };
        field.Get("deployment").Expect(deployment);
        var cost = field.Get("cost");
        cost.Get("limit").Expect(Budget);
        var handoffField = cost.Get("handoff");
        if (handoff)
        {
            handoffField.Get("traceCost").Expect(TraceCost);
            handoffField.Get("localUpdates").Expect(LocalUpdates);
            handoffField.Get("localTrainingCost").Expect(LocalUpdates * Root * (BatchSize + 1));
            handoffField.Get("portEvaluationCost").Expect(PortCost);
            handoffField.Get("total").Expect(HandoffTotal);
        }
        else handoffField.ExpectNull();

        var pilotField = cost.Get("pilot");
        var start = 0;
        if (pilot)
        {
            pilotField.Get("limitPerCandidate").Expect(PilotLimit);
            CheckSegment(pilotField.Get("expansion"), Expansion, 0, ExpansionPilotUpdates);
            CheckSegment(pilotField.Get("operator"), Operator, 0, OperatorPilotUpdates);
            pilotField.Get("decisionSamples").Expect(DecisionSamples);
            pilotField.Get("expansionEvaluationCost").Expect(DecisionSamples * Expansion);
            pilotField.Get("operatorEvaluationCost").Expect(DecisionSamples * Operator);
            pilotField.Get("evaluationCost").Expect(DecisionSamples * (Expansion + Operator));
            pilotField.Get("total").Expect(PilotTotal);
            cost.Get("expansionPilotCostIncludingHandoff").Expect(ExpansionPilotCost + HandoffTotal);
            cost.Get("expansionPilotRemainder").Expect(PilotLimit - ExpansionPilotCost - HandoffTotal);
            cost.Get("operatorPilotRemainder").Expect(PilotLimit - OperatorPilotCost);
            start = parameters == Expansion ? ExpansionPilotUpdates : OperatorPilotUpdates;
        }
        else
        {
            pilotField.ExpectNull();
            cost.Get("expansionPilotCostIncludingHandoff").ExpectNull();
            cost.Get("expansionPilotRemainder").ExpectNull();
            cost.Get("operatorPilotRemainder").ExpectNull();
        }

        var committed = (handoff ? HandoffTotal : 0) + (pilot ? PilotTotal : 0);
        var unit = parameters * (BatchSize + 1);
        var available = Budget - committed;
        var followup = available / unit;
        var deployed = start + followup;
        var charged = followup + (pilot ? ExpansionPilotUpdates + OperatorPilotUpdates : 0);
        var chargedIncludingLocal = charged + (handoff ? LocalUpdates : 0);
        var actual = committed + followup * unit;
        var remainder = Budget - actual;
        CheckSegment(cost.Get("followup"), parameters, start, followup);
        cost.Get("committedBeforeFollowup").Expect(committed);
        cost.Get("budgetBeforeFollowup").Expect(available);
        cost.Get("deployedTaskUpdates").Expect(deployed);
        cost.Get("chargedTaskUpdates").Expect(charged);
        cost.Get("chargedUpdatesIncludingLocal").Expect(chargedIncludingLocal);
        cost.Get("actualCost").Expect(actual);
        cost.Get("remainder").Expect(remainder);

        return new(new(deployment, deployed, charged, chargedIncludingLocal, actual, committed, remainder),
            field.Get("testMse").Mse(), field.Get("validationMse").Mse());
    }

    private static void CheckSegment(Field segment, int parameters, int start, int updates)
    {
        var unit = parameters * (BatchSize + 1);
        segment.Get("parameters").Expect(parameters);
        segment.Get("startUpdate").Expect(start);
        segment.Get("updates").Expect(updates);
        segment.Get("unitCost").Expect(unit);
        segment.Get("endUpdateExclusive").Expect(start + updates);
        segment.Get("cost").Expect(updates * unit);
    }

    private static PairSummary ReadPair(Field field) => new(field.Get("pairs").Int(), field.Get("meanDifference").Number(),
        field.Get("medianDifference").Number(), field.Get("wins").Int(), field.Get("ties").Int(), field.Get("losses").Int());

    private readonly record struct Field(JsonElement Element, string Path)
    {
        internal JsonException Error(string message) => new($"{Path}: {message}.");

        internal Field Get(string key) => Element.ValueKind == JsonValueKind.Object && Element.TryGetProperty(key, out var value)
            ? new(value, $"{Path}.{key}") : throw Error($"missing property '{key}' or not an object");

        internal IEnumerable<Field> Items()
        {
            if (Element.ValueKind != JsonValueKind.Array) throw Error("expected array");
            var path = Path;
            return Element.EnumerateArray().Select((item, index) => new Field(item, $"{path}[{index}]"));
        }

        internal int Int() => Element.ValueKind == JsonValueKind.Number && Element.TryGetInt32(out var n)
            ? n : throw Error("expected integer");

        internal double Number() => Element.ValueKind == JsonValueKind.Number && Element.TryGetDouble(out var n) && double.IsFinite(n)
            ? n : throw Error("expected finite number");

        internal double Mse()
        {
            var n = Number();
            return n >= 0 ? n : throw Error("expected nonnegative value");
        }

        internal void Expect(int expected) { if (Int() != expected) throw Error($"expected {expected}"); }
        internal void Expect(double expected) { if (Number() != expected) throw Error($"expected {expected:R}"); }
        internal void Expect(bool expected) { if (Element.ValueKind != (expected ? JsonValueKind.True : JsonValueKind.False)) throw Error($"expected {expected}"); }
        internal void Expect(string expected) { if (Element.ValueKind != JsonValueKind.String || !Element.ValueEquals(expected)) throw Error($"expected '{expected}'"); }
        internal void ExpectNull() { if (Element.ValueKind != JsonValueKind.Null) throw Error("expected null"); }

        internal void CheckJson()
        {
            switch (Element.ValueKind)
            {
                case JsonValueKind.Object:
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var property in Element.EnumerateObject())
                    {
                        if (!keys.Add(property.Name)) throw Error($"duplicate property '{property.Name}'");
                        new Field(property.Value, $"{Path}.{property.Name}").CheckJson();
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in Items()) item.CheckJson();
                    break;
                case JsonValueKind.Number:
                    _ = Number();
                    break;
            }
        }
    }
}
