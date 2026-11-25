using System.Text.Json;

namespace MathGraph.FixedEActions;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedTopologyAndRandomReplacement();
        QuadraticPredictionAndGradient();
        LegacyCheckpointAndRoot();
        LegacySuccessfulExpansion();
        LegacyPaidFallback();
        IndependentArmsAndHoldouts();
        PairedSummaryAndSchema();
    }

    private static void OrderedTopologyAndRandomReplacement()
    {
        var root = Network.Create(11);
        Leaf[] leaves = [new("A", 1, 2), new("B", 1, 2), new("C", 2, 1), new("D", 2, 1), new("E", 2, 1)];
        Edge[] edges =
        [
            new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E", 0)), new(new("D", 0), new("E", 1))
        ];
        Require(root.Graph.Leaves.SequenceEqual(leaves) && root.Graph.Edges.Take(6).SequenceEqual(edges), "Ordered root topology.");
        var expanded = root.Expand("E", 11);
        var graph = expanded.Graph;
        Require(graph.Leaves.SequenceEqual(leaves.Take(4).Concat(leaves.Select(leaf => leaf with { Id = "E/" + leaf.Id }))) &&
            graph.Edges.Count == 15 && graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            graph.Edges.Contains(new(new("D", 0), new("E/B", 0))) && graph.Edges.Contains(new(new("E/E", 0), new("T", 0))) &&
            graph.Edges.Skip(9).SequenceEqual(edges.Select(edge => new Edge(
                edge.From with { Vertex = "E/" + edge.From.Vertex }, edge.To with { Vertex = "E/" + edge.To.Vertex }))),
            "Five children replace E with ordered ports and no bypass.");
        Require(expanded.ParameterCount == 44 && expanded.Weights[..20].SequenceEqual(root.Weights[..20]), "Non-E parameters are preserved.");
        root.Weights[20..].Fill(10);
        Require(expanded.Weights.SequenceEqual(root.Expand("E", 11).Weights) &&
            !expanded.Weights[20..].SequenceEqual(root.Expand("E", 12).Weights[20..]), "Children depend on the expansion stream, not parent parameters.");
    }

    private static void QuadraticPredictionAndGradient()
    {
        var root = Network.Create(11);
        var model = root.Fork(quadraticE: true);
        var sample = new Sample(0.55, -0.32, 0);
        var trace = root.Trace("E", [sample]).Single();
        double feature = trace.Inputs[0] * trace.Inputs[1];
        double baseline = root.Predict(sample);
        Require(ReferenceEquals(root.Graph, model.Graph) && model.ParameterCount == 25 && model.Weights[^1] == 0 &&
            model.Weights[..24].SequenceEqual(root.Weights) && model.Predict(sample) == baseline, "Quadratic E starts exactly equivalent.");
        var zeroGradient = model.PredictionGradient(sample);
        Require(zeroGradient[..24].SequenceEqual(root.PredictionGradient(sample)) && zeroGradient[^1] == feature,
            "The new coefficient uses E's local ordered inputs; the original gradients are unchanged at zero.");
        model.Weights[^1] = 0.75;
        Near(model.Predict(sample), baseline + 0.75 * feature, "Nonzero quadratic prediction");
        double[] gradient = model.PredictionGradient(sample);
        const double epsilon = 1e-6;
        for (int p = 0; p < gradient.Length; p++)
        {
            double original = model.Weights[p];
            model.Weights[p] = original + epsilon;
            double plus = model.Predict(sample);
            model.Weights[p] = original - epsilon;
            double minus = model.Predict(sample);
            model.Weights[p] = original;
            Near(gradient[p], (plus - minus) / (2 * epsilon), $"E and upstream derivative at weight {p}", 1e-8);
        }
    }

    private static void LegacyCheckpointAndRoot()
    {
        const int seed = 11;
        var (train, _, batches, checkpoint) = Setup(seed);
        var validation = Experiment.Data(seed, Experiment.ValidationDomain, Experiment.ValidationSize);
        var test = Experiment.Data(seed, Experiment.TestDomain, Experiment.TestSize);
        Near(Experiment.Mse(checkpoint, validation), 0.048505056113659045, "Legacy checkpoint validation");
        var root = Experiment.TrainTask(checkpoint.Fork(), train, batches, 0);
        Near(Experiment.Mse(root.Model, test), 0.04366462285422869, "Legacy full-budget root test");
    }

    private static void LegacySuccessfulExpansion()
    {
        const int seed = 227;
        var (train, calibration, batches, checkpoint) = Setup(seed);
        var expand = Experiment.TryExpand(seed, checkpoint, train, calibration, batches);
        Require(expand.Passed, "Legacy E/227 passes calibration.");
        Near(expand.PortRmse.Single(), 0.03311369503851652, "Legacy E/227 calibration");
        Near(Experiment.Mse(expand.Deployment.Model, Experiment.Data(seed, Experiment.ValidationDomain, Experiment.ValidationSize)),
            0.02880049993399531, "Legacy E/227 expansion validation");
        Near(Experiment.Mse(expand.Deployment.Model, Experiment.Data(seed, Experiment.TestDomain, Experiment.TestSize)),
            0.032079273593834695, "Legacy E/227 expansion test");
        Require(expand.Handoff == new HandoffCost(4_608, 128, 52_224, 2_304), "Successful handoff cost breakdown.");
        CheckCost(expand.Deployment.Cost, 44, 281, 59_136, 269_324, 676);
    }

    private static void LegacyPaidFallback()
    {
        const int seed = 233;
        var (train, calibration, batches, checkpoint) = Setup(seed);
        var initial = checkpoint.Weights.ToArray();
        var expand = Experiment.TryExpand(seed, checkpoint, train, calibration, batches);
        Require(!expand.Passed, "Legacy E/233 fails calibration.");
        Near(expand.PortRmse.Single(), 0.12393084021398586, "Legacy E/233 calibration");
        Require(expand.Handoff == new HandoffCost(4_608, 128, 52_224, 2_304), "Failure still incurs all handoff charges.");
        CheckCost(expand.Deployment.Cost, 24, 516, 59_136, 269_664, 336);
        var expected = checkpoint.Fork();
        expected.Train(train, batches, 16, 516, 0.035);
        Require(checkpoint.Weights.SequenceEqual(initial) && expand.Deployment.Model.Weights.SequenceEqual(expected.Weights),
            "Paid fallback starts from the unchanged checkpoint and consumes the 516-step shared prefix.");
        Near(Experiment.Mse(expand.Deployment.Model, Experiment.Data(seed, Experiment.TestDomain, Experiment.TestSize)),
            0.036048817940805424, "Legacy E/233 fallback test");
    }

    private static void IndependentArmsAndHoldouts()
    {
        const int seed = 227;
        var (train, calibration, batches, checkpoint) = Setup(seed);
        var initial = checkpoint.Weights.ToArray();
        var continueCopy = checkpoint.Fork();
        var quadraticCopy = checkpoint.Fork(quadraticE: true);
        var expand = Experiment.TryExpand(seed, checkpoint, train, calibration, batches);
        var expansionWeights = expand.Deployment.Model.Weights.ToArray();
        var continued = Experiment.TrainTask(continueCopy, train, batches, 0);
        Require(quadraticCopy.Weights[..24].SequenceEqual(initial) && quadraticCopy.Weights[^1] == 0,
            "Continuing the root does not update the quadratic copy.");
        var continueWeights = continued.Model.Weights.ToArray();
        var quadratic = Experiment.TrainTask(quadraticCopy, train, batches, 0);
        Require(quadratic.Model.Weights[^1] != 0 && checkpoint.Weights.SequenceEqual(initial) &&
            expand.Deployment.Model.Weights.SequenceEqual(expansionWeights) && continued.Model.Weights.SequenceEqual(continueWeights),
            "Training the quadratic model leaves checkpoint, continue and expanded weights unchanged.");
        CheckCost(continued.Cost, 24, 661, 0, 269_688, 312);
        CheckCost(quadratic.Cost, 25, 635, 0, 269_875, 125);
        Require(batches.AsSpan(0, 635 * 16).SequenceEqual(Experiment.Batches(seed, 6, 635)), "Task batches share a prefix.");

        var trial = Experiment.TrainAndLock(seed);
        Require(trial.Continue.Model.Weights.SequenceEqual(continueWeights) && trial.Quadratic.Model.Weights.SequenceEqual(quadratic.Model.Weights) &&
            trial.Expand.Deployment.Model.Weights.SequenceEqual(expansionWeights), "The production branch execution order does not affect the replay.");
        var validation = Experiment.Data(seed, Experiment.ValidationDomain, Experiment.ValidationSize);
        var test = Experiment.Data(seed, Experiment.TestDomain, Experiment.TestSize);
        var observed = Experiment.Observe(trial, validation, test);
        var other = Experiment.Observe(trial, [new(0, 0, 10)], [new(0, 0, -10)]);
        Require(observed == Experiment.Observe(trial, validation, test) && observed.Passed == other.Passed &&
            observed.Expand.Cost == other.Expand.Cost && observed.Expand.TestMse != other.Expand.TestMse &&
            observed.Expand.ValidationMse != other.Expand.ValidationMse, "Holdouts only change observations.");
    }

    private static void PairedSummaryAndSchema()
    {
        var report = ActionsReport.Create([Row(1, 4, 3, 2, true), Row(2, 1, 1, 1, false),
            Row(3, 5, 2, 3, true), Row(4, 2, 3, 6, false)]);
        Require(report.Summary.ExpandVsQuadratic == new Comparison(4, 0.75, 0.5, 1, 1, 2), "Primary paired differences use all seeds.");
        Require(report.Summary.ExpandVsContinue == new Comparison(4, 0, -1, 2, 1, 1), "Expansion versus continue is seed-paired.");
        Require(report.Summary.QuadraticVsContinue == new Comparison(4, -0.75, -0.5, 2, 1, 1), "Quadratic versus continue is seed-paired.");
        Require(report.Summary.MeanTestMse == new ArmMeans(3, 2.25, 3) && report.Summary.Handoff == new HandoffSummary(4, 2, 2),
            "Means and handoff counts retain fallback rows.");
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(report, ActionsJsonContext.Default.ActionsReport));
        var root = json.RootElement;
        var row = root.GetProperty("seeds")[1];
        Require(root.GetProperty("configuration").GetProperty("calibrationDomain").GetInt32() == 4 &&
            root.GetProperty("summary").GetProperty("expandVsQuadratic").GetProperty("pairs").GetInt32() == 4 &&
            row.GetProperty("seed").GetInt32() == 2 && row.GetProperty("calibrationRmse")[0].GetDouble() == 0.2 &&
            !row.GetProperty("passed").GetBoolean() && row.GetProperty("expandMinusQuadratic").GetDouble() == 0 &&
            row.GetProperty("expand").GetProperty("cost").GetProperty("upfrontCost").GetInt32() == 59_136, "Camel-case export schema includes failed rows.");

        static SeedResult Row(int seed, double continued, double quadratic, double expanded, bool passed) =>
            new(seed, [passed ? 0.05 : 0.2], passed, passed ? "expanded" : "rootFallback", new(4_608, 128, 52_224, 2_304),
                new(new(270_000, 24, 661, 408, 269_688, 0), continued, continued),
                new(new(270_000, 25, 635, 425, 269_875, 0), quadratic, quadratic),
                new(passed ? new(270_000, 44, 281, 748, 210_188, 59_136) : new(270_000, 24, 516, 408, 210_528, 59_136), expanded, expanded));
    }

    private static (Sample[] Train, Sample[] Calibration, int[] Batches, Network Checkpoint) Setup(int seed)
    {
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        return (train, Experiment.Data(seed, Experiment.CalibrationDomain, Experiment.CalibrationSize),
            Experiment.Batches(seed, Experiment.TaskDomain, 661), Experiment.CreateCheckpoint(seed, train));
    }

    private static void CheckCost(TrainingCost actual, int parameters, int updates, long upfront, long spent, long remainder)
    {
        long updateCost = 17L * parameters;
        Require(actual == new TrainingCost(270_000, parameters, updates, updateCost, updates * updateCost, upfront) &&
            actual.ActualCost == spent && actual.Remainder == remainder && remainder >= 0 && remainder < updateCost, "Budget and whole-update remainder.");
    }

    private static void Near(double actual, double expected, string message, double tolerance = 1e-9) =>
        Require(Math.Abs(actual - expected) <= tolerance, FormattableString.Invariant($"{message}: expected {expected:R}, got {actual:R}."));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
