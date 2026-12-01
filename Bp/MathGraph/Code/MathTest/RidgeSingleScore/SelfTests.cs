namespace MathGraph.RidgeSingleScore;

internal static class SelfTests
{
    private const int FixtureSeed = 503;

    internal static void Run()
    {
        OrderedReplacement();
        LossAdjointsAndDirections();
        ScoreEdgesAndScaling();
        ScoringUsesOnlyFirst16AndPreservesWeights();
        CheckpointPrefixesAndIsolation();
        MatchedArmsAndCosts();
    }

    private static void OrderedReplacement()
    {
        var root = Network.Create(FixtureSeed);
        var rootTemplate = FivePointGraph.Template("");
        Require(rootTemplate.Edges.Length == 6 && root.ParameterCount == 24, "Root shape and parameter count.");
        var sample = new Sample(0.63, -0.27, 0);
        double[]? firstInitialization = null;
        foreach (string point in SingleScore.Points)
        {
            var module = FivePointGraph.Template(point + "/");
            var expanded = root.Expand(point, FixtureSeed, module);
            var local = expanded.ExtractChildren(module);
            Require(expanded.ParameterCount == 44 && local.ParameterCount == 24, "Real full and local parameter counts.");
            Require(expanded.Graph.Leaves.Count == 9 && !expanded.Graph.Leaves.Any(leaf => leaf.Id == point), "Parent removed.");
            Require(expanded.Graph.Edges.All(edge => edge.From.Vertex != point && edge.To.Vertex != point), "No stale parent edges.");
            int slot = point == "D" ? 1 : 0;
            Port source0 = new(point == "E" ? "C" : "A", point == "E" ? 0 : slot);
            Port source1 = new(point == "E" ? "D" : "B", point == "E" ? 0 : slot);
            Require(expanded.Graph.Edges.Contains(new(source0, new(point + "/A", 0))), "Ordered input 0.");
            Require(expanded.Graph.Edges.Contains(new(source1, new(point + "/B", 0))), "Ordered input 1.");
            Require(expanded.Graph.Edges.Contains(new(new(point + "/E", 0), new(point == "E" ? "T" : "E", slot))), "Ordered output.");
            var trace = root.Trace(point, [sample]).Single();
            double localOutput = local.PredictPorts(trace.Inputs).Single();
            Near(expanded.Predict(sample), root.PredictWithOutputPerturbation(sample, point, localOutput - trace.Outputs[0]), "Deployment forwards the actual local output.");
            firstInitialization ??= local.Weights.ToArray();
            SameWeights(local.Weights, firstInitialization, "All locations share the same initialization.");
        }
    }

    private static void LossAdjointsAndDirections()
    {
        const double epsilon = 1e-5;
        var train = Experiment.Data(FixtureSeed, Experiment.TrainDomain, Experiment.TrainSize);
        var (checkpoint, _) = Experiment.CreateCheckpoints(FixtureSeed, train);
        var model = checkpoint.Model;
        var traces = model.ObserveLoss(train.AsSpan(0, SingleScore.Count));
        var q = new double[SingleScore.Count];
        for (int p = 0; p < SingleScore.Points.Count; p++)
        {
            string point = SingleScore.Points[p];
            var observations = traces[p];
            var leafTrace = model.Trace(point, train[..SingleScore.Count]);
            SingleScore.CenteredProducts(observations, q);
            double plus = 0;
            double minus = 0;
            double projection = 0;
            for (int i = 0; i < SingleScore.Count; i++)
            {
                var sample = train[i];
                var observation = observations[i];
                Near(observation.U, leafTrace[i].Inputs[0], "Trace input 0.");
                Near(observation.V, leafTrace[i].Inputs[1], "Trace input 1.");
                Near(observation.Y, leafTrace[i].Outputs[0], "Trace post-activation output.");
                double numeric = (Loss(sample, epsilon) - Loss(sample, -epsilon)) / (2 * epsilon);
                Near(observation.G, numeric, $"{point} post-activation adjoint.");
                if (point == "E") Near(observation.G, model.Predict(sample) - sample.Y, "E adjoint is unscaled residual.");
                plus += Loss(sample, epsilon * q[i]);
                minus += Loss(sample, -epsilon * q[i]);
                projection += observation.G * q[i];
            }
            double numericDirection = (plus - minus) / (2 * epsilon);
            double energy = q.Sum(value => value * value);
            Require(energy > 1e-24 && Math.Abs(numericDirection) > 1e-7, "Finite difference fixture is nondegenerate.");
            Near(projection, numericDirection, $"{point} joint direction derivative.");
            Near(SingleScore.Measure(observations), numericDirection * numericDirection / (16 * energy), $"{point} directional score.");

            double Loss(Sample sample, double delta)
            {
                double residual = model.PredictWithOutputPerturbation(sample, point, delta) - sample.Y;
                return 0.5 * residual * residual;
            }
        }
    }

    private static void ScoreEdgesAndScaling()
    {
        var trace = Enumerable.Range(0, 16).Select(i => new LeafObservation(i, i % 3, 12, 1 - i * i)).ToArray();
        double original = SingleScore.Measure(trace);
        Require(original > 0, "Scaling fixture is nonzero.");
        Near(original, SingleScore.Measure(trace.Select(row => row with { U = 16 - 8 * row.U, V = 3 + 2 * row.V }).ToArray()),
            "Affine feature scaling preserves score above cutoff.");
        Near(9 * original, SingleScore.Measure(trace.Select(row => row with { G = -3 * row.G }).ToArray()), "Gradient scaling squares.");
        Require(SingleScore.Measure(trace.Select(row => row with { U = 1 }).ToArray()) == 0, "Zero feature returns zero.");
        Require(SingleScore.Measure(Weak(2e-13)) == 0, "Nonzero energy below cutoff returns zero.");
        Near(SingleScore.Measure(Weak(3e-13)), 1, "Energy above cutoff is scored.");
        Require(new LeafScores(0, 0, 0).Winner == "C", "All ties choose C.");
        Require(new LeafScores(1, 0, 1).Winner == "C", "C/E tie chooses C.");
        Require(new LeafScores(0, 1, 1).Winner == "D", "D/E tie chooses D.");
        Require(new LeafScores(1, 1, 2).Winner == "E", "Strict maximum wins.");
        Require(Experiment.PassesGate([0.10, 0.05]), "Calibration threshold is inclusive per port.");
        Require(!Experiment.PassesGate([0.05, Math.BitIncrement(0.10)]), "One over-threshold port fails.");
        static LeafObservation[] Weak(double scale) => Enumerable.Range(0, 16)
            .Select(i => new LeafObservation(i % 2 == 0 ? 1 : -1, i % 2 == 0 ? scale : -scale, 0, 1)).ToArray();
    }

    private static void ScoringUsesOnlyFirst16AndPreservesWeights()
    {
        var train = Experiment.Data(FixtureSeed, Experiment.TrainDomain, Experiment.TrainSize);
        var (early, _) = Experiment.CreateCheckpoints(FixtureSeed, train);
        var model = early.Model;
        double[] original = model.Weights.ToArray();
        double prediction = model.Predict(train[^1]);
        var scores = SingleScore.Evaluate(model, train);
        Require(SingleScore.Evaluate(model, train[..16]) == scores, "Scoring is exactly the ordered first 16 samples.");
        var changed = train.ToArray();
        Array.Fill(changed, new Sample(17, 19, 23), 16, changed.Length - 16);
        Require(SingleScore.Evaluate(model, changed) == scores, "Later rows cannot affect the scores.");
        changed[0] = changed[0] with { Y = changed[0].Y + 100 };
        Require(SingleScore.Evaluate(model, changed) != scores, "The first row contributes to the scores.");
        SameWeights(model.Weights, original, "Scoring doesn't mutate model parameters.");
        Require(model.Predict(train[^1]) == prediction, "Scoring doesn't change predictions.");
    }

    private static void CheckpointPrefixesAndIsolation()
    {
        var train = Experiment.Data(FixtureSeed, Experiment.TrainDomain, Experiment.TrainSize);
        var (early, late) = Experiment.CreateCheckpoints(FixtureSeed, train);
        Require(early.WarmupUpdates == 64 && late.WarmupUpdates == 256, "Both checkpoint labels.");
        var earlyBatches = Experiment.Batches(FixtureSeed, 5, 64);
        var lateBatches = Experiment.Batches(FixtureSeed, 5, 256);
        Require(lateBatches.AsSpan(0, earlyBatches.Length).SequenceEqual(earlyBatches), "Warmup batch prefix.");
        var baselineEarly = Network.Create(FixtureSeed);
        baselineEarly.Train(train, earlyBatches, 16, 64, 0.035);
        SameWeights(early.Model.Weights, baselineEarly.Weights, "64-step standalone baseline.");
        var baselineLate = Network.Create(FixtureSeed);
        baselineLate.Train(train, lateBatches, 16, 256, 0.035);
        SameWeights(late.Model.Weights, baselineLate.Weights, "256-step standalone baseline.");
        Require(!early.Model.Weights.SequenceEqual(late.Model.Weights), "Snapshots are different stages.");
        var batches = Experiment.Batches(FixtureSeed, 6, 661);
        var shorter = Experiment.Batches(FixtureSeed, 6, 280);
        Require(batches.AsSpan(0, shorter.Length).SequenceEqual(shorter), "Task batch prefixes across arm lengths.");
        var locked = Experiment.TrainAndLock(FixtureSeed);
        SameWeights(locked.Early.Checkpoint.Model.Weights, baselineEarly.Weights, "Early branches don't mutate the checkpoint.");
        SameWeights(locked.Late.Checkpoint.Model.Weights, baselineLate.Weights, "Late checkpoint doesn't inherit any action.");
        string random = SingleScore.Points[new RandomStream(FixtureSeed, 30).Index(3)];
        Require(locked.Early.Random.Proposal == random && locked.Late.Random.Proposal == random, "One random draw reused at both checkpoints.");
    }

    private static void MatchedArmsAndCosts()
    {
        var root = Network.Create(FixtureSeed);
        foreach (var leaf in root.Graph.Leaves) root.ParametersAt(leaf.Id).Clear();
        var train = new Sample[96];
        var batches = Experiment.Batches(FixtureSeed, 6, 661);
        Require(SingleScore.Cost == 1152, "Fixed scoring fee.");
        string random = SingleScore.Points[new RandomStream(FixtureSeed, 30).Index(3)];
        CheckSamePoint("E");
        CheckSamePoint(random);
        var continued = Experiment.TrainArm(null, 0, FixtureSeed, root, train, train, batches);
        CheckCost(continued, 24, 0, 0, 661, 408, 269688);
        Require(continued.Handoff is null && continued.Proposal is null, "Continue submits no proposal.");

        var fallbackRoot = root.Fork();
        fallbackRoot.ParametersAt("A")[0] = 1;
        fallbackRoot.ParametersAt("C")[0] = 1;
        fallbackRoot.ParametersAt("E")[0] = 1;
        var calibration = Enumerable.Repeat(new Sample(1e6, 0, 0), 96).ToArray();
        var paidFallback = Experiment.TrainArm("E", SingleScore.Cost, FixtureSeed, fallbackRoot, train, calibration, batches);
        var freeFallback = Experiment.TrainArm("E", 0, FixtureSeed, fallbackRoot, train, calibration, batches);
        Require(paidFallback.Handoff is { Passed: false } && freeFallback.Handoff is { Passed: false }, "Both arms fail the independent calibration gate.");
        CheckCost(paidFallback, 24, 1152, 59136, 514, 408, 270000);
        CheckCost(freeFallback, 24, 0, 59136, 516, 408, 269664);
        var direct = fallbackRoot.Fork();
        direct.Train(train, batches, 16, 514, 0.035);
        SameWeights(paidFallback.Model.Weights, direct.Weights, "Paid fallback restarts from the untouched root.");

        void CheckSamePoint(string point)
        {
            var reference = Experiment.TrainArm(point, 0, FixtureSeed, root, train, train, batches);
            var freeDiagnostic = Experiment.TrainArm(point, 0, FixtureSeed, root, train, train, batches);
            var paid = Experiment.TrainArm(point, SingleScore.Cost, FixtureSeed, root, train, train, batches);
            Require(reference.Handoff is { Passed: true, Cost.Total: 59136 } && freeDiagnostic.Handoff is { Passed: true }
                && paid.Handoff is { Passed: true }, "Successful handoff charges the same local fitting.");
            Require(reference.Cost == freeDiagnostic.Cost && reference.Handoff!.PortRmse.SequenceEqual(freeDiagnostic.Handoff!.PortRmse)
                && reference.Handoff.PortRmse.SequenceEqual(paid.Handoff!.PortRmse), "Same-point arms have identical gates and setup.");
            SameWeights(reference.Model.Weights, freeDiagnostic.Model.Weights, "Free same-point result matches the corresponding control.");
            CheckCost(freeDiagnostic, 44, 0, 59136, 281, 748, 269324);
            CheckCost(paid, 44, 1152, 59136, 280, 748, 269728);
        }
    }

    private static void CheckCost(Experiment.TrainedArm arm, int parameters, long score, long handoff, int updates, long updateCost, long actual)
    {
        var cost = arm.Cost;
        Require(cost == new TrainingCost(270000, parameters, score, handoff, updates, updateCost)
            && cost.ActualCost == actual && cost.Remainder >= 0 && cost.Remainder < updateCost, "Budget charges and floors the task update count.");
    }

    private static void SameWeights(ReadOnlySpan<double> actual, ReadOnlySpan<double> expected, string message)
    {
        Require(actual.Length == expected.Length, message);
        for (int i = 0; i < actual.Length; i++)
            Require(BitConverter.DoubleToInt64Bits(actual[i]) == BitConverter.DoubleToInt64Bits(expected[i]), message);
    }

    private static void Near(double actual, double expected, string message) =>
        Require(Math.Abs(actual - expected) <= 1e-8 * Math.Max(1, Math.Abs(expected)), $"{message} Expected {expected:R}, got {actual:R}.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
