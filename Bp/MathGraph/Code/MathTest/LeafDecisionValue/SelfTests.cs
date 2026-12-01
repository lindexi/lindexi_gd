using System.Text.Json;
using System.Text.Json.Nodes;

namespace LeafDecisionValue;

internal static class SelfTests
{
    internal static void Run()
    {
        var (handoff, controls) = Fixture();
        var report = Analyze(handoff, controls);
        var forward = Pair(report, "forward");
        var reverse = Pair(report, "reverse");

        Equal(48, report.Pairs.Count, "pair count");
        Equal(6, report.Summaries.Length, "task-direction summary count");
        Equal(3, report.FailedExpansionCount, "failed expansion count");
        Equal(1, report.AllFailedPairCount, "all-failed pair count");
        Equal(true, reverse.FailedOverToContinue, "failure fallback");
        Equal(reverse.Continue, reverse.ExpansionChoice, "fallback action");
        Equal(9.0, reverse.RandomAllLeavesTestMse, "all draws fall back to continue");
        Equal<double?>(null, reverse.RandomEligibleLeavesTestMse, "conditional random expectation is absent");
        Equal<ObservedAction?>(null, reverse.SamePointQuadratic, "same-point comparison is absent");
        Equal("A", reverse.BestQuadratic.Point, "reverse quadratic stays in direction");
        Equal("C", forward.ExpansionChoice.Point, "forward expansion validation tie uses point order");
        Equal("C", forward.SamePointQuadratic?.Point, "same-point other family");
        Equal("C", forward.BestQuadratic.Point, "forward quadratic ignores reverse and uses point order");
        Equal(Input.Quadratic, forward.DeploymentChoice.Arm, "quadratic precedes expansion on a validation tie");
        Equal("C", forward.DeploymentChoice.Point, "deployment breaks ties within family by point order");
        Equal(Input.Continue, Pair(report, "forward", 23).DeploymentChoice.Arm, "continue wins a validation tie");
        Equal("C", Pair(report, "forward", 23).ExpansionChoice.Point, "expansion choice retained even when worse than continue");
        Equal(5.0, forward.RandomAllLeavesTestMse, "unconditional expectation includes failed draw");
        Equal<double?>(3.0, forward.RandomEligibleLeavesTestMse, "eligible-only expectation");

        var reverseSummary = report.Summaries.Single(item => item.Task == "affine" && item.Direction == "reverse");
        Equal(7, reverseSummary.Comparisons.ExpansionVsRandomEligibleLeaves.Denominator, "conditional denominator");
        Equal(7, reverseSummary.Comparisons.ExpansionVsSamePointQuadratic.Denominator, "same-point denominator");
        var vsContinue = reverseSummary.Comparisons.ExpansionVsContinue;
        Equal(8, vsContinue.Denominator, "unconditional denominator");
        Equal(1, vsContinue.Ties, "fallback counts as an unconditional tie");
        Equal(7, vsContinue.Wins, "win means lower test MSE");
        Equal(0, vsContinue.Losses, "loss count");

        Equal(270_000 * 7, forward.Costs.BudgetCap, "forward budget cap");
        Equal(270_000 * 5, reverse.Costs.BudgetCap, "reverse budget cap");
        Equal(34, forward.Costs.FailedHandoffActual, "failed forward arm pays handoff only");
        Equal(68, reverse.Costs.ExpansionActual, "all-failed direction still pays all handoffs");
        Equal(170 + (102 + 102 + 34) + 3 * 187, forward.Costs.EnumerationActual, "enumeration actual");
        Equal(forward.Costs.BudgetCap / 17 * 17, forward.Costs.LongContinueActual, "long control actual");
        Equal(false, forward.Costs.EnumerationActualEqualsLongContinueActual, "budget cap is not actual cost matching");
        Equal(false, forward.Costs.LongContinueReachedBudgetCap, "long arm has budget left");
        Equal(8L * 270_000 * 5, reverseSummary.Costs.Enumeration.BudgetCapTotal, "summary enumeration cap");
        Equal(8L * reverse.Costs.LongContinueActual, reverseSummary.Costs.LongContinue.ActualTotal, "summary long actual");

        SwapTests(handoff, Input.Expand, "C", "D");
        SwapTests(controls, Input.Quadratic, "C", "D");
        var swapped = Pair(Analyze(handoff, controls), "forward");
        Equal(forward.ExpansionChoice.Point, swapped.ExpansionChoice.Point, "expansion choice ignores test swaps");
        Equal(forward.BestQuadratic.Point, swapped.BestQuadratic.Point, "quadratic choice ignores test swaps");
        Equal((forward.DeploymentChoice.Arm, forward.DeploymentChoice.Point),
            (swapped.DeploymentChoice.Arm, swapped.DeploymentChoice.Point), "deployment ignores test swaps");
        Equal(2.0, swapped.ExpansionChoice.TestMse, "test outcome is taken after selection");

        Reject((h, _) => h.RemoveAt(0), "Missing row");
        Reject((h, _) => h.Add(h[0]?.DeepClone()), "duplicate row");
        Reject((h, _) => Row(h, Input.Expand, "C")["checkpointValidationMse"] = 0.25, "Checkpoint mismatch");
        Reject((h, _) => Row(h, Input.Expand, "C")["validationMse"] = JsonNode.Parse("1e400"), "finite");
        Reject((h, _) => Row(h, Input.Expand, "E")["cost"] = 51, "handoffCost");
        Reject((_, c) => Row(c, Input.Long, "forward")["cost"] = Input.BudgetCap(3) + 1, "cost");
        Reject((h, _) => Row(h, Input.Expand, "E")["portRmse"] = new JsonArray(JsonValue.Create(0.1)), "threshold");
    }

    private static DecisionReport Analyze(JsonArray handoff, JsonArray controls)
    {
        using var handoffStream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(handoff));
        using var controlsStream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(controls));
        return Analyzer.Analyze(handoffStream, controlsStream);
    }

    private static PairResult Pair(DecisionReport report, string direction, int seed = 11) =>
        report.Pairs.Single(pair => pair.Task == "affine" && pair.Seed == seed && pair.Direction == direction);

    private static (JsonArray Handoff, JsonArray Controls) Fixture()
    {
        var handoff = new JsonArray();
        var controls = new JsonArray();
        foreach (var task in Input.Tasks)
        {
            foreach (var seed in Input.Seeds)
            {
                var special = task == "affine" && seed == 11;
                controls.Add(CreateRow(task, seed, Input.Continue, "root", true, special ? 5 : 2, 9, 170));
                foreach (var (direction, points) in Input.Directions)
                {
                    var cap = Input.BudgetCap(points.Length);
                    controls.Add(CreateRow(task, seed, Input.Long, direction, true, 2, 7, cap / 17 * 17));
                    foreach (var point in points)
                    {
                        var eligible = !special || point is "C" or "D";
                        var expanded = CreateRow(task, seed, Input.Expand, point, eligible, special ? 2 : 3,
                            point == "C" ? 4 : 2, eligible ? 102 : 34);
                        var rmses = new JsonArray(JsonValue.Create(eligible ? 0.1 : 0.2));
                        if (direction == "reverse")
                        {
                            rmses.Insert(0, JsonValue.Create(0.05));
                        }

                        expanded["portRmse"] = rmses;
                        expanded["handoffCost"] = 34;
                        handoff.Add(expanded);
                        controls.Add(CreateRow(task, seed, Input.Quadratic, point, true, point == "A" ? 1 : 2,
                            point == "C" ? 6 : 3, 187));
                    }
                }
            }
        }

        return (handoff, controls);
    }

    private static JsonObject CreateRow(string task, int seed, string arm, string point, bool eligible,
        double validationMse, double testMse, int cost) => new()
    {
        ["task"] = task,
        ["seed"] = seed,
        ["arm"] = arm,
        ["point"] = point,
        ["eligible"] = eligible,
        ["validationMse"] = eligible ? JsonValue.Create(validationMse) : null,
        ["testMse"] = eligible ? JsonValue.Create(testMse) : null,
        ["cost"] = cost,
        ["checkpointValidationMse"] = 0.5
    };

    private static JsonObject Row(JsonArray rows, string arm, string point) => rows.OfType<JsonObject>().Single(row =>
        (string?)row["task"] == "affine" && (int?)row["seed"] == 11 &&
        (string?)row["arm"] == arm && (string?)row["point"] == point);

    private static void SwapTests(JsonArray rows, string arm, string firstPoint, string secondPoint)
    {
        var first = Row(rows, arm, firstPoint);
        var second = Row(rows, arm, secondPoint);
        var firstTest = first["testMse"]?.DeepClone();
        first["testMse"] = second["testMse"]?.DeepClone();
        second["testMse"] = firstTest;
    }

    private static void Reject(Action<JsonArray, JsonArray> mutate, string diagnostic)
    {
        var (handoff, controls) = Fixture();
        mutate(handoff, controls);
        try
        {
            Analyze(handoff, controls);
        }
        catch (InvalidDataException error) when (error.Message.Contains(diagnostic, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException($"Expected the invalid fixture to be rejected with '{diagnostic}'.");
    }

    private static void Equal<T>(T expected, T actual, string behavior)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{behavior}: expected '{expected}', got '{actual}'.");
        }
    }
}
