using System.Text.Json;

namespace MathGraph.FixedEDeepControl;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedTopologiesAndInitialization();
        CentralDifferences();
        HandoffInstallsOrPaysForFallback();
        LegacyFivePointAnchors();
        SharedBatchPrefixes();
        PairedReportIsReproducible();
    }

    private static void OrderedTopologiesAndInitialization()
    {
        const int seed = 409;
        var root = Network.Create(seed);
        Require(root.ParameterCount == 24 && root.Graph.Leaves.Count == 5 && root.Graph.Edges.Count == 9, "Root topology and count");
        var five = root.Expand("E", seed);
        Require(five.ParameterCount == 44 && five.Graph.Leaves.Count == 9 && five.Graph.Edges.Count == 15
            && five.ExtractChildren(FivePointGraph.Template("E/")).ParameterCount == 24, "Five-point topology and counts");

        var deep = root.Deepen("E", seed);
        string[] names = ["E/H1", "E/H2", "E/H3", "E/H4", "E/H5", "E/O"];
        Edge[] expected =
        [
            new(new("C", 0), new("E/H1", 0)), new(new("D", 0), new("E/H1", 1)),
            new(new("E/H1", 0), new("E/H2", 0)), new(new("D", 0), new("E/H2", 1)),
            new(new("E/H2", 0), new("E/H3", 0)), new(new("C", 0), new("E/H3", 1)),
            new(new("E/H3", 0), new("E/H4", 0)), new(new("D", 0), new("E/H4", 1)),
            new(new("E/H4", 0), new("E/H5", 0)), new(new("C", 0), new("E/H5", 1)),
            new(new("E/H5", 0), new("E/O", 0)), new(new("D", 0), new("E/O", 1)),
            new(new("E/O", 0), new("T", 0))
        ];
        var upstream = root.Graph.Edges.Where(edge => edge.From.Vertex != "E" && edge.To.Vertex != "E");
        Require(deep.Graph.Leaves.SequenceEqual(root.Graph.Leaves.Where(leaf => leaf.Id != "E")
            .Concat(names.Select(name => new Leaf(name, 2, 1)))), "Six actual compute nodes without the old E");
        Require(deep.Graph.Edges.Count == 19 && deep.Graph.Edges.ToHashSet().SetEquals(upstream.Concat(expected)),
            "Exact ordered deep wiring, including repeated boundary inputs and one output");
        var local = deep.ExtractChildren(FivePointGraph.DeepTemplate("E/"));
        Require(deep.ParameterCount == 44 && local.ParameterCount == 24, "Matched whole-graph and local counts");
        Require(deep.Weights[..20].SequenceEqual(root.Weights[..20]), "Replacing E preserves upstream weights");
        var random = new RandomStream(seed, 24);
        double[] scales = [0.9 / Math.Sqrt(2), 0.9 / Math.Sqrt(2), 0.15, 0.25];
        for (int i = 0; i < local.ParameterCount; i++)
            SameBits(local.Weights[i], scales[i % 4] * (2 * random.Uniform() - 1), $"Domain-24 H1 to O initialization weight {i}");

        var sample = new Sample(0.31, -0.47, 0);
        var trace = root.Trace("E", [sample]).Single();
        double u = trace.Inputs[0], v = trace.Inputs[1];
        var w = local.Weights;
        double h1 = Activate(w[..4], u, v);
        double h2 = Activate(w[4..8], h1, v);
        double h3 = Activate(w[8..12], h2, u);
        double h4 = Activate(w[12..16], h3, v);
        double h5 = Activate(w[16..20], h4, u);
        double output = Activate(w[20..], h5, v);
        SameBits(local.PredictPorts([u, v]).Single(), output, "Explicit deep recurrence");
        SameBits(deep.Predict(sample), output, "Installed graph sees original E's ordered upstream values");
    }

    private static double Activate(ReadOnlySpan<double> weights, double first, double second)
    {
        double z = weights[0] * first + weights[1] * second + weights[2];
        return z + weights[3] * Math.Tanh(z);
    }

    private static void CentralDifferences()
    {
        const int seed = 409;
        var root = Network.Create(seed);
        foreach (bool deep in new[] { false, true })
        {
            var graph = deep ? root.Deepen("E", seed) : root.Expand("E", seed);
            var module = deep ? FivePointGraph.DeepTemplate("E/") : FivePointGraph.Template("E/");
            graph.Weights.Fill(0.37);
            var local = graph.ExtractChildren(module);
            CheckGradients(local, [0.31, -0.47], $"{deep}: local");
            CheckGradients(graph, [0.61, -0.29], $"{deep}: whole graph (including all upstream parameters)");
        }
    }

    private static void CheckGradients(Network model, double[] inputs, string label)
    {
        const double step = 1e-5;
        var (parameters, inputGradients) = model.PredictionGradient(inputs, 0);
        for (int i = 0; i < model.ParameterCount; i++)
            Check(ref model.Weights[i], parameters[i], $"{label} parameter {i}");
        for (int i = 0; i < inputs.Length; i++)
            Check(ref inputs[i], inputGradients[i], $"{label} input {i}");

        void Check(ref double value, double analytic, string name)
        {
            double original = value;
            value = original + step;
            double plus = model.PredictPorts(inputs).Single();
            value = original - step;
            double minus = model.PredictPorts(inputs).Single();
            value = original;
            Require(Math.Abs(analytic) > 1e-6, $"{name}: nondegenerate fixture");
            Near(analytic, (plus - minus) / (2 * step), name, 1e-8);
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
        var train = Enumerable.Repeat(new Sample(0, 0, 0.4), 96).ToArray();
        var fails = Enumerable.Repeat(new Sample(1, 0, 0.4), 96).ToArray();
        var batches = Experiment.Batches(seed, 6, 661);
        foreach (bool deep in new[] { false, true })
        {
            var candidate = deep ? checkpoint.Deepen("E", seed) : checkpoint.Expand("E", seed);
            var local = candidate.ExtractChildren(deep ? FivePointGraph.DeepTemplate("E/") : FivePointGraph.Template("E/"));
            var unfitted = local.Weights.ToArray();
            var trace = checkpoint.Trace("E", train);
            local.TrainLocal(trace, Experiment.Batches(seed, 7, 128), 16, 128, 0.035);
            Require(!local.Weights.SequenceEqual(unfitted), "Local fitting changes weights");

            var prepared = Experiment.PrepareHandoff(seed, checkpoint, train, train, deep);
            CheckHandoff(prepared, true);
            Require(prepared.Deployment.Weights[..20].SequenceEqual(initial.AsSpan(0, 20))
                && prepared.Deployment.Weights[20..].SequenceEqual(local.Weights), "Handoff installs fitted weights only; upstream is frozen");
            Near(prepared.PortRmse.Single(), Math.Abs(local.PredictPorts(trace[0].Inputs).Single() - trace[0].Outputs.Single()), "Calibration uses fitted output");
            var pass = Experiment.TryReplace(seed, checkpoint, train, train, batches, deep);
            CheckCost(pass.Trained.Cost, 44, 281, 59_136, 269_324, 676);
            prepared.Deployment.Train(train, batches, 16, 281, 0.035);
            Require(pass.Trained.Model.Weights.SequenceEqual(prepared.Deployment.Weights), "Pass starts from the installed candidate");

            var failed = Experiment.TryReplace(seed, checkpoint, train, fails, batches, deep);
            CheckHandoff(failed.Handoff, false);
            CheckCost(failed.Trained.Cost, 24, 516, 59_136, 269_664, 336);
            var expected = checkpoint.Fork();
            expected.Train(train, batches, 16, 516, 0.035);
            Require(failed.Trained.Model.Weights.SequenceEqual(expected.Weights) && checkpoint.Weights.SequenceEqual(initial),
                "Fallback pays, discards the candidate, and starts a fresh copy of the unchanged checkpoint");
        }
    }

    private static void LegacyFivePointAnchors()
    {
        // FixedEActions self-test anchors and the historical FixedECalibration report.
        Check(227, 4, true, 0.03311369503851652, 0.02880049993399531, 0.032079273593834695);
        Check(233, 4, false, 0.12393084021398586, null, 0.036048817940805424);
        Check(311, 31, true, 0.04428678970364643, 0.03586247333989338, 0.028580902618824577);

        static void Check(int seed, int domain, bool passed, double rmse, double? validation, double test)
        {
            var train = Experiment.Data(seed, 1, 96);
            var checkpoint = Experiment.CreateCheckpoint(seed, train);
            var batches = Experiment.Batches(seed, 6, 661);
            var attempt = Experiment.TryReplace(seed, checkpoint, train, Experiment.Data(seed, domain, 96), batches, deep: false);
            CheckHandoff(attempt.Handoff, passed);
            Near(attempt.Handoff.PortRmse.Single(), rmse, $"Legacy seed {seed} calibration", 1e-11);
            if (validation is double expected)
                Near(Experiment.Mse(attempt.Trained.Model, Experiment.Data(seed, 2, 192)), expected, $"Legacy seed {seed} validation", 1e-11);
            Near(Experiment.Mse(attempt.Trained.Model, Experiment.Data(seed, 3, 512)), test, $"Legacy seed {seed} test", 1e-11);
            if (seed == 311)
            {
                var continued = Experiment.TrainTask(checkpoint.Fork(), train, batches, 0);
                CheckCost(continued.Cost, 24, 661, 0, 269_688, 312);
                Near(Experiment.Mse(continued.Model, Experiment.Data(seed, 2, 192)), 0.04098009671197636, "Legacy continue validation", 1e-11);
                Near(Experiment.Mse(continued.Model, Experiment.Data(seed, 3, 512)), 0.033914185730658276, "Legacy continue test", 1e-11);
            }
        }
    }

    private static void SharedBatchPrefixes()
    {
        const int seed = 499;
        var all = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        foreach (int length in new[] { 281, 516 })
            Require(all.AsSpan(0, length * 16).SequenceEqual(Experiment.Batches(seed, 6, length)), "Task schedules share the same prefix");
        Require(!Experiment.Batches(seed, 5, 128).SequenceEqual(Experiment.Batches(seed, 7, 128)), "Warmup/local streams differ");
        Require(Experiment.CalibrationDomain == 31 && !Experiment.Data(seed, 31, 96).SequenceEqual(Experiment.Data(seed, 4, 96)),
            "Calibration uses the decoupled seed domain");
    }

    private static void PairedReportIsReproducible()
    {
        var report = Experiment.Run();
        byte[] Serialize(DeepReport value) => JsonSerializer.SerializeToUtf8Bytes(value, DeepJsonContext.Default.DeepReport);
        Require(Serialize(report).SequenceEqual(Serialize(Experiment.Run())), "Complete report is bit-reproducible on rerun");
        Require(report.Seeds.Select(row => row.Seed).SequenceEqual(Experiment.Seeds) && report.Seeds.Length == 16, "All predeclared paired seeds reported once");
        Require(Comparison.Measure([3, -2, 0, -0.5]) == new Comparison(4, 0.125, -0.25, 2, 1, 1), "Paired differences, median, sign and ties");
        var pairs = report.Summary.HandoffPairs;
        Require(pairs.BothPass + pairs.BothFallback + pairs.OnlyFivePoint + pairs.OnlyDeepSix == 16, "Handoff categories partition the cohort");
        Require(report.Summary.FivePointVsDeepSix.Pairs == 16 && report.Summary.FivePointVsContinue.Pairs == 16
            && report.Summary.DeepSixVsContinue.Pairs == 16, "Fallback rows are included in every comparison");
        foreach (var row in report.Seeds)
        {
            CheckCost(row.Continue.Cost, 24, 661, 0, 269_688, 312);
            CheckAttempt(row.FivePoint);
            CheckAttempt(row.DeepSix);
            if (!row.FivePoint.Passed && !row.DeepSix.Passed)
                SameBits(row.FivePoint.Outcome.TestMse, row.DeepSix.Outcome.TestMse, "Both failed attempts deploy identical roots");
        }
    }

    private static void CheckAttempt(AttemptResult attempt)
    {
        Require(attempt.Passed == (attempt.CalibrationRmse.Single() <= 0.10) && attempt.Handoff.Total == 59_136,
            "Report reflects charged threshold decision");
        if (attempt.Passed)
            CheckCost(attempt.Outcome.Cost, 44, 281, 59_136, 269_324, 676);
        else
            CheckCost(attempt.Outcome.Cost, 24, 516, 59_136, 269_664, 336);
    }

    private static void CheckHandoff(Experiment.Handoff handoff, bool passed)
    {
        Require(handoff.Passed == passed && handoff.PortRmse.Single() <= 0.10 == passed, "Ordered calibration outcome");
        Require(handoff.Cost == new HandoffCost(4_608, 128, 52_224, 2_304), "Handoff cost breakdown");
    }

    private static void CheckCost(TrainingCost cost, int parameters, int updates, long upfront, long actual, long remaining)
    {
        Require(cost == new TrainingCost(270_000, parameters, updates, 17L * parameters, actual - upfront, upfront)
            && cost.ActualCost == actual && cost.Remainder == remaining, "Matched budget and task cost");
    }

    private static void SameBits(double actual, double expected, string message) =>
        Require(BitConverter.DoubleToInt64Bits(actual) == BitConverter.DoubleToInt64Bits(expected), $"{message}: {actual:R} vs {expected:R}");

    private static void Near(double actual, double expected, string message, double tolerance = 1e-12) =>
        Require(Math.Abs(actual - expected) <= tolerance, $"{message}: {actual:R} vs {expected:R}");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
