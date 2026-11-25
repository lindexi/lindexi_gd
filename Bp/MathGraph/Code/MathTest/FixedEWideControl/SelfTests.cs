using System.Text.Json;

namespace MathGraph.FixedEWideControl;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedTopologyAndInitialization();
        FiniteDifferences();
        HandoffInstallsOrPaysForFallback();
        LegacyFivePointAnchors();
        SharedBatchesAndReproducibility();
    }

    private static void OrderedTopologyAndInitialization()
    {
        const int seed = 409;
        var root = Network.Create(seed);
        var five = root.Expand("E", seed);
        var wide = root.Widen("E", seed);
        Require(five.Graph.Leaves.Count == 9 && five.Graph.Edges.Count == 15 && five.ParameterCount == 44, "Legacy five-point shape.");
        string[] children = ["H1", "H2", "H3", "M1", "M2", "O"];
        Require(wide.Graph.Leaves.SequenceEqual(root.Graph.Leaves.Take(4).Concat(children.Select(id => new Leaf("E/" + id, 2, 1)))) &&
            wide.ParameterCount == 44, "Six real nodes replace E; nothing keeps the original E.");
        Edge[] edges =
        [
            new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E/H1", 0)), new(new("C", 0), new("E/H2", 0)), new(new("C", 0), new("E/H3", 0)),
            new(new("D", 0), new("E/H1", 1)), new(new("D", 0), new("E/H2", 1)), new(new("D", 0), new("E/H3", 1)),
            new(new("S0", 0), new("A", 0)), new(new("S1", 0), new("B", 0)), new(new("E/O", 0), new("T", 0)),
            new(new("E/H1", 0), new("E/M1", 0)), new(new("E/H2", 0), new("E/M1", 1)),
            new(new("E/H2", 0), new("E/M2", 0)), new(new("E/H3", 0), new("E/M2", 1)),
            new(new("E/M1", 0), new("E/O", 0)), new(new("E/M2", 0), new("E/O", 1))
        ];
        Require(wide.Graph.Edges.SequenceEqual(edges), "Exact ordered substitutions, including shared H2, unique external O and no bypass.");

        var local = wide.ExtractChildren(FivePointGraph.WideTemplate("E/"));
        Require(local.ParameterCount == 24 && local.Weights.SequenceEqual(wide.Weights[20..]), "Local parameter layout.");
        var stream = new RandomStream(seed, 24);
        for (int p = 0; p < 24; p += 4)
        {
            double scale = 0.9 / Math.Sqrt(2);
            Require(local.Weights.Slice(p, 4).SequenceEqual(new[] { scale * Draw(), scale * Draw(), 0.15 * Draw(), 0.25 * Draw() }),
                $"Domain-24 initializer for {children[p / 4]}.");
        }

        Sample[] data = [new(0.63, -0.27, 0), new(-0.4, 0.15, 0)];
        foreach (var expanded in new[] { five, wide })
        {
            Require(expanded.Weights[..20].SequenceEqual(root.Weights[..20]), "Untouched weights are exactly preserved.");
            foreach (var leaf in root.Graph.Leaves.Take(4))
                Require(root.Trace(leaf.Id, data).Zip(expanded.Trace(leaf.Id, data)).All(pair =>
                    pair.First.Inputs.SequenceEqual(pair.Second.Inputs) && pair.First.Outputs.SequenceEqual(pair.Second.Outputs)),
                    $"Untouched values at {leaf.Id}.");
        }
        foreach (var sample in data)
        {
            var trace = root.Trace("E", [sample]).Single();
            double u = trace.Inputs[0], v = trace.Inputs[1];
            double h1 = NodeValue(local.Weights[..4], u, v), h2 = NodeValue(local.Weights[4..8], u, v), h3 = NodeValue(local.Weights[8..12], u, v);
            double m1 = NodeValue(local.Weights[12..16], h1, h2), m2 = NodeValue(local.Weights[16..20], h2, h3);
            double expected = NodeValue(local.Weights[20..24], m1, m2);
            Near(local.PredictPorts(trace.Inputs).Single(), expected, "Independent scalar DAG evaluation");
            Near(wide.Predict(sample), expected, "Global E replacement receives actual ordered local inputs");
        }
        Require(wide.Predict(data[0]) != five.Predict(data[0]), "Shared stream is not shared initial functions.");
        root.Weights[20..].Fill(100);
        Require(root.Widen("E", seed).Weights.SequenceEqual(wide.Weights), "Wide initialization does not depend on original E parameters.");

        double Draw() => 2 * stream.Uniform() - 1;
        static double NodeValue(ReadOnlySpan<double> weights, double x0, double x1)
        {
            double z = weights[0] * x0 + weights[1] * x1 + weights[2];
            return z + weights[3] * Math.Tanh(z);
        }
    }

    private static void FiniteDifferences()
    {
        var root = Network.Create(409);
        var five = root.Expand("E", 409);
        var wide = root.Widen("E", 409);
        Check(root);
        Check(five);
        Check(wide);
        Check(five.ExtractChildren(FivePointGraph.Template("E/")));
        Check(wide.ExtractChildren(FivePointGraph.WideTemplate("E/")));

        static void Check(Network model)
        {
            double[] inputs = [0.63, -0.27];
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
                    double central = (plus - minus) / (2 * epsilon);
                    Require(Math.Abs(central) > 1e-8, $"Nonzero derivative fixture: {model.ParameterCount} {kind} {i}.");
                    Near(derivatives[i], central, $"{model.ParameterCount} {kind} {i}", 1e-8);
                }
            }
        }
    }

    private static void HandoffInstallsOrPaysForFallback()
    {
        const int seed = 409;
        var checkpoint = Network.Create(seed);
        checkpoint.Weights.Clear();
        checkpoint.Weights[0] = 1;
        checkpoint.Weights[12] = 1;
        checkpoint.Weights[20] = 1_000;
        var initial = checkpoint.Weights.ToArray();
        var train = Enumerable.Repeat(new Sample(0, 0, 0.4), Experiment.TrainSize).ToArray();
        var fails = Enumerable.Repeat(new Sample(1, 0, 0.4), Experiment.CalibrationSize).ToArray();
        var batches = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        foreach (bool wide in new[] { false, true })
        {
            var fitted = wide ? checkpoint.Widen("E", seed) : checkpoint.Expand("E", seed);
            var child = fitted.ExtractChildren(wide ? FivePointGraph.WideTemplate("E/") : FivePointGraph.Template("E/"));
            var unfitted = child.Weights.ToArray();
            var trace = checkpoint.Trace("E", train);
            child.TrainLocal(trace, Experiment.Batches(seed, Experiment.LocalDomain, 128), 16, 128, 0.035);
            Require(!child.Weights.SequenceEqual(unfitted), "Local fitting updates initialized weights.");
            var pass = Experiment.PrepareHandoff(seed, checkpoint, train, train, wide);
            CheckHandoff(pass, true);
            Require(pass.Deployment.Weights[..20].SequenceEqual(initial.AsSpan(0, 20)) && pass.Deployment.Weights[20..].SequenceEqual(child.Weights),
                "A successful handoff installs the independently fitted weights and only those weights.");
            Near(pass.PortRmse.Single(), Math.Abs(child.PredictPorts(trace[0].Inputs).Single() - trace[0].Outputs.Single()), "Reported fitted calibration RMSE");
            var attemptedPass = Experiment.TryReplace(seed, checkpoint, train, train, batches, wide);
            CheckCost(attemptedPass.Trained.Cost, 44, 281, 59_136, 269_324, 676);
            pass.Deployment.Train(train, batches, 16, 281, 0.035);
            Require(attemptedPass.Trained.Model.Weights.SequenceEqual(pass.Deployment.Weights), "Pass trains the installed graph for the 281-step prefix.");

            var failed = Experiment.TryReplace(seed, checkpoint, train, fails, batches, wide);
            CheckHandoff(failed.Handoff, false);
            CheckCost(failed.Trained.Cost, 24, 516, 59_136, 269_664, 336);
            var expected = checkpoint.Fork();
            expected.Train(train, batches, 16, 516, 0.035);
            Require(failed.Trained.Model.Weights.SequenceEqual(expected.Weights) && checkpoint.Weights.SequenceEqual(initial),
                "Failure discards fitted children, pays for the attempt and uses the unchanged root's 516-step prefix.");
        }
    }

    private static void LegacyFivePointAnchors()
    {
        // FixedEActions domain-4 anchors, plus the prior FixedECalibration domain-31 report.
        Check(227, 4, true, 0.03311369503851652, 0.02880049993399531, 0.032079273593834695);
        Check(233, 4, false, 0.12393084021398586, null, 0.036048817940805424);
        Check(311, 31, true, 0.04428678970364643, 0.03586247333989338, 0.028580902618824577);

        static void Check(int seed, int domain, bool passed, double rmse, double? validation, double test)
        {
            var train = Experiment.Data(seed, 1, 96);
            var checkpoint = Experiment.CreateCheckpoint(seed, train);
            var attempt = Experiment.TryReplace(seed, checkpoint, train, Experiment.Data(seed, domain, 96), Experiment.Batches(seed, 6, 661), wide: false);
            CheckHandoff(attempt.Handoff, passed);
            Near(attempt.Handoff.PortRmse.Single(), rmse, $"Legacy seed {seed}, domain {domain} RMSE", 1e-11);
            if (validation is double expected)
                Near(Experiment.Mse(attempt.Trained.Model, Experiment.Data(seed, 2, 192)), expected, $"Legacy seed {seed} validation", 1e-11);
            Near(Experiment.Mse(attempt.Trained.Model, Experiment.Data(seed, 3, 512)), test, $"Legacy seed {seed} test", 1e-11);
            if (seed == 311)
            {
                var continued = Experiment.TrainTask(checkpoint.Fork(), train, Experiment.Batches(seed, 6, 661), 0);
                CheckCost(continued.Cost, 24, 661, 0, 269_688, 312);
                Near(Experiment.Mse(continued.Model, Experiment.Data(seed, 2, 192)), 0.04098009671197636, "Legacy continue validation", 1e-11);
                Near(Experiment.Mse(continued.Model, Experiment.Data(seed, 3, 512)), 0.033914185730658276, "Legacy continue test", 1e-11);
            }
        }
    }

    private static void SharedBatchesAndReproducibility()
    {
        const int seed = 409;
        var train = Experiment.Data(seed, 1, 96);
        var calibration = Experiment.Data(seed, 31, 96);
        var checkpoint = Experiment.CreateCheckpoint(seed, train);
        var batches = Experiment.Batches(seed, 6, 661);
        var domainSix = new RandomStream(seed, 6);
        Require(batches.All(i => i == domainSix.Index(96)), "A single domain-6 stream fixes the entire task batch sequence.");
        var trial = Experiment.TrainAndLock(seed);
        var continued = checkpoint.Fork();
        continued.Train(train, batches, 16, 661, 0.035);
        Require(continued.Weights.SequenceEqual(trial.Continue.Model.Weights), "Continue consumes all 661 batches.");
        CheckAttempt(trial.FivePoint, false);
        CheckAttempt(trial.WideSix, true);

        var validation = Experiment.Data(seed, 2, 192);
        var test = Experiment.Data(seed, 3, 512);
        var first = Experiment.Observe(trial, validation, test);
        var second = Experiment.Observe(Experiment.TrainAndLock(seed), validation, test);
        string json = Serialize(first);
        Require(json == Serialize(second), "Repeat trials produce identical report values and choices.");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var reference = root.GetProperty("sharedReference")[0];
        Require(reference.GetProperty("seed").GetInt32() == seed &&
            reference.GetProperty("fivePointCalibrationRmse").GetDouble() == first.FivePoint.CalibrationRmse.Single() &&
            reference.GetProperty("continueActualCost").GetInt64() == 269_688 &&
            root.GetProperty("summary").GetProperty("fivePointVsWideSix").GetProperty("pairs").GetInt32() == 1,
            "Report exports its seed-keyed shared reference and unfiltered primary pair.");

        void CheckAttempt(Experiment.Attempt attempt, bool wide)
        {
            var handoff = Experiment.PrepareHandoff(seed, checkpoint, train, calibration, wide);
            int updates = handoff.Passed ? 281 : 516;
            Require(Experiment.Batches(seed, 6, updates).AsSpan().SequenceEqual(batches.AsSpan(0, updates * 16)), "The shorter stream is a shared prefix.");
            handoff.Deployment.Train(train, batches, 16, updates, 0.035);
            Require(handoff.Deployment.Weights.SequenceEqual(attempt.Trained.Model.Weights) &&
                attempt.Handoff.PortRmse.SequenceEqual(handoff.PortRmse), "Attempt uses the shared task prefix and independently reproducible handoff.");
        }

        static string Serialize(SeedResult row) => JsonSerializer.Serialize(WideReport.Create([row]), WideJsonContext.Default.WideReport);
    }

    private static void CheckHandoff(Experiment.Handoff handoff, bool passed) =>
        Require(handoff.Passed == passed && handoff.PortRmse.Length == 1 && (handoff.PortRmse[0] <= 0.10) == passed &&
            handoff.Cost == new HandoffCost(4_608, 128, 52_224, 2_304) && handoff.Cost.Total == 59_136, "Inclusive handoff decision and costs.");

    private static void CheckCost(TrainingCost actual, int parameters, int updates, long upfront, long spent, long remainder)
    {
        long updateCost = 17L * parameters;
        Require(actual == new TrainingCost(270_000, parameters, updates, updateCost, updates * updateCost, upfront) &&
            actual.ActualCost == spent && actual.Remainder == remainder, "Budget and whole-update remainder.");
    }

    private static void Near(double actual, double expected, string message, double tolerance = 1e-12) =>
        Require(Math.Abs(actual - expected) <= tolerance, FormattableString.Invariant($"{message}: expected {expected:R}, got {actual:R}."));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
