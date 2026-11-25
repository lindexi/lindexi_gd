using System.Text.Json;

namespace MathGraph.RidgeBlindAction;

internal static class SelfTests
{
    internal static void Run()
    {
        Rule();
        ProbeAndQuadratic();
        Topology();
        PaidBranches();
        Reproducibility();
    }

    private static void Rule()
    {
        var fit = Samples((1, 3), (2, 6));
        Check(BlindRule.Decide(fit, Samples((1, 3), (2, 7))) ==
            new ProbeResult(3, 58.0 / 32, 1.0 / 32, BlindAction.Quadratic), "Closed-form fit on a separate set");
        Check(BlindRule.Decide(Samples((1, -3)), Samples((2, -6))) ==
            new ProbeResult(-3, 36.0 / 32, 0, BlindAction.Quadratic), "Negative correlation is allowed");
        Check(BlindRule.Decide(Samples((0, 10)), Samples((1, 3))) ==
            new ProbeResult(0, 9.0 / 32, 9.0 / 32, BlindAction.Expand), "Zero denominator defaults to expand");
        Check(BlindRule.Decide(Samples((1e-13, 1)), Samples((1, 3))).B == 0, "Near-zero denominator");
        Check(BlindRule.Decide(fit, Samples()).Selection == BlindAction.Expand, "Zero baseline defaults to expand");
        Check(BlindRule.Decide(Samples((1, 1)), Samples((1e-13, 1e-13))).Selection == BlindAction.Expand,
            "Baseline floor is required even for a perfect fit");

        var unitFit = Samples((1, 1));
        var atThreshold = BlindRule.Decide(unitFit, Samples((1, 4), (-1, 2), (-1, 0)));
        Check(atThreshold.FittedMse == 0.95 * atThreshold.BaselineMse && atThreshold.Selection == BlindAction.Expand,
            "Exactly 5 percent improvement is not sufficient");
        Check(BlindRule.Decide(unitFit, Samples((1, 4), (-1, 2), (-0.99, 0))).Selection == BlindAction.Quadratic,
            "Strictly more than 5 percent improvement");
        Check(BlindRule.Decide(unitFit, Samples((1, 4), (-1, 2), (-1.01, 0))).Selection == BlindAction.Expand,
            "Less than 5 percent improvement");
    }

    private static void ProbeAndQuadratic()
    {
        const int seed = 827;
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var decision = Experiment.Data(seed, Experiment.DecisionDomain, BlindRule.SampleCount);
        var root = Experiment.CreateCheckpoint(seed, train, 64);
        var before = root.Weights.ToArray();
        var sample = train[0];
        var probe = Experiment.Probe(root, train, decision);
        Check(root.Weights.SequenceEqual(before), "Probe does not change checkpoint weights");
        var alteredTrain = train.ToArray();
        alteredTrain[BlindRule.SampleCount] = new(3, 4, 5);
        Check(probe == Experiment.Probe(root, alteredTrain, decision), "Fit ignores training samples after the first 32");
        Check(probe == BlindRule.Decide(Raw(train[..BlindRule.SampleCount]), Raw(decision)),
            "Discriminator receives only the local product and residual in order");
        var row = root.ProbeAtE(sample);
        Check(row.Q != sample.X0 * sample.X1, "Probe does not use original-coordinate product");

        var quadratic = root.Fork(quadraticE: true);
        Check(root.ParameterCount == 24 && quadratic.ParameterCount == 25 && quadratic.Weights[^1] == 0 &&
            quadratic.Weights[..24].SequenceEqual(before), "Quadratic changes only the parameter count at deployment");
        Check(quadratic.Predict(sample) == root.Predict(sample), "Zero coefficient preserves the starting prediction");
        Check(quadratic.PredictionGradient(sample)[^1] == row.Q, "Coefficient gradient at zero is the local product");
        quadratic.Weights[^1] = -0.4;
        Check(quadratic.Predict(sample) == root.Predict(sample) - 0.4 * row.Q, "Only E output adds c*u*v");
        var gradient = quadratic.PredictionGradient(sample);
        const double delta = 1e-6;
        for (int i = 0; i < gradient.Length; i++)
        {
            double saved = quadratic.Weights[i];
            quadratic.Weights[i] = saved + delta;
            double plus = quadratic.Predict(sample);
            quadratic.Weights[i] = saved - delta;
            double minus = quadratic.Predict(sample);
            quadratic.Weights[i] = saved;
            Check(Math.Abs(gradient[i] - (plus - minus) / (2 * delta)) < 1e-8, $"Quadratic gradient at index {i}");
        }

        ProbeSample[] Raw(Sample[] data) => root.TraceE(data).Zip(data, (trace, s) =>
            new ProbeSample(trace.Inputs[0] * trace.Inputs[1], s.Y - trace.Outputs[0])).ToArray();
    }

    private static void Topology()
    {
        var root = Network.Create(827);
        var expanded = root.ExpandE(827);
        Check(root.Graph.Leaves.Single(l => l.Id == "E") == new Leaf("E", 2, 1), "Original E arity");
        Check(expanded.Graph.Leaves.Count == 9 && expanded.Graph.Leaves.All(l => l.Id != "E") &&
            expanded.Graph.Edges.All(edge => edge.From.Vertex != "E" && edge.To.Vertex != "E"), "E is deleted");
        Check(expanded.Graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            expanded.Graph.Edges.Contains(new(new("D", 0), new("E/B", 0))) &&
            expanded.Graph.Edges.Contains(new(new("E/E", 0), new("T", 0))), "Ordered replacement boundary");
        Check(expanded.ParameterCount == 44 && expanded.ExtractChildren().ParameterCount == 24 &&
            expanded.Weights[..20].SequenceEqual(root.Weights[..20]), "Only the replacement has fresh weights");
    }

    private static void PaidBranches()
    {
        const int seed = 827;
        var train = new Sample[Experiment.TrainSize];
        var calibration = Enumerable.Repeat(new Sample(1, 0, 0), Experiment.CalibrationSize).ToArray();
        var batches = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        var root = Network.Create(seed);
        root.Weights.Clear();

        var quadratic = Experiment.DeployPaid(BlindAction.Quadratic, seed, root, train, calibration, batches);
        var success = Experiment.DeployPaid(BlindAction.Expand, seed, root, train, calibration, batches);
        Check(quadratic is { Deployment: "quadratic", Handoff: null } && quadratic.Model.Weights[^1] == 0,
            "Paid quadratic skips handoff and starts from zero");
        Check(success is { Deployment: "expandedE", Handoff.Passed: true }, "Paid expansion deploys a passing child graph");
        Check(quadratic.Cost == new ArmCost(270000, 1792, 0, 25, 631, 425), "Paid quadratic budget");
        Check(success.Cost == new ArmCost(270000, 1792, 59136, 44, 279, 748), "Paid successful expansion budget");

        // Activate A -> C -> E only on the disjoint calibration inputs to force rejection.
        root.Weights[0] = 1;
        root.Weights[12] = 1;
        root.Weights[20] = 10;
        var failure = Experiment.DeployPaid(BlindAction.Expand, seed, root, train, calibration, batches);
        Check(failure is { Deployment: "root", Handoff.Passed: false }, "Paid expansion falls back on failed calibration");
        Check(failure.Cost == new ArmCost(270000, 1792, 59136, 24, 512, 408), "Paid fallback budget");
        Check(failure.Handoff?.Cost == new HandoffCost(4608, 128, 52224, 2304), "Full handoff charges remain on failure");
        Check(failure.Model.Weights.SequenceEqual(root.Weights), "Fallback restarts from the unchanged root on zero-gradient training data");
    }

    private static void Reproducibility()
    {
        const int seed = 827;
        int[] domains = [1, 2, 3, 4, 5, 6, 7, 24, 31, 32];
        Check(domains.Select(d => new RandomStream(seed, d).Uniform()).Distinct().Count() == domains.Length,
            "Random domains start on different streams");
        double[][] sampleInputs = new[] { 1, 2, 3, 31, 32 }.SelectMany(d => Experiment.Data(seed, d, 32))
            .Select(s => new[] { s.X0, s.X1 }).ToArray();
        Check(sampleInputs.Select(x => (x[0], x[1])).Distinct().Count() == sampleInputs.Length, "Sample domains do not overlap");
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var early = Experiment.CreateCheckpoint(seed, train, 64);
        var prefix = Experiment.Batches(seed, Experiment.WarmupDomain, 256);
        Check(prefix.AsSpan(0, 64 * Experiment.BatchSize).SequenceEqual(Experiment.Batches(seed, Experiment.WarmupDomain, 64)),
            "Warmup uses the same prefix");
        var late = Experiment.CreateCheckpoint(seed, train, 256);
        early.Train(train, prefix.AsSpan(64 * Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate);
        Check(late.Weights.SequenceEqual(early.Weights), "Late root is an independent reproduction of the unexpanded trajectory");

        var locked = Experiment.TrainAndLock(seed, 64);
        var root = Experiment.CreateCheckpoint(seed, train, 64);
        var taskPrefix = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        Check(locked.Continue.Cost == new ArmCost(270000, 0, 0, 24, 661, 408), "Continue budget");
        Check(locked.FixedQuadratic.Cost == new ArmCost(270000, 0, 0, 25, 635, 425), "Fixed quadratic budget");
        foreach (var arm in new[] { locked.PaidRule, locked.FixedQuadratic, locked.FixedExpand, locked.Continue })
            Check(arm.Cost.Remainder >= 0 && arm.Cost.Remainder < arm.Cost.UnitCost, "Maximal whole updates within budget");
        var manualQuadratic = root.Fork(quadraticE: true);
        manualQuadratic.Train(train, taskPrefix.AsSpan(0, 635 * Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate);
        Check(manualQuadratic.Weights.SequenceEqual(locked.FixedQuadratic.Model.Weights), "Fixed quadratic takes the shared batch prefix");
        if (locked.Probe.Selection == BlindAction.Quadratic)
        {
            var paidQuadratic = root.Fork(quadraticE: true);
            paidQuadratic.Train(train, taskPrefix.AsSpan(0, 631 * Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate);
            Check(paidQuadratic.Weights.SequenceEqual(locked.PaidRule.Model.Weights), "Paid quadratic ignores diagnostic b and takes the shared prefix");
        }
        else
        {
            var calibration = Experiment.Data(seed, Experiment.CalibrationDomain, Experiment.CalibrationSize);
            var paidExpand = Experiment.DeployPaid(BlindAction.Expand, seed, root, train, calibration, taskPrefix);
            Check(paidExpand.Model.Weights.SequenceEqual(locked.PaidRule.Model.Weights), "Paid expansion starts from the checkpoint and uses the shared prefix");
        }
        var first = JsonSerializer.Serialize(Experiment.Run(), ActionJsonContext.Default.ActionReport);
        var second = JsonSerializer.Serialize(Experiment.Run(), ActionJsonContext.Default.ActionReport);
        Check(first == second, "Full exported report is reproducible");
    }

    private static ProbeSample[] Samples(params (double Q, double R)[] pairs)
    {
        var samples = new ProbeSample[BlindRule.SampleCount];
        for (int i = 0; i < pairs.Length; i++) samples[i] = new(pairs[i].Q, pairs[i].R);
        return samples;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
