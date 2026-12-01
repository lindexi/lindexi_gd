using System.Text.Json;

namespace MathGraph.LeafHandoff;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedPorts();
        LocalGradientAndFreeze("A", [0.29], [0.11, -0.37]);
        LocalGradientAndFreeze("C", [0.29, -0.43], [0.11]);
        FailedHandoff();
        ProtocolAndReproducibility();
        CandidateOrderDoesNotAffectPairing();
        Console.WriteLine("Self-test passed: ordered ports, local gradient and freeze, failed handoff, budget, reproducibility and pairing.");
    }

    private static void OrderedPorts()
    {
        var checkpoint = Network.Create(11);
        foreach (string point in new[] { "A", "C" })
        {
            var leaf = checkpoint.Graph.Leaves.Single(l => l.Id == point);
            var expanded = checkpoint.Expand(point, 11);
            var local = expanded.ExtractChildren(leaf);
            Require(expanded.Graph.Leaves.Count == 9 && expanded.Graph.Edges.Count == 15 &&
                expanded.Graph.Leaves.All(l => l.Id != point), "Five real children must replace the parent.");
            foreach (var child in expanded.Graph.Leaves.Where(l => l.Id.StartsWith(point + "/", StringComparison.Ordinal)))
            {
                var parameters = local.ParametersAt(child.Id);
                parameters.Clear();
                int offset = 0;
                for (int o = 0; o < child.Outputs; o++)
                {
                    for (int i = 0; i < child.Inputs; i++) parameters[offset++] = i == 0 ? 1 : 10;
                    parameters[offset++] = child.Id[^1] - 'A' + 1 + 100 * o;
                    offset++;
                }
            }
            expanded.InstallChildren(local);
            if (point == "A")
            {
                // E=(6,106), C=(9,109), D=(110,210), A=1110, B=2211.
                Require(local.PredictPorts([1]).SequenceEqual(new double[] { 1110, 2211 }), "Reverse local port order.");
                Require(expanded.Trace("C", [new(1, -2, 0)])[0].Inputs[0] == 1110 &&
                    expanded.Trace("D", [new(1, -2, 0)])[0].Inputs[0] == 2211, "Reverse splice order.");
            }
            else
            {
                // A=(2,102), B=(-3,97), C=-25, D=1076, E=10740.
                Require(local.PredictPorts([1, -5]).SequenceEqual(new double[] { 10740 }), "Forward local port order.");
                var input = new Sample(0.25, -0.7, 0);
                var originalInputs = checkpoint.Trace(point, [input])[0].Inputs;
                Require(expanded.Trace("E", [input])[0].Inputs[0] == local.PredictPorts(originalInputs)[0], "Forward splice order.");
            }
        }
    }

    private static void LocalGradientAndFreeze(string point, double[] inputs, double[] targets)
    {
        var checkpoint = Network.Create(23);
        var leaf = checkpoint.Graph.Leaves.Single(l => l.Id == point);
        var expanded = checkpoint.Expand(point, 23);
        var local = expanded.ExtractChildren(leaf);
        var trace = new LeafTrace(inputs, targets);
        var gradient = new double[local.ParameterCount];
        local.AccumulateLocalGradient(trace, gradient, 1);
        var sortedIds = point == "A" ? "ECDAB" : "ABCDE";
        int parameter = 0;
        foreach (char id in sortedIds)
        {
            var parameters = local.ParametersAt(point + "/" + id);
            for (int p = 0; p < parameters.Length; p++)
            {
                const double epsilon = 1e-6;
                double initial = parameters[p];
                parameters[p] = initial + epsilon;
                double plus = Loss();
                parameters[p] = initial - epsilon;
                double minus = Loss();
                parameters[p] = initial;
                Require(Math.Abs((plus - minus) / (2 * epsilon) - gradient[parameter++]) < 1e-8, "Local MSE derivative.");
            }
        }
        double before = Loss();
        var checkpointWeights = checkpoint.Weights.ToArray();
        var forkWeights = expanded.Weights.ToArray();
        local.TrainLocal([trace], [0], 1, 1, Experiment.Rate);
        Require(Loss() < before, "Local loss must decrease on the audit example.");
        Require(expanded.Weights.SequenceEqual(forkWeights), "Detached local training must not touch the fork.");
        expanded.InstallChildren(local);
        foreach (var other in checkpoint.Graph.Leaves.Where(l => l.Id != point))
            Require(expanded.ParametersAt(other.Id).SequenceEqual(checkpoint.ParametersAt(other.Id)), "Other leaves must stay frozen.");
        Require(checkpoint.Weights.SequenceEqual(checkpointWeights), "The checkpoint must stay unchanged.");

        double Loss() => local.PredictPorts(inputs).Zip(targets, (x, y) => (x - y) * (x - y)).Average();
    }

    private static void FailedHandoff()
    {
        var checkpoint = Network.Create(11);
        var leaf = checkpoint.Graph.Leaves[0];
        var local = checkpoint.Expand(leaf.Id, 11).ExtractChildren(leaf);
        double[] atZero = local.PredictPorts([0]);
        var teacher = checkpoint.ParametersAt(leaf.Id);
        teacher.Clear();
        teacher[1] = atZero[0];
        teacher[3] = 1e8;
        teacher[4] = atZero[1];
        var train = Enumerable.Repeat(new Sample(0, 0, 0), Experiment.TrainSize).ToArray();
        var calibration = Enumerable.Repeat(new Sample(1e-4, 0, 0), 96).ToArray();
        var result = Experiment.TryLeaf("affine", 11, leaf, checkpoint, train, [], calibration, 0,
            Experiment.Batches(11, 7, Experiment.LocalUpdates), []);
        Require(result.Row.PortRmse[0] <= 0.10 && result.Row.PortRmse[1] > 0.10, "One failing port must be enough to reject.");
        Require(!result.Row.Eligible && result.Model is null && result.Row.ValidationMse is null &&
            result.Row.TestMse is null && result.Row.Cost == 63680, "Rejected leaves may only pay handoff cost.");
    }

    private static void ProtocolAndReproducibility()
    {
        var rows = Experiment.Run();
        Require(JsonSerializer.Serialize(rows) == JsonSerializer.Serialize(Experiment.Run()), "Each complete run must reproduce exactly.");
        Require(rows.Length == 120 && rows.Select(r => (r.Task, r.Seed)).Distinct().Count() == 24, "Experiment coverage.");
        foreach (var pair in rows.GroupBy(r => (r.Task, r.Seed)))
        {
            var (task, seed) = pair.Key;
            var train = Experiment.Data(task, 96, new(seed, 1));
            var validation = Experiment.Data(task, 192, new(seed, 2));
            var checkpoint = Experiment.CreateCheckpoint(seed, train);
            double expectedCheckpointMse = Experiment.Mse(checkpoint, validation);
            Require(pair.Select(row => row.Point).SequenceEqual(new[] { "A", "B", "C", "D", "E" }), "Stable, complete paired enumeration.");
            foreach (var row in pair)
            {
                bool reverse = row.Point is "A" or "B";
                Require(row.CheckpointValidationMse == expectedCheckpointMse, "Each leaf must share its task/seed checkpoint.");
                Require(row.PortRmse.Length == (reverse ? 2 : 1) && row.PortRmse.All(double.IsFinite), "Finite ordered calibration metrics.");
                Require(row.Eligible == row.PortRmse.All(r => r <= 0.10), "Fixed per-port eligibility.");
                Require(row.HandoffCost == (reverse ? 63680 : 59136), "Directional handoff cost.");
                Require(row.Cost == (row.Eligible ? (reverse ? 269380 : 269324) : row.HandoffCost), "Maximal whole updates within budget.");
                Require(row.Eligible ? row.ValidationMse is double v && double.IsFinite(v) &&
                    row.TestMse is double t && double.IsFinite(t) : row.ValidationMse is null && row.TestMse is null,
                    "Only eligible leaves may have held-out scores.");
            }
            Require(Experiment.Batches(seed, 6, 281).AsSpan(0, 275 * 16).SequenceEqual(Experiment.Batches(seed, 6, 275)),
                "Task batch prefixes must match across directions.");
        }
    }

    private static void CandidateOrderDoesNotAffectPairing()
    {
        const int seed = 11;
        const string task = "interaction";
        var train = Experiment.Data(task, 96, new(seed, 1));
        var validation = Experiment.Data(task, 192, new(seed, 2));
        var calibration = Experiment.Data(task, 96, new(seed, 4));
        var checkpoint = Experiment.CreateCheckpoint(seed, train);
        var weights = checkpoint.Weights.ToArray();
        double checkpointMse = Experiment.Mse(checkpoint, validation);
        var expected = Experiment.Decide(task, seed).ToDictionary(s => s.Row.Point);
        foreach (var leaf in checkpoint.Graph.Leaves.Reverse())
        {
            int updates = leaf.Inputs == 1 ? 275 : 281;
            var actual = Experiment.TryLeaf(task, seed, leaf, checkpoint, train, validation, calibration, checkpointMse,
                Experiment.Batches(seed, 7, 128), Experiment.Batches(seed, 6, updates));
            var prior = expected[leaf.Id];
            Require(JsonSerializer.Serialize(actual.Row) == JsonSerializer.Serialize(prior.Row), "Candidate decisions must not depend on order.");
            if (actual.Model is { } model && prior.Model is { } expectedModel)
                Require(model.Weights.SequenceEqual(expectedModel.Weights), "Update prefixes and weights must match.");
        }
        Require(checkpoint.Weights.SequenceEqual(weights), "All branches must leave the checkpoint unchanged.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
