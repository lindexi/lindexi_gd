namespace MathGraph.FixedECalibration;

internal static class SelfTests
{
    internal static void Run()
    {
        ThresholdBoundary();
        ReportComparisonSelfTests.Run();
        OrderedTopology();
        var prepared = Experiment.Prepare(Experiment.Seeds[0]);
        CalibrationIsolation(prepared);
        SyntheticDecisionsAndCosts(prepared);
    }

    private static void ThresholdBoundary()
    {
        double threshold = Experiment.PortThreshold;
        Require(Experiment.Passes([Math.BitDecrement(threshold), threshold]), "The exact threshold is inclusive.");
        Require(!Experiment.Passes([0, Math.BitIncrement(threshold)]), "An output one ULP above the threshold fails.");
        Require(!Experiment.Passes([double.NaN]), "A non-finite RMSE cannot pass.");
    }

    private static void OrderedTopology()
    {
        Leaf[] leaves = [new("A", 1, 2), new("B", 1, 2), new("C", 2, 1), new("D", 2, 1), new("E", 2, 1)];
        Edge[] links =
        [
            new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E", 0)), new(new("D", 0), new("E", 1))
        ];
        var root = FivePointGraph.Create();
        Require(root.Leaves.SequenceEqual(leaves) && root.Edges.Take(6).SequenceEqual(links), "Historical root topology and port order.");
        var expanded = root.ExpandE();
        Require(expanded.Leaves.SequenceEqual(leaves.Take(4).Concat(leaves.Select(leaf => leaf with { Id = "E/" + leaf.Id }))),
            "The parent is replaced with five actual nodes.");
        Require(expanded.Edges.SequenceEqual(root.Edges.Select(edge => new Edge(
            edge.From.Vertex == "E" ? new("E/E", 0) : edge.From,
            edge.To.Vertex == "E" ? new(edge.To.Index == 0 ? "E/A" : "E/B", 0) : edge.To)).Concat(
            links.Select(edge => new Edge(edge.From with { Vertex = "E/" + edge.From.Vertex },
                edge.To with { Vertex = "E/" + edge.To.Vertex })))), "All edges are ordered and there is no bypass.");
    }

    private static void CalibrationIsolation(Experiment.Prepared prepared)
    {
        int seed = Experiment.Seeds[0];
        var initial = Network.Create(seed).Weights.ToArray();
        var warmed = prepared.Checkpoint.Weights.ToArray();
        var expanded = prepared.FittedExpansion.Weights.ToArray();
        var local = prepared.FittedLocal.Weights.ToArray();
        var batches = prepared.TaskBatches.ToArray();
        var calibration4Inputs = Experiment.Inputs(seed, 4, Experiment.CalibrationSize);
        var calibration31Inputs = Experiment.Inputs(seed, 31, Experiment.CalibrationSize);
        Require(!calibration4Inputs.SequenceEqual(calibration31Inputs), "The calibration input stream changes.");
        Require(Experiment.SameBits([initial[0]], [0.9 * calibration4Inputs[0].X0]),
            "Domain 4 retains the historical overlap with root initialization.");
        var view4 = Experiment.Calibrate(prepared, seed, 4);
        var view31 = Experiment.Calibrate(prepared, seed, 31);
        Require(!Experiment.SameBits(view4.PortRmse, view31.PortRmse), "The streams can yield distinct scores on the same fit.");
        var replay = Experiment.Prepare(seed);
        Require(Experiment.SameBits(view31.PortRmse, Experiment.Calibrate(replay, seed, 31).PortRmse) &&
            Experiment.SameBits(view4.PortRmse, Experiment.Calibrate(replay, seed, 4).PortRmse),
            "Reversing evaluation order does not change either score.");
        Require(Experiment.SameBits(initial, Network.Create(seed).Weights) &&
            Experiment.SameBits(warmed, prepared.Checkpoint.Weights) && Experiment.SameBits(warmed, replay.Checkpoint.Weights) &&
            Experiment.SameBits(expanded, prepared.FittedExpansion.Weights) && Experiment.SameBits(expanded, replay.FittedExpansion.Weights) &&
            Experiment.SameBits(local, prepared.FittedLocal.Weights) && Experiment.SameBits(local, replay.FittedLocal.Weights) &&
            batches.SequenceEqual(prepared.TaskBatches) && batches.SequenceEqual(replay.TaskBatches) &&
            prepared.Train.SequenceEqual(replay.Train), "Only the calibration view changes, not initialization, fitting, or task data and batches.");
    }

    private static void SyntheticDecisionsAndCosts(Experiment.Prepared prepared)
    {
        var handoff = Experiment.HandoffFor(prepared);
        Require(handoff == new HandoffCost(4_608, 128, 52_224, 2_304) && handoff.Total == 59_136, "Exactly one handoff is charged per view.");
        double[] input = [0.125, -0.25];
        double expected = prepared.FittedLocal.PredictPorts(input)[0];
        var near = Experiment.PortRmse(prepared.FittedLocal, [new(input, [expected + 0.05])]);
        var far = Experiment.PortRmse(prepared.FittedLocal, [new(input, [expected + 0.15])]);
        var pass4 = Experiment.Deploy(prepared, new(4, near), handoff);
        var fail31 = Experiment.Deploy(prepared, new(31, far), handoff);
        var fail4 = Experiment.Deploy(prepared, new(4, far), handoff);
        var pass31 = Experiment.Deploy(prepared, new(31, near), handoff);
        CheckCost(pass4.Deployment.Cost, 44, 281, 748, 59_136, 269_324, 676);
        CheckCost(fail31.Deployment.Cost, 24, 516, 408, 59_136, 269_664, 336);

        var expectedRoot = prepared.Checkpoint.Fork();
        expectedRoot.Train(prepared.Train, prepared.TaskBatches, Experiment.BatchSize, 516, Experiment.Rate);
        Require(Experiment.SameBits(expectedRoot.Weights, fail31.Deployment.Model.Weights),
            "Failure starts at the checkpoint and trains only the paid fallback prefix.");
        var expectedExpanded = prepared.FittedExpansion.Fork();
        expectedExpanded.Train(prepared.Train, prepared.TaskBatches, Experiment.BatchSize, 281, Experiment.Rate);
        Require(Experiment.SameBits(expectedExpanded.Weights, pass4.Deployment.Model.Weights),
            "Success trains the fitted expansion on the prescribed prefix.");

        var quadraticStart = prepared.Checkpoint.Fork(quadraticE: true);
        Require(quadraticStart.Weights[^1] == 0 &&
            Experiment.SameBits(prepared.Checkpoint.Weights, quadraticStart.Weights[..^1]), "Only the zero-initialized coefficient is added.");
        var validation = Experiment.Data(Experiment.Seeds[0], Experiment.ValidationDomain, Experiment.ValidationSize);
        var test = Experiment.Data(Experiment.Seeds[0], Experiment.TestDomain, Experiment.TestSize);
        var quadratic = Experiment.TrainTask(quadraticStart, prepared, upfront: 0);
        var continued = Experiment.TrainTask(prepared.Checkpoint.Fork(), prepared, upfront: 0);
        CheckCost(quadratic.Cost, 25, 635, 425, 0, 269_875, 125);
        CheckCost(continued.Cost, 24, 661, 408, 0, 269_688, 312);
        Require(quadratic.Model.Weights[^1] != 0, "The quadratic coefficient is trained.");

        var only4 = Observe(pass4, fail31);
        var only31 = Observe(fail4, pass31);
        var bothPass = Observe(pass4, pass31);
        var bothFail = Observe(fail4, fail31);
        Require(only4.DecisionGroup == "4-only" && only31.DecisionGroup == "31-only" &&
            only4.SameDecisionBitwiseEqual is null && only31.SameDecisionBitwiseEqual is null, "Each synthetic flip is correctly reported.");
        Require(bothPass.DecisionGroup == "both-pass" && bothFail.DecisionGroup == "both-fail" &&
            bothPass.SameDecisionBitwiseEqual == true && bothFail.SameDecisionBitwiseEqual == true,
            "Independent same-decision training has bitwise identical predictions and MSEs for both branches.");
        var summary = CalibrationReport.Create([only4, only31, bothPass, bothFail]).Summary;
        Require(summary.Gates == new GateCounts(1, 1, 1, 1) && summary.SameDecisionBitwiseEqualCount == 2,
            "The report counts all four decision groups.");

        SeedResult Observe(Experiment.LockedView left, Experiment.LockedView right) => Experiment.Observe(
            new(Experiment.Seeds[0], handoff, left, right, quadratic, continued), validation, test);
    }

    private static void CheckCost(TrainingCost cost, int parameters, int updates, long updateCost, long upfront, long actual, long remainder) =>
        Require(cost == new TrainingCost(270_000, parameters, updates, updateCost, updates * updateCost, upfront) &&
            cost.ActualCost == actual && cost.Remainder == remainder, "Budget and update count must match the protocol.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
