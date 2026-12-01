using System.IO;
using System.Text.Json;

namespace MathGraph.ActionDuelReplay;

internal sealed record ReplayArm(double ValidationMse, double TestMse, int Updates, long Cost);
internal sealed record ReplayRow(string Task, int Checkpoint, int Seed, bool Passed, bool Expanded, double PortRmse,
    double? ExpansionPilotMse, double? OperatorPilotMse, int ExpansionPilotUpdates, int OperatorPilotUpdates,
    int FollowupUpdates, long HandoffCost, long PilotTrainingCost, long EvaluationCost, long FollowupCost,
    long Budget, ReplayArm Continue, ReplayArm Operator, ReplayArm Expansion, ReplayArm Duel);

internal static class ReplayData
{
    private static readonly int[] Seeds = [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279];

    internal static async Task<IReadOnlyList<ReplayRow>> LoadAsync(string directory, CancellationToken cancellationToken)
    {
        var rows = new List<ReplayRow>(64);
        foreach (var task in new[] { "ridge", "interaction" })
        {
            await using var stream = File.OpenRead(Path.Combine(directory, task + ".json"));
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            try
            {
                bool ridge = task == "ridge";
                var root = document.RootElement;
                var config = root.GetProperty(ridge ? "protocol" : "configuration");
                Require(config.GetProperty("task").GetString() == task && config.GetProperty("fixedPoint").GetString() == "E" &&
                    config.GetProperty("portRmseThreshold").GetDouble() == 0.10, "Unexpected archive protocol.");
                var budget = config.GetProperty(ridge ? "budgetPerArm" : "budgetPerStrategy").GetInt64();
                var steps = new HashSet<int>();
                foreach (var group in root.GetProperty("checkpoints").EnumerateArray())
                {
                    int step = group.GetProperty("warmupUpdates").GetInt32();
                    Require(steps.Add(step) && step is 64 or 256, "Unexpected checkpoint.");
                    var seen = new HashSet<int>();
                    foreach (var entry in group.GetProperty("seeds").EnumerateArray())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int seed = entry.GetProperty("seed").GetInt32();
                        Require(seen.Add(seed), "Duplicate seed.");
                        rows.Add(ReadRow(entry, task, step, seed, budget));
                    }
                    Require(seen.SetEquals(Seeds), "Incomplete seed set.");
                }
                Require(steps.Count == 2, "Missing checkpoint.");
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException or OverflowException)
            {
                throw new InvalidDataException($"Invalid {task} replay archive.", ex);
            }
        }
        return rows.AsReadOnly();
    }

    private static ReplayRow ReadRow(JsonElement entry, string task, int checkpoint, int seed, long budget)
    {
        bool ridge = task == "ridge";
        var duel = entry.GetProperty("duel");
        var cost = duel.GetProperty("cost");
        var handoff = cost.GetProperty("handoff");
        var pilot = cost.GetProperty("pilot");
        var followup = cost.GetProperty("followup");
        var rmse = Mse(ridge ? handoff.GetProperty("portRmse")[0] : entry.GetProperty("portRmse"));
        bool passed = (ridge ? handoff.GetProperty("passed") : entry.GetProperty("handoffPassed")).GetBoolean();
        var scoreSource = ridge ? cost : entry;
        double? x = OptionalMse(scoreSource.GetProperty("expansionPilotMse"));
        double? q = OptionalMse(scoreSource.GetProperty("operatorPilotMse"));
        Require(passed == (rmse <= 0.10) && passed == (pilot.ValueKind == JsonValueKind.Object) && passed == x.HasValue && passed == q.HasValue,
            "Inconsistent handoff and pilot data.");
        bool expanded = passed && x < q;
        var expectedDecision = ridge
            ? !passed ? "ForcedOperatorHandoffFailed" : expanded ? "ExpansionWon" : x == q ? "OperatorWonTie" : "OperatorWon"
            : !passed ? "HandoffFailedForcedOperator" : expanded ? "QualifiedSelectedExpansion" : "QualifiedSelectedOperator";
        Require(entry.GetProperty(ridge ? "duelSelection" : "duelDecision").GetString() == expectedDecision, "Inconsistent pilot decision.");

        var xTrain = Segment("expansion");
        var qTrain = Segment("operator");
        long handoffCost = (ridge ? handoff.GetProperty("cost") : handoff).GetProperty("total").GetInt64();
        long evaluationCost = ridge ? cost.GetProperty("decisionEvaluationCost").GetInt64()
            : passed ? pilot.GetProperty("evaluationCost").GetInt64() : 0;
        var result = new ReplayRow(task, checkpoint, seed, passed, expanded, rmse, x, q, xTrain.Updates, qTrain.Updates,
            followup.GetProperty("updates").GetInt32(), handoffCost, checked(xTrain.Cost + qTrain.Cost), evaluationCost,
            followup.GetProperty("cost").GetInt64(), budget, Arm("continue"), Arm("fixedOperator"), Arm("fixedExpansion"), Arm("duel"));
        Require(result.HandoffCost >= 0 && result.EvaluationCost >= 0 && result.FollowupCost >= 0 && result.FollowupUpdates >= 0 &&
            checked(result.HandoffCost + result.PilotTrainingCost + result.EvaluationCost + result.FollowupCost) == result.Duel.Cost &&
            result.Duel.Updates == (expanded ? xTrain.Updates : qTrain.Updates) + result.FollowupUpdates, "Inconsistent duel ledger.");
        return result;

        (int Updates, long Cost) Segment(string arm)
        {
            if (!passed) return (0, 0);
            var item = pilot.GetProperty(arm);
            if (ridge) item = item.GetProperty("training");
            var updates = item.GetProperty("updates").GetInt32();
            var units = item.GetProperty("cost").GetInt64();
            Require(updates >= 0 && units >= 0, "Invalid pilot ledger.");
            return (updates, units);
        }

        ReplayArm Arm(string name)
        {
            var item = entry.GetProperty(name);
            var ledger = item.GetProperty("cost");
            int updates = ledger.GetProperty("deployedTaskUpdates").GetInt32();
            long units = ledger.GetProperty("actualCost").GetInt64();
            Require(updates >= 0 && units >= 0 && units <= budget && ledger.GetProperty("limit").GetInt64() == budget, "Invalid arm ledger.");
            return new(Mse(item.GetProperty("validationMse")), Mse(item.GetProperty("testMse")), updates, units);
        }
    }

    private static double? OptionalMse(JsonElement field) => field.ValueKind == JsonValueKind.Null ? null : Mse(field);
    private static double Mse(JsonElement field)
    {
        double value = field.GetDouble();
        Require(double.IsFinite(value) && value >= 0, "Invalid archived error metric.");
        return value;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
