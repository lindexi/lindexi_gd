using System.Text.Json;

namespace MathGraph.LeafControls;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedPortsAndCoefficients();
        InitialPredictionsAndGradients();
        BatchPrefixesAndBranchIndependence();
        ExportProtocolAndReproducibility();
        Console.WriteLine("Self-test passed: zero-start predictions, ordered ports, per-output and upstream gradients, batch prefixes, branch independence, budgets, JSON schema and reproducibility.");
    }

    private static void OrderedPortsAndCoefficients()
    {
        var root = Network.Create(11);
        Array.Clear(root.Weights);
        root.Weights[0] = 2;  root.Weights[3] = 3;
        root.Weights[6] = 5;  root.Weights[9] = 7;
        root.Weights[12] = 11; root.Weights[13] = 13;
        root.Weights[16] = 17; root.Weights[17] = 19;
        root.Weights[20] = 23; root.Weights[21] = 29;
        var sample = new Sample(0.5, -0.25, 0);
        const double expected = -345.5;
        Require(root.Predict(sample) == expected, "The root must follow the six ordered internal edges.");

        (string Point, double[] Effects)[] cases =
        [
            ("A", [63.25, 123.25]), ("B", [18.6875, 34.4375]), ("C", [-28.75]),
            ("D", [-76.125]), ("E", [40.6875])
        ];
        foreach (var (point, effects) in cases)
        {
            var model = root.Fork(point);
            Require(ReferenceEquals(model.Graph, root.Graph) && model.ParameterCount == 24 + effects.Length,
                $"{point}: only the selected leaf may acquire one coefficient per output.");
            var gradient = model.PredictionGradient(sample);
            for (int o = 0; o < effects.Length; o++)
            {
                Require(gradient[24 + o] == effects[o], $"{point}/{o}: zero-start coefficient gradient.");
                model.Weights[24 + o] = 1;
                Require(model.Predict(sample) == expected + effects[o], $"{point}/{o}: independent coefficient and feature.");
                model.Weights[24 + o] = 0;
            }
        }
    }

    private static void InitialPredictionsAndGradients()
    {
        const int seed = 11;
        var train = Experiment.Data("affine", Experiment.TrainSize, new(seed, 1));
        var validation = Experiment.Data("affine", Experiment.ValidationSize, new(seed, 2));
        var checkpoint = Experiment.CreateCheckpoint(seed, train);
        Require(Math.Abs(Experiment.Mse(checkpoint, validation) - 0.08894977623276139) < 1e-13,
            "The affine/11 checkpoint must agree with the handoff reference.");
        foreach (var leaf in checkpoint.Graph.Leaves)
        {
            var model = checkpoint.Fork(leaf.Id);
            Require(model.Weights.AsSpan(0, checkpoint.ParameterCount).SequenceEqual(checkpoint.Weights) &&
                model.Weights.Skip(checkpoint.ParameterCount).All(c => c == 0), $"{leaf.Id}: copied weights and zero coefficients.");
            foreach (var sample in validation)
                Require(BitConverter.DoubleToInt64Bits(model.Predict(sample)) == BitConverter.DoubleToInt64Bits(checkpoint.Predict(sample)),
                    $"{leaf.Id}: zero-start predictions must not drift.");

            for (int o = 0; o < leaf.Outputs; o++)
                model.Weights[checkpoint.ParameterCount + o] = o == 0 ? 0.31 : -0.47;
            var probe = new Sample(0.37, -0.61, 0);
            var gradient = model.PredictionGradient(probe);
            for (int p = 0; p < gradient.Length; p++)
            {
                const double epsilon = 1e-6;
                double original = model.Weights[p];
                model.Weights[p] = original + epsilon;
                double plus = model.Predict(probe);
                model.Weights[p] = original - epsilon;
                double minus = model.Predict(probe);
                model.Weights[p] = original;
                Require(Math.Abs((plus - minus) / (2 * epsilon) - gradient[p]) < 1e-7,
                    $"{leaf.Id}: finite-difference prediction gradient at parameter {p}.");
            }
        }
    }

    private static void BatchPrefixesAndBranchIndependence()
    {
        const int seed = 23;
        var train = Experiment.Data("interaction", Experiment.TrainSize, new(seed, 1));
        var checkpoint = Experiment.CreateCheckpoint(seed, train);
        var initial = checkpoint.Weights.ToArray();
        var warmup = Experiment.Batches(seed, 5, Experiment.Warmup);
        var task = Experiment.Batches(seed, 6, 4_632);
        Require(!task.AsSpan(0, warmup.Length).SequenceEqual(warmup), "Warmup and task batches must use different domains.");
        Require(task.All(i => i is >= 0 and < Experiment.TrainSize), "Task batches must only index training data.");
        var arms = Experiment.Arms(checkpoint.Graph).ToArray();
        var results = arms.ToDictionary(arm => arm, arm => Experiment.TrainArm(arm, checkpoint, train, task, out _));
        foreach (var arm in arms.Reverse())
        {
            int updates = Experiment.Updates(arm.Budget, results[arm].ParameterCount);
            var prefix = Experiment.Batches(seed, 6, updates);
            Require(task.AsSpan(0, updates * Experiment.BatchSize).SequenceEqual(prefix), $"{arm}: task batch prefix.");
            var repeated = Experiment.TrainArm(arm, checkpoint, train, prefix, out _);
            Require(repeated.Weights.AsSpan().SequenceEqual(results[arm].Weights), $"{arm}: order-independent training.");
        }
        var longForward = results[arms[^2]];
        var longReverse = results[arms[^1]];
        Require(!longForward.Weights.AsSpan().SequenceEqual(longReverse.Weights), "Long arms must have distinct training horizons.");
        var reverseBefore = longReverse.Weights.ToArray();
        longForward.Weights[0] += 1;
        Require(longReverse.Weights.AsSpan().SequenceEqual(reverseBefore), "Long arms must not share parameter storage.");
        Require(checkpoint.Weights.AsSpan().SequenceEqual(initial), "Training branches must not mutate their checkpoint.");
    }

    private static void ExportProtocolAndReproducibility()
    {
        var rows = Experiment.Run();
        Require(rows.SequenceEqual(Experiment.Run()), "Complete experiments must reproduce exactly.");
        Require(rows.Length == 192, "Expected eight arms at each of 24 checkpoints.");
        Require(rows.Select(row => row.Task).Distinct().SequenceEqual(new[] { "affine", "interaction", "ridge" }), "Task coverage.");
        foreach (var task in rows.GroupBy(row => row.Task))
            Require(task.Select(row => row.Seed).Distinct().SequenceEqual(new[] { 11, 23, 37, 53, 71, 89, 107, 127 }), "Seed coverage.");

        (string Arm, string Point, int Parameters, long Budget, int Updates)[] expected =
        [
            ("continue", "root", 24, 270_000, 661),
            ("quadratic", "A", 26, 270_000, 610), ("quadratic", "B", 26, 270_000, 610),
            ("quadratic", "C", 25, 270_000, 635), ("quadratic", "D", 25, 270_000, 635),
            ("quadratic", "E", 25, 270_000, 635), ("long", "forward", 24, 1_890_000, 4_632),
            ("long", "reverse", 24, 1_350_000, 3_308)
        ];
        foreach (var checkpoint in rows.GroupBy(row => (row.Task, row.Seed)))
        {
            Require(checkpoint.Select(row => (row.Arm, row.Point)).SequenceEqual(expected.Select(arm => (arm.Arm, arm.Point))),
                "Stable and complete control enumeration.");
            foreach (var (row, arm) in checkpoint.Zip(expected))
            {
                int updateCost = 17 * arm.Parameters;
                Require(row.Cost == arm.Updates * updateCost && row.Cost <= arm.Budget && row.Cost + updateCost > arm.Budget,
                    $"{arm}: cost must be maximal whole updates within the cap.");
                Require(row.Eligible && IsMse(row.ValidationMse) && IsMse(row.TestMse) &&
                    IsMse(row.CheckpointValidationMse) && row.CheckpointValidationMse == checkpoint.First().CheckpointValidationMse,
                    "Every arm must be eligible, finite and paired to its checkpoint.");
            }
        }

        using var json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(rows, ControlJsonContext.Default.ControlRowArray));
        Require(json.RootElement.ValueKind == JsonValueKind.Array && json.RootElement.GetArrayLength() == rows.Length, "JSON array root.");
        string[] keys = ["task", "seed", "point", "arm", "eligible", "validationMse", "testMse", "cost", "checkpointValidationMse"];
        Require(json.RootElement.EnumerateArray().All(row => row.EnumerateObject().Select(p => p.Name).SequenceEqual(keys) &&
            row.GetProperty("eligible").ValueKind == JsonValueKind.True), "Exact camelCase JSON schema.");
    }

    private static bool IsMse(double value) => value >= 0 && double.IsFinite(value);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
