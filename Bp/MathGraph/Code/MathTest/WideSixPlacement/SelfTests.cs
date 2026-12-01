using System.Text.Json;

namespace MathGraph.WideSixPlacement;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedTopologyAndInitialization();
        FiniteDifferencesAndTaskUpdate();
        HandoffInstallsOrPaysForFallback();
        LegacyEAnchors();
        SharedBatchesAndReproducibility();
    }

    private static void OrderedTopologyAndInitialization()
    {
        const int seed = 503;
        var root = Network.Create(seed);
        var c = PlacementGraph.WideTemplate("C");
        var e = PlacementGraph.WideTemplate("E");
        var cLocal = Network.CreateLocal(c, seed);
        var eLocal = Network.CreateLocal(e, seed);
        Require(root.ParameterCount == 24, "Root parameter count.");
        Require(cLocal.ParameterCount == 24 && eLocal.ParameterCount == 24, "Local parameter counts.");
        var stream = new RandomStream(seed, 24);
        foreach (string child in new[] { "H1", "H2", "H3", "M1", "M2", "O" })
        {
            double scale = 0.9 / Math.Sqrt(2);
            double[] expected = [scale * Draw(), scale * Draw(), 0.15 * Draw(), 0.25 * Draw()];
            Require(cLocal.ParametersAt("C/" + child).SequenceEqual(expected) && eLocal.ParametersAt("E/" + child).SequenceEqual(expected),
                $"C and E share the exact four ordered initial parameters for {child} in domain 24.");
        }

        Check("C", c, cLocal, new("A", 0), new("B", 0), new("E", 0));
        Check("E", e, eLocal, new("C", 0), new("D", 0), new("T", 0));

        double Draw() => 2 * stream.Uniform() - 1;

        void Check(string point, Module module, Network local, Port u, Port v, Port destination)
        {
            Port Child(string name, int index = 0) => new(point + "/" + name, index);
            string[] children = ["H1", "H2", "H3", "M1", "M2", "O"];
            var expanded = root.Replace(point, module, local);
            Require(expanded.ParameterCount == 44 && expanded.Graph.Leaves.ToHashSet().SetEquals(
                root.Graph.Leaves.Where(leaf => leaf.Id != point).Concat(children.Select(id => new Leaf(point + "/" + id, 2, 1)))),
                $"Exactly six trainable children replace {point}.");
            Edge[] rewired =
            [
                new(u, Child("H1")), new(u, Child("H2")), new(u, Child("H3")),
                new(v, Child("H1", 1)), new(v, Child("H2", 1)), new(v, Child("H3", 1)), new(Child("O"), destination),
                new(Child("H1"), Child("M1")), new(Child("H2"), Child("M1", 1)),
                new(Child("H2"), Child("M2")), new(Child("H3"), Child("M2", 1)),
                new(Child("M1"), Child("O")), new(Child("M2"), Child("O", 1))
            ];
            var edges = expanded.Graph.Edges;
            Require(edges.Count == 19 && edges.ToHashSet().SetEquals(
                root.Graph.Edges.Where(edge => edge.From.Vertex != point && edge.To.Vertex != point).Concat(rewired)),
                $"Exact edges at {point}, including ordered boundary fan-out, shared H2 and no bypass.");
            foreach (var leaf in root.Graph.Leaves.Where(leaf => leaf.Id != point))
                Require(expanded.ParametersAt(leaf.Id).SequenceEqual(root.ParametersAt(leaf.Id)), $"Preserved {leaf.Id} weights.");

            Sample[] data = [new(0.63, -0.27, 0)];
            var input = root.Trace(point, data).Single().Inputs;
            double h1 = Value("H1", input[0], input[1]);
            double h2 = Value("H2", input[0], input[1]);
            double h3 = Value("H3", input[0], input[1]);
            double expected = Value("O", Value("M1", h1, h2), Value("M2", h2, h3));
            Near(local.PredictPorts(input).Single(), expected, "Independent scalar wide DAG evaluation");
            foreach (string entry in children.Take(3))
                Require(expanded.Trace(Child(entry).Vertex, data).Single().Inputs.SequenceEqual(input), $"{entry} reads ordered {point} inputs.");
            Near(expanded.Trace(Child("O").Vertex, data).Single().Outputs.Single(), expected, "Installed module output");
            if (point == "C")
            {
                var downstream = expanded.Trace("E", data).Single();
                double d = root.Trace("D", data).Single().Outputs.Single();
                Require(downstream.Inputs.SequenceEqual(new[] { expected, d }), "C feeds E port 0; D still feeds E port 1.");
                double taskOutput = expanded.Predict(data[0]);
                Near(taskOutput, NodeValue(root.ParametersAt("E"), expected, d), "Task prediction must come from original E");
                Require(Math.Abs(taskOutput - expected) > 1e-4, "Nontrivial distinction between C output and task output.");
            }
            else
            {
                Near(expanded.Predict(data[0]), expected, "Task prediction must come from E/O");
            }

            double Value(string name, double a, double b) => NodeValue(local.ParametersAt(Child(name).Vertex), a, b);
        }
    }

    private static void FiniteDifferencesAndTaskUpdate()
    {
        const int seed = 503;
        var root = Network.Create(seed);
        Check(root);
        foreach (string point in new[] { "C", "E" })
        {
            var module = PlacementGraph.WideTemplate(point);
            var local = Network.CreateLocal(module, seed);
            Check(local);
            Check(root.Replace(point, module, local));
        }

        static void Check(Network model)
        {
            double[] inputs = [0.63, -0.27];
            var gradient = model.PredictionGradient(inputs);
            // Both input adjoints and all parameter adjoints must include every consumer of a shared value.
            CheckDerivatives(inputs, gradient.Inputs, "input");
            CheckDerivatives(model.Weights, gradient.Weights, "weight");

            double target = model.PredictPorts(inputs)[0] + 0.25;
            double[] numerical = new double[model.ParameterCount];
            for (int i = 0; i < numerical.Length; i++) numerical[i] = Difference(model.Weights, i, Loss);
            double norm = Math.Sqrt(numerical.Sum(g => g * g));
            double step = 0.035 / Math.Max(1, norm / 3);
            double[] expected = model.Weights.ToArray();
            for (int i = 0; i < expected.Length; i++) expected[i] -= step * numerical[i];
            model.Train([new(inputs[0], inputs[1], target)], new int[16], 16, 1, 0.035);
            for (int i = 0; i < expected.Length; i++)
                Near(model.Weights[i], expected[i], $"Full MSE task update at parameter {i}", 1e-8);

            double Loss()
            {
                double residual = model.PredictPorts(inputs)[0] - target;
                return residual * residual;
            }

            void CheckDerivatives(Span<double> values, double[] derivatives, string kind)
            {
                for (int i = 0; i < values.Length; i++)
                {
                    double central = Difference(values, i, () => model.PredictPorts(inputs)[0]);
                    Require(Math.Abs(central) > 1e-9, $"Nonzero derivative fixture: {model.ParameterCount} {kind} {i}.");
                    Near(derivatives[i], central, $"{model.ParameterCount} {kind} {i}", 1e-8);
                }
            }
        }
    }

    private static double Difference(Span<double> values, int i, Func<double> evaluate)
    {
        const double epsilon = 1e-6;
        double original = values[i];
        values[i] = original + epsilon;
        double plus = evaluate();
        values[i] = original - epsilon;
        double minus = evaluate();
        values[i] = original;
        return (plus - minus) / (2 * epsilon);
    }

    private static void HandoffInstallsOrPaysForFallback()
    {
        const int seed = 503;
        var root = Network.Create(seed);
        root.Weights.Clear();
        root.ParametersAt("A")[0] = 1;
        root.ParametersAt("C")[0] = 100;
        root.ParametersAt("E")[0] = 10;
        var original = root.Weights.ToArray();
        var train = Enumerable.Repeat(new Sample(0, 0, 0.4), 96).ToArray();
        var fails = Enumerable.Repeat(new Sample(1, 0, 0.4), 96).ToArray();
        var batches = Experiment.Batches(seed, 6, 661);
        foreach (string point in new[] { "C", "E" })
        {
            var module = PlacementGraph.WideTemplate(point);
            var local = Network.CreateLocal(module, seed);
            var unfitted = local.Weights.ToArray();
            var trace = root.Trace(point, train);
            local.TrainLocal(trace, Experiment.Batches(seed, 7, 128), 16, 128, 0.035);
            Require(!local.Weights.SequenceEqual(unfitted), "Local fitting changes the initialized parameters.");
            var pass = Experiment.PrepareHandoff(point, seed, root, train, train);
            CheckHandoff(pass, true);
            Near(pass.CalibrationRmse, Math.Abs(local.PredictPorts(trace[0].Inputs)[0] - trace[0].Outputs[0]), "Calibrate the fitted output.");
            Require(pass.Deployment.Weights.SequenceEqual(root.Replace(point, module, local).Weights), "Only fitted children are installed.");
            var passed = Experiment.TryReplace(point, seed, root, train, train, batches);
            CheckCost(passed.Trained.Cost, 44, 281, 59_136, 269_324, 676);
            pass.Deployment.Train(train, batches, 16, 281, 0.035);
            Require(passed.Trained.Model.Weights.SequenceEqual(pass.Deployment.Weights), "Successful branch trains all deployed nodes for 281 steps.");

            var failed = Experiment.TryReplace(point, seed, root, train, fails, batches);
            CheckHandoff(failed.Handoff, false);
            CheckCost(failed.Trained.Cost, 24, 516, 59_136, 269_664, 336);
            var expected = root.Fork();
            expected.Train(train, batches, 16, 516, 0.035);
            Require(failed.Trained.Model.Weights.SequenceEqual(expected.Weights), "Fallback discards local fit and pays for the 516-step prefix.");
            Require(root.Weights.SequenceEqual(original), "Neither branch mutates checkpoint weights.");
        }
    }

    private static void LegacyEAnchors()
    {
        // FixedEWideControl/results/wide.json, one pass and its only wide-six fallback.
        Check(409, true, 0.022125331016090828, 0.02768828816099574, 0.02932840256884402);
        Check(491, false, 0.12353300225796943, 0.039772128609086445, 0.03831512563250962);

        static void Check(int seed, bool passed, double rmse, double validation, double test)
        {
            var trial = Experiment.TrainAndLock(seed);
            CheckHandoff(trial.E.Handoff, passed);
            var row = Experiment.Observe(trial, Experiment.Data(seed, 2, 192), Experiment.Data(seed, 3, 512));
            Near(row.E.CalibrationRmse, rmse, $"Legacy E seed {seed} calibration", 1e-11);
            Near(row.E.Outcome.ValidationMse, validation, $"Legacy E seed {seed} validation", 1e-11);
            Near(row.E.Outcome.TestMse, test, $"Legacy E seed {seed} test", 1e-11);
        }
    }

    private static void SharedBatchesAndReproducibility()
    {
        const int seed = 503;
        var trial = Experiment.TrainAndLock(seed);
        var train = Experiment.Data(seed, 1, 96);
        var calibration = Experiment.Data(seed, 31, 96);
        var checkpoint = Experiment.CreateCheckpoint(seed, train);
        var batches = Experiment.Batches(seed, 6, 661);
        var stream = new RandomStream(seed, 6);
        Require(batches.All(i => i == stream.Index(96)), "Single domain-6 task stream.");
        CheckCost(trial.Continue.Cost, 24, 661, 0, 269_688, 312);
        var continued = checkpoint.Fork();
        continued.Train(train, batches, 16, 661, 0.035);
        Require(trial.Checkpoint.Weights.SequenceEqual(checkpoint.Weights) && trial.Continue.Model.Weights.SequenceEqual(continued.Weights),
            "Continue independently consumes the full task stream without mutating the checkpoint.");
        Check("C", trial.C);
        Check("E", trial.E);

        var validation = Experiment.Data(seed, 2, 192);
        var test = Experiment.Data(seed, 3, 512);
        var first = Experiment.Observe(trial, validation, test);
        var second = Experiment.Observe(Experiment.TrainAndLock(seed), validation, test);
        string json = Serialize(first);
        Require(json == Serialize(second), "Repeated runs have byte-identical reports.");
        using var document = JsonDocument.Parse(json);
        var reference = document.RootElement.GetProperty("placementReference")[0];
        string[] names = ["seed", "checkpointValidationMse", "continueValidationMse", "continueTestMse", "continueCost", "cTestMse", "eTestMse", "cPassed", "ePassed"];
        Require(reference.EnumerateObject().Select(property => property.Name).SequenceEqual(names), "Exact placementReference fields.");
        Require(reference.GetProperty("checkpointValidationMse").GetDouble() == first.CheckpointValidationMse &&
            reference.GetProperty("continueCost").GetInt64() == first.Continue.Cost.ActualCost &&
            reference.GetProperty("cTestMse").GetDouble() == first.C.Outcome.TestMse &&
            reference.GetProperty("eTestMse").GetDouble() == first.E.Outcome.TestMse, "Reference records actual outcomes.");

        void Check(string point, Experiment.Attempt attempt)
        {
            var handoff = Experiment.PrepareHandoff(point, seed, checkpoint, train, calibration);
            Require(handoff.Passed == attempt.Handoff.Passed && handoff.CalibrationRmse == attempt.Handoff.CalibrationRmse,
                $"{point} uses its own training and calibration traces.");
            handoff.Deployment.Train(train, batches, 16, handoff.Passed ? 281 : 516, 0.035);
            Require(handoff.Deployment.Weights.SequenceEqual(attempt.Trained.Model.Weights), $"{point} uses the same task prefix.");
        }

        static string Serialize(SeedResult result) => JsonSerializer.Serialize(PlacementReport.Create([result]), PlacementJsonContext.Default.PlacementReport);
    }

    private static void CheckHandoff(Experiment.Handoff handoff, bool passed) =>
        Require(handoff.Passed == passed && handoff.Passed == (handoff.CalibrationRmse <= 0.10) &&
            handoff.Cost == new HandoffCost(4_608, 128, 52_224, 2_304) && handoff.Cost.Total == 59_136, "Handoff gate and fee.");

    private static void CheckCost(TrainingCost cost, int parameters, int updates, long upfront, long actual, long remainder) =>
        Require(cost == new TrainingCost(270_000, parameters, updates, 17L * parameters, 17L * parameters * updates, upfront) &&
            cost.ActualCost == actual && cost.Remainder == remainder, "Budget, task prefix, spend and remainder.");

    private static double NodeValue(ReadOnlySpan<double> w, double u, double v)
    {
        double z = w[0] * u + w[1] * v + w[2];
        return z + w[3] * Math.Tanh(z);
    }

    private static void Near(double actual, double expected, string description, double tolerance = 1e-12) =>
        Require(Math.Abs(actual - expected) <= tolerance, $"{description}: expected {expected:R}, got {actual:R}.");

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
