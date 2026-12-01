using System.Text.Json;

namespace MathGraph.FivePointPlacement;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedTopologyAndInitialization();
        FiniteDifferences();
        HandoffInstallsOrPaysForFallback("C");
        HandoffInstallsOrPaysForFallback("E");
        LegacyEAnchors();
        SharedBatchesAndReproducibility();
    }

    private static void OrderedTopologyAndInitialization()
    {
        const int seed = 503;
        var root = Network.Create(seed);
        var cModule = FivePointGraph.Template("C/");
        var eModule = FivePointGraph.Template("E/");
        var c = root.Expand("C", seed, cModule);
        var e = root.Expand("E", seed, eModule);
        Edge[] cBoundary =
        [
            new(new("A", 0), new("C/A", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C/B", 0)), new(new("B", 1), new("D", 1)),
            new(new("C/E", 0), new("E", 0)), new(new("D", 0), new("E", 1)),
            new(new("S0", 0), new("A", 0)), new(new("S1", 0), new("B", 0)), new(new("E", 0), new("T", 0))
        ];
        Edge[] eBoundary =
        [
            new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E/A", 0)), new(new("D", 0), new("E/B", 0)),
            new(new("S0", 0), new("A", 0)), new(new("S1", 0), new("B", 0)), new(new("E/E", 0), new("T", 0))
        ];
        var cLocal = CheckPlacement("C", cModule, c, cBoundary);
        var eLocal = CheckPlacement("E", eModule, e, eBoundary);
        string[] relativeNames = ["A", "B", "C", "D", "E"];
        var stream = new RandomStream(seed, 24);
        foreach (string name in relativeNames)
        {
            var cw = cLocal.ParametersAt("C/" + name);
            var ew = eLocal.ParametersAt("E/" + name);
            CheckBits(cw, ew, $"Same initialization for {name}");
            int inputs = name is "A" or "B" ? 1 : 2;
            int outputs = inputs == 1 ? 2 : 1;
            double scale = 0.9 / Math.Sqrt(inputs);
            for (int o = 0; o < outputs; o++)
            {
                var expected = new double[inputs + 2];
                for (int i = 0; i < inputs; i++) expected[i] = scale * Draw();
                expected[inputs] = 0.15 * Draw();
                expected[inputs + 1] = 0.25 * Draw();
                CheckBits(ew.Slice(o * expected.Length, expected.Length), expected, $"Legacy E initializer {name}:{o}");
            }
        }

        Sample[] data = [new(0.63, -0.27, 0), new(-0.4, 0.15, 0)];
        foreach (var sample in data)
        {
            var oldC = root.Trace("C", [sample]).Single();
            var oldE = root.Trace("E", [sample]).Single();
            var newE = c.Trace("E", [sample]).Single();
            Require(!oldC.Inputs.SequenceEqual(oldE.Inputs), "C/E fixture has distinct local inputs.");
            double cOutput = cLocal.PredictPorts(oldC.Inputs).Single();
            double eOutput = eLocal.PredictPorts(oldE.Inputs).Single();
            Near(newE.Inputs[0], cOutput, "C/E feeds old E input 0");
            Near(newE.Inputs[1], oldE.Inputs[1], "D still feeds old E input 1");
            Near(c.Predict(sample), NodeValue(root.ParametersAt("E"), cOutput, oldE.Inputs[1]), "C replacement passes through old E");
            Near(e.Predict(sample), eOutput, "E/E exposes its output to T");
        }

        double Draw() => 2 * stream.Uniform() - 1;

        Network CheckPlacement(string point, Module module, Network expanded, Edge[] boundary)
        {
            var survivors = root.Graph.Leaves.Where(leaf => leaf.Id != point);
            Require(expanded.Graph.Leaves.SequenceEqual(survivors.Concat(module.Leaves).OrderBy(leaf => leaf.Id, StringComparer.Ordinal)),
                $"{point}: the parent is removed and five real children replace it.");
            Require(expanded.Graph.Edges.SequenceEqual(boundary.Concat(module.Edges)) && expanded.Graph.Edges.Count == 15,
                $"{point}: all ordered external edges are rewired without a bypass.");
            Require(root.ParameterCount == 24 && expanded.ParameterCount == 44, "Root/replacement parameter counts.");
            foreach (var leaf in survivors)
                CheckBits(expanded.ParametersAt(leaf.Id), root.ParametersAt(leaf.Id), $"{point}: preserve {leaf.Id} before training");
            var local = expanded.ExtractChildren(module);
            Require(local.ParameterCount == 24, "Local parameter count.");
            var modified = root.Fork();
            modified.ParametersAt(point).Fill(100);
            CheckBits(modified.Expand(point, seed, module).Weights, expanded.Weights, $"{point}: child draws do not depend on deleted parent weights");
            return local;
        }
    }

    private static void FiniteDifferences()
    {
        const int seed = 503;
        var root = Network.Create(seed);
        var sample = new Sample(0.63, -0.27, 0.4);
        Check(root, [sample.X0, sample.X1]);
        foreach (string point in new[] { "C", "E" })
        {
            var module = FivePointGraph.Template(point + "/");
            var expanded = root.Expand(point, seed, module);
            Check(expanded, [sample.X0, sample.X1]);
            Check(expanded.ExtractChildren(module), root.Trace(point, [sample]).Single().Inputs);
            if (point == "C")
            {
                double a = expanded.ParametersAt("A")[0];
                double b = expanded.ParametersAt("B")[0];
                var oldE = expanded.ParametersAt("E").ToArray();
                var child = expanded.ParametersAt("C/E").ToArray();
                expanded.Train([sample], [0], 1, 1, 0.035);
                Require(a != expanded.ParametersAt("A")[0] && b != expanded.ParametersAt("B")[0], "C replacement sends gradients to A and B.");
                Require(!expanded.ParametersAt("E").SequenceEqual(oldE), "Surviving downstream E is still trainable.");
                Require(!expanded.ParametersAt("C/E").SequenceEqual(child), "Loss propagates through E to C/E.");
            }
        }

        static void Check(Network model, double[] inputs)
        {
            var gradient = model.PredictionGradient(inputs);
            CheckDerivatives(model.Weights, gradient.Weights, "weight");
            CheckDerivatives(inputs, gradient.Inputs, "input");

            void CheckDerivatives(Span<double> values, double[] derivatives, string kind)
            {
                const double epsilon = 1e-6;
                for (int i = 0; i < values.Length; i++)
                {
                    double original = values[i];
                    values[i] = original + epsilon;
                    double plus = model.PredictPorts(inputs).Single();
                    values[i] = original - epsilon;
                    double minus = model.PredictPorts(inputs).Single();
                    values[i] = original;
                    Near(derivatives[i], (plus - minus) / (2 * epsilon), $"Finite difference: {model.ParameterCount} {kind} {i}", 1e-8);
                }
            }
        }
    }

    private static void HandoffInstallsOrPaysForFallback(string point)
    {
        const int seed = 503;
        var checkpoint = Network.Create(seed);
        checkpoint.Weights.Clear();
        checkpoint.ParametersAt("A")[0] = 1;
        checkpoint.ParametersAt("C")[0] = point == "C" ? 1_000 : 1;
        checkpoint.ParametersAt("E")[0] = point == "E" ? 1_000 : 1;
        var initial = checkpoint.Weights.ToArray();
        var train = Enumerable.Repeat(new Sample(0, 0, 0.4), 96).ToArray();
        var fails = Enumerable.Repeat(new Sample(1, 0, 0.4), 96).ToArray();
        var batches = Experiment.Batches(seed, 6, 661);
        var module = FivePointGraph.Template(point + "/");
        var independentlyFitted = checkpoint.Expand(point, seed, module);
        var local = independentlyFitted.ExtractChildren(module);
        var trainTrace = checkpoint.Trace(point, train);
        var calibrationTrace = checkpoint.Trace(point, fails);
        local.TrainLocal(trainTrace, Experiment.Batches(seed, 7, 128), 16, 128, 0.035);
        independentlyFitted.InstallChildren(local);

        var pass = Experiment.PrepareHandoff(point, seed, checkpoint, train, train);
        CheckHandoff(pass, true);
        CheckBits(pass.Deployment.Weights, independentlyFitted.Weights, $"{point}: pass installs only fitted child weights");
        Near(pass.PortRmse.Single(), Math.Abs(local.PredictPorts(trainTrace[0].Inputs).Single() - trainTrace[0].Outputs.Single()), "Pass RMSE");
        var attemptedPass = Experiment.TryReplace(point, seed, checkpoint, train, train, batches);
        CheckCost(attemptedPass.Trained.Cost, 44, 281, 59_136, 269_324, 676);
        independentlyFitted.Train(train, batches, 16, 281, 0.035);
        CheckBits(attemptedPass.Trained.Model.Weights, independentlyFitted.Weights, $"{point}: pass trains deployed graph for exactly 281 steps");

        var failed = Experiment.TryReplace(point, seed, checkpoint, train, fails, batches);
        CheckHandoff(failed.Handoff, false);
        Near(failed.Handoff.PortRmse.Single(), Math.Abs(local.PredictPorts(calibrationTrace[0].Inputs).Single() - calibrationTrace[0].Outputs.Single()),
            $"{point}: failed RMSE uses its own boundary trace", 1e-9);
        CheckCost(failed.Trained.Cost, 24, 516, 59_136, 269_664, 336);
        var expected = checkpoint.Fork();
        expected.Train(train, batches, 16, 516, 0.035);
        Require(failed.Trained.Model.Graph == checkpoint.Graph, $"{point}: failed candidate is discarded.");
        CheckBits(failed.Trained.Model.Weights, expected.Weights, $"{point}: paid fallback uses the 516-step prefix");
        CheckBits(checkpoint.Weights, initial, $"{point}: checkpoint is unchanged");
    }

    private static void LegacyEAnchors()
    {
        // FixedEWideControl's recorded E pass and E fallback on ridge, calibration domain 31.
        Check(409, true, 0.016012279886471213, 0.029551946136561313, 0.03188906433349406, 0.034845371759028666, 0.037323638914452874);
        Check(419, false, 0.10233526825467637, 0.03628834515363041, 0.0397044548035584, 0.03604790091272155, 0.038040584797336484);

        static void Check(int seed, bool passed, double rmse, double validation, double test, double continueValidation, double continueTest)
        {
            var trial = Experiment.TrainAndLock(seed);
            var outcome = Experiment.Observe(trial, Experiment.Data(seed, 2, 192), Experiment.Data(seed, 3, 512));
            CheckHandoff(trial.E.Handoff, passed);
            Near(outcome.E.CalibrationRmse.Single(), rmse, $"Legacy {seed} E calibration");
            Near(outcome.E.Outcome.ValidationMse, validation, $"Legacy {seed} E validation");
            Near(outcome.E.Outcome.TestMse, test, $"Legacy {seed} E test");
            Near(outcome.Continue.ValidationMse, continueValidation, $"Legacy {seed} continue validation");
            Near(outcome.Continue.TestMse, continueTest, $"Legacy {seed} continue test");
        }
    }

    private static void SharedBatchesAndReproducibility()
    {
        const int seed = 503;
        var trial = Experiment.TrainAndLock(seed);
        var train = Experiment.Data(seed, 1, 96);
        var batches = Experiment.Batches(seed, 6, 661);
        var stream = new RandomStream(seed, 6);
        Require(batches.All(index => index == stream.Index(96)), "A single domain-6 stream fixes the ordered task batches.");
        var expected = trial.Checkpoint.Fork();
        expected.Train(train, batches, 16, 661, 0.035);
        CheckCost(trial.Continue.Cost, 24, 661, 0, 269_688, 312);
        CheckBits(trial.Continue.Model.Weights, expected.Weights, "Continue consumes the entire 661-step sequence");
        var repeated = Experiment.TrainAndLock(seed);
        CheckBits(trial.Checkpoint.Weights, repeated.Checkpoint.Weights, "Repeat checkpoint");
        CheckBits(trial.Continue.Model.Weights, repeated.Continue.Model.Weights, "Repeat continue");
        CheckBits(trial.C.Trained.Model.Weights, repeated.C.Trained.Model.Weights, "Repeat C");
        CheckBits(trial.E.Trained.Model.Weights, repeated.E.Trained.Model.Weights, "Repeat E");

        var validation = Experiment.Data(seed, 2, 192);
        var test = Experiment.Data(seed, 3, 512);
        var row = Experiment.Observe(trial, validation, test);
        string json = Serialize(row);
        Require(json == Serialize(Experiment.Observe(repeated, validation, test)), "Repeat report is identical.");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var reference = root.GetProperty("placementReference")[0];
        string[] fields = ["seed", "checkpointValidationMse", "continueValidationMse", "continueTestMse", "continueCost", "cTestMse", "eTestMse", "cPassed", "ePassed"];
        Require(reference.EnumerateObject().Select(property => property.Name).SequenceEqual(fields) &&
            reference.GetProperty("seed").GetInt32() == seed && reference.GetProperty("continueCost").GetInt64() == 269_688 &&
            reference.GetProperty("checkpointValidationMse").GetDouble() == row.CheckpointValidationMse &&
            reference.GetProperty("cTestMse").GetDouble() == row.C.Outcome.TestMse && reference.GetProperty("eTestMse").GetDouble() == row.E.Outcome.TestMse &&
            root.GetProperty("summary").GetProperty("cMinusE").GetProperty("pairs").GetInt32() == 1,
            "Exact seed-aligned reference schema and unfiltered primary pair.");

        static string Serialize(SeedResult row) => JsonSerializer.Serialize(PlacementReport.Create([row]), PlacementJsonContext.Default.PlacementReport);
    }

    private static double NodeValue(ReadOnlySpan<double> weights, double x0, double x1)
    {
        double z = weights[0] * x0 + weights[1] * x1 + weights[2];
        return z + weights[3] * Math.Tanh(z);
    }

    private static void CheckHandoff(Experiment.Handoff handoff, bool passed) =>
        Require(handoff.Passed == passed && handoff.PortRmse.Length == 1 && (handoff.PortRmse[0] <= 0.10) == passed &&
            handoff.Cost == new HandoffCost(4_608, 128, 52_224, 2_304) && handoff.Cost.Total == 59_136, "Inclusive handoff decision and costs.");

    private static void CheckCost(TrainingCost actual, int parameters, int updates, long upfront, long spent, long remainder)
    {
        long updateCost = 17L * parameters;
        Require(actual == new TrainingCost(270_000, parameters, updates, updateCost, updates * updateCost, upfront) &&
            actual.ActualCost == spent && actual.Remainder == remainder, "Exact charged cost and remaining units.");
    }

    private static void CheckBits(ReadOnlySpan<double> actual, ReadOnlySpan<double> expected, string message)
    {
        Require(actual.Length == expected.Length, $"{message}: length.");
        for (int i = 0; i < actual.Length; i++)
            Require(BitConverter.DoubleToInt64Bits(actual[i]) == BitConverter.DoubleToInt64Bits(expected[i]), $"{message}: weight {i}.");
    }

    private static void Near(double actual, double expected, string message, double tolerance = 1e-11) =>
        Require(Math.Abs(actual - expected) <= tolerance, $"{message}: expected {expected:R}, got {actual:R}.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
