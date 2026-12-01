using System.Text.Json;

namespace MathGraph.InteractionSingleScore;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedPostActivationAdjoints();
        ScoreInvariants();
        FrozenTrainingPrefix();
        MatchedReplacementInitialization();
        PaidFallback();
        CheckpointPrefixes();
        PairedArmsAndReproducibility();
    }

    private static void OrderedPostActivationAdjoints()
    {
        var root = Network.Create(613);
        double[] a0 = [0.34, 0.12, 0.3];
        double[] a1 = [-0.8, -0.22, 0.27];
        double[] b0 = [-0.64, 0.03, 0.17];
        double[] b1 = [0.46, 0.28, -0.13];
        double[] c = [0.3, 0.5, -0.12, 0.42];
        double[] d = [0.75, -0.21, 0.04, -0.34];
        double[] e = [-0.7, 1.3, 0.22, 0.45];
        a0.CopyTo(root.ParametersAt("A"));
        a1.CopyTo(root.ParametersAt("A")[3..]);
        b0.CopyTo(root.ParametersAt("B"));
        b1.CopyTo(root.ParametersAt("B")[3..]);
        c.CopyTo(root.ParametersAt("C"));
        d.CopyTo(root.ParametersAt("D"));
        e.CopyTo(root.ParametersAt("E"));

        var sample = new Sample(0.63, -0.27, -0.4);
        var signals = root.TraceLossPorts([sample], Scoring.Points);
        double cu = Unary(a0, sample.X0), cv = Unary(b0, sample.X1);
        double du = Unary(a1, sample.X0), dv = Unary(b1, sample.X1);
        double yc = Binary(c, cu, cv), yd = Binary(d, du, dv);
        double z = e[0] * yc + e[1] * yd + e[2];
        double tanh = Math.Tanh(z);
        double prediction = z + e[3] * tanh;
        double residual = prediction - sample.Y;
        double slopeE = 1 + e[3] * (1 - tanh * tanh);
        CheckPorts(signals[0][0], cu, cv, residual * slopeE * e[0], "C");
        CheckPorts(signals[1][0], du, dv, residual * slopeE * e[1], "D");
        CheckPorts(signals[2][0], yc, yd, residual, "E");
        Near(prediction, root.Predict(sample), 1e-14, "Task prediction");

        const double h = 1e-6;
        Near((Loss(Binary(e, yc + h, yd)) - Loss(Binary(e, yc - h, yd))) / (2 * h), signals[0][0].G, 1e-8, "C output finite difference");
        Near((Loss(Binary(e, yc, yd + h)) - Loss(Binary(e, yc, yd - h))) / (2 * h), signals[1][0].G, 1e-8, "D output finite difference");
        Near((Loss(prediction + h) - Loss(prediction - h)) / (2 * h), signals[2][0].G, 1e-8, "E output finite difference");

        double Loss(double output) => 0.5 * (output - sample.Y) * (output - sample.Y);
    }

    private static void ScoreInvariants()
    {
        PortSignal[] signals = Enumerable.Range(0, 16).Select(i =>
        {
            double u = (i & 1) == 0 ? -1 : 1;
            double v = (i & 2) == 0 ? -1 : 1;
            return new PortSignal(u, v, 3 * u * v + 7);
        }).ToArray();
        Near(9, Scoring.Measure(signals), 0, "Known centered cross-feature score");
        Near(9, Scoring.Measure(signals.Select(s => new PortSignal(5 - 4 * s.U, -3 + 2 * s.V, s.G)).ToArray()),
            0, "Feature scaling, sign and translation leave the score unchanged");
        Near(36, Scoring.Measure(signals.Select(s => s with { G = 2 * s.G }).ToArray()), 0, "Gradient scaling is squared");
        Near(0, Scoring.Measure(signals.Select(s => s with { U = 2 }).ToArray()), 0, "Zero feature");
        Near(0, Scoring.Measure(signals.Select(s => s with { U = 1e-13 * s.U }).ToArray()), 0, "Norm floor");
        Require(new LeafScores(0, 0, 0).Winner() == "C", "All-zero tie chooses C.");
        Require(new LeafScores(2, 2, 1).Winner() == "C", "C-D tie chooses C.");
        Require(new LeafScores(2, 1, 2).Winner() == "C", "C-E tie chooses C.");
        Require(new LeafScores(1, 2, 2).Winner() == "D", "D-E tie chooses D.");
        Require(new LeafScores(1, 1, Math.BitIncrement(1)).Winner() == "E", "An inexact tie chooses the larger score.");
    }

    private static void FrozenTrainingPrefix()
    {
        var (train, _) = TrainingData(613);
        var checkpoint = Experiment.CreateCheckpoints(613, train)[0].Model;
        var weights = checkpoint.Weights.ToArray();
        var expected = Scoring.AtCheckpoint(checkpoint, train);
        var modified = (Sample[])train.Clone();
        for (int i = 16; i < modified.Length; i++) modified[i] = new(30, -60, 100);
        Require(expected == Scoring.AtCheckpoint(checkpoint, modified), "No sample after index 15 contributes to the scores.");
        modified[0] = modified[0] with { Y = modified[0].Y + 100 };
        Require(expected != Scoring.AtCheckpoint(checkpoint, modified), "The first training sample contributes to the scores.");
        CheckBits(weights, checkpoint.Weights, "Scoring does not update any weight");
    }

    private static void MatchedReplacementInitialization()
    {
        const int seed = 613;
        var root = Network.Create(seed);
        Require(root.ParameterCount == 24 && root.Graph.Edges.Count == 9, "Root has 24 parameters and six internal edges.");
        double[]? expected = null;
        var sample = new Sample(0.31, -0.52, 0);
        foreach (string point in Scoring.Points)
        {
            var module = FivePointGraph.Template(point + "/");
            var expanded = root.Expand(point, seed, module);
            var local = expanded.ExtractChildren(module);
            Require(expanded.ParameterCount == 44 && local.ParameterCount == 24, "Replacement/local parameter counts.");
            Require(expanded.Graph.Leaves.Count == 9 && expanded.Graph.Leaves.All(leaf => leaf.Id != point), "The old leaf is deleted.");
            Require(expanded.Graph.Edges.All(edge => edge.From.Vertex != point && edge.To.Vertex != point), "No edges through the deleted leaf.");
            expected ??= local.Weights.ToArray();
            CheckBits(expected, local.Weights, $"Same local initialization at {point}");

            var trace = root.Trace(point, [sample]).Single();
            double localOutput = local.PredictPorts(trace.Inputs)[0];
            var oldE = root.Trace("E", [sample]).Single();
            double expectedOutput = point switch
            {
                "C" => Binary(root.ParametersAt("E"), localOutput, oldE.Inputs[1]),
                "D" => Binary(root.ParametersAt("E"), oldE.Inputs[0], localOutput),
                _ => localOutput
            };
            Near(expectedOutput, expanded.Predict(sample), 1e-14, $"Ordered replacement output at {point}");
        }
    }

    private static void PaidFallback()
    {
        const int seed = 613;
        var root = Network.Create(seed);
        root.ParametersAt("A").Clear();
        root.ParametersAt("B").Clear();
        root.ParametersAt("C").Clear();
        root.ParametersAt("A")[0] = 1;
        root.ParametersAt("C")[0] = 1000;
        var train = new Sample[96];
        var calibration = Enumerable.Repeat(new Sample(1, 0, 0), 96).ToArray();
        var attempt = Experiment.PrepareHandoff("C", seed, root, train, calibration);
        Require(!attempt.Passed && attempt.CalibrationRmse > 0.10, "Forced calibration failure.");
        Require(attempt.Cost == new HandoffCost(4608, 128, 52224, 2304) && attempt.Cost.Total == 59136, "Failed handoff is charged in full.");
        CheckBits(root.Weights, attempt.Deployment.Weights, "Fallback starts from the unmodified checkpoint");
        Require(Experiment.Updates(270000 - 1152 - attempt.Cost.Total, attempt.Deployment.ParameterCount) == 514,
            "Failed paid proposal gets 514 updates, not the full budget.");
    }

    private static void CheckpointPrefixes()
    {
        const int seed = 613;
        var (train, _) = TrainingData(seed);
        var checkpoints = Experiment.CreateCheckpoints(seed, train);
        Require(checkpoints.Select(c => c.Step).SequenceEqual([64, 256]), "Expected checkpoint steps.");
        var early = Experiment.Batches(seed, 5, 64);
        var late = Experiment.Batches(seed, 5, 256);
        Require(late.AsSpan(0, early.Length).SequenceEqual(early), "Warmup batch prefix.");
        foreach (var checkpoint in checkpoints)
        {
            var root = Network.Create(seed);
            root.Train(train, late, checkpoint.Step);
            CheckBits(root.Weights, checkpoint.Model.Weights, $"Independent root replay through {checkpoint.Step}");
        }
    }

    private static void PairedArmsAndReproducibility()
    {
        const int seed = 613;
        var first = Experiment.TrainAndLock(seed);
        var second = Experiment.TrainAndLock(seed);
        var (train, calibration) = TrainingData(seed);
        var batches = Experiment.Batches(seed, 6, 661);
        string random = Scoring.Points[new RandomStream(seed, 30).Index(3)];
        var validation = Experiment.Data(seed, 2, 192);
        var test = Experiment.Data(seed, 3, 512);
        for (int i = 0; i < first.Length; i++)
        {
            var trial = first[i];
            Require(trial.Score.Point == trial.Scores.Winner() && trial.FixedE.Point == "E" && trial.Random.Point == random,
                "One precommitted proposal per arm; the random draw is reused across checkpoints.");
            Require(trial.FreeSamePoint.Point == trial.Score.Point && trial.FreeSamePoint.Passed == trial.Score.Passed &&
                trial.FreeSamePoint.CalibrationRmse == trial.Score.CalibrationRmse && trial.FreeSamePoint.Handoff == trial.Score.Handoff,
                "Free diagnostic uses the exact same placement, handoff and outcome as paid scoring.");
            CheckCost(trial.Score, 1152);
            CheckCost(trial.FreeSamePoint, 0);
            CheckCost(trial.FixedE, 0);
            CheckCost(trial.Random, 0);
            CheckCost(trial.Continue, 0);

            var start = Experiment.PrepareHandoff(trial.Scores.Winner(), seed, trial.Checkpoint.Model, train, calibration).Deployment;
            start.Train(train, batches, trial.Score.Cost.TaskUpdates);
            CheckBits(trial.Score.Model.Weights, start.Weights, "Paid arm is the shared task prefix of the same-location diagnostic");
            int extra = trial.FreeSamePoint.Cost.TaskUpdates - trial.Score.Cost.TaskUpdates;
            start.Train(train, batches.AsSpan(trial.Score.Cost.TaskUpdates * 16), extra);
            CheckBits(trial.FreeSamePoint.Model.Weights, start.Weights, "Free diagnostic differs only by extra affordable updates");

            var observed = Experiment.Observe(trial, validation, test);
            Require(observed == Experiment.Observe(second[i], validation, test), "Repeat run produces identical outcomes, costs and scores.");
            string json = JsonSerializer.Serialize(ScoreReport.Create([observed]), ScoreJsonContext.Default.ScoreReport);
            Require(json == JsonSerializer.Serialize(ScoreReport.Create([Experiment.Observe(second[i], validation, test)]), ScoreJsonContext.Default.ScoreReport),
                "Repeat run produces identical JSON.");
        }
    }

    private static void CheckCost(Experiment.Arm arm, long selection)
    {
        var (parameters, handoff, updates, perStep, actual) = (arm.Passed, selection) switch
        {
            (true, 1152) => (44, 59136L, 280, 748L, 269728L),
            (true, 0) => (44, 59136L, 281, 748L, 269324L),
            (false, 1152) => (24, 59136L, 514, 408L, 270000L),
            (false, 0) => (24, 59136L, 516, 408L, 269664L),
            (null, 0) => (24, 0L, 661, 408L, 269688L),
            _ => throw new InvalidOperationException("Unexpected cost fixture.")
        };
        Require(arm.Cost == new TrainingCost(270000, parameters, updates, perStep, selection, handoff), "Expected per-arm cost breakdown.");
        Require(arm.Cost.ActualCost == actual && arm.Cost.Remainder == 270000 - actual, "Expected total and remainder.");
    }

    private static (Sample[] Train, Sample[] Calibration) TrainingData(int seed) =>
        (Experiment.Data(seed, 1, 96), Experiment.Data(seed, 31, 96));

    private static double Unary(ReadOnlySpan<double> p, double u) => Activate(p[0] * u + p[1], p[2]);
    private static double Binary(ReadOnlySpan<double> p, double u, double v) => Activate(p[0] * u + p[1] * v + p[2], p[3]);
    private static double Activate(double z, double a) => z + a * Math.Tanh(z);

    private static void CheckPorts(PortSignal signal, double u, double v, double g, string name)
    {
        Near(u, signal.U, 1e-14, $"{name} input 0");
        Near(v, signal.V, 1e-14, $"{name} input 1");
        Near(g, signal.G, 1e-14, $"{name} analytic post-activation adjoint");
    }

    private static void CheckBits(ReadOnlySpan<double> expected, ReadOnlySpan<double> actual, string name)
    {
        Require(expected.Length == actual.Length, $"{name}: weight lengths.");
        for (int i = 0; i < expected.Length; i++)
            Require(BitConverter.DoubleToInt64Bits(expected[i]) == BitConverter.DoubleToInt64Bits(actual[i]), $"{name}: weight {i}.");
    }

    private static void Near(double expected, double actual, double tolerance, string message) =>
        Require(Math.Abs(expected - actual) <= tolerance, $"{message}: expected {expected:G17}, actual {actual:G17}.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
