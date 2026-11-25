using System.Text.Json;

namespace MathGraph.ForwardSingleProposal;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedTopology();
        LegacyRidgeAndFailedFallback();
        RandomDomain();
        HeldOutDataDoesNotAffectDeployment();
        ReplayAndCheckPairs();
    }

    private static void OrderedTopology()
    {
        var graph = FivePointGraph.Create();
        Require(graph.Leaves.SequenceEqual(new Leaf[]
        {
            new("A", 1, 2), new("B", 1, 2), new("C", 2, 1), new("D", 2, 1), new("E", 2, 1)
        }), "Root arities.");
        Edge[] expected =
        [
            new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E", 0)), new(new("D", 0), new("E", 1))
        ];
        Require(graph.Edges.Take(6).SequenceEqual(expected), "Ordered root edges.");
        var expanded = graph.Expand("E");
        Require(expanded.Leaves.Count == 9 && expanded.Edges.Count == 15 && expanded.Leaves.All(leaf => leaf.Id != "E"),
            "Replace the old leaf with five children, not a bypass.");
        Require(expanded.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            expanded.Edges.Contains(new(new("D", 0), new("E/B", 0))) &&
            expanded.Edges.Contains(new(new("E/E", 0), new("T", 0))), "Forward ordered splice.");
        var reverse = FivePointGraph.Template("", false);
        Require(reverse.Edges.SequenceEqual(expected.Select(edge => new Edge(edge.To, edge.From))) &&
            reverse.Inputs.SequenceEqual(new Port[] { new("E", 0) }) &&
            reverse.Outputs.SequenceEqual(new Port[] { new("A", 0), new("B", 0) }), "Reverse ordered template.");
    }

    private static void LegacyRidgeAndFailedFallback()
    {
        // Archived ridge/11 scalars used only to check compatibility, not to set the protocol.
        const int seed = 11;
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var calibration = Experiment.Data(seed, Experiment.CalibrationDomain, Experiment.CalibrationSize);
        var checkpoint = Experiment.CreateCheckpoint(seed, train);
        var weights = checkpoint.Weights.ToArray();
        var local = Experiment.Batches(seed, Experiment.LocalDomain, Experiment.LocalUpdates);
        var task = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        var passed = Experiment.TryExpand(seed, "C", checkpoint, train, calibration, local, task);
        var failed = Experiment.TryExpand(seed, "D", checkpoint, train, calibration, local, task);
        Require(checkpoint.Weights.SequenceEqual(weights), "Attempts do not change the checkpoint weights.");
        Require(passed.Passed && passed.Deployment.Model.ParameterCount == 44, "Legacy C deploys the expansion.");
        Near(passed.PortRmse.Single(), 0.009297020183379376, "Legacy calibration");
        Require(!failed.Passed && failed.PortRmse.Single() > Experiment.PortThreshold, "Legacy D fails handoff.");
        Require(failed.Handoff == new HandoffCost(4_608, 128, 52_224, 2_304) && failed.Handoff.Total == 59_136,
            "A failed attempt pays trace, local training and calibration costs.");
        Require(failed.Deployment.Cost == new TrainingCost(270_000, 24, 516, 408, 210_528, 59_136) &&
            failed.Deployment.Cost.ActualCost == 269_664 && failed.Deployment.Cost.Remainder == 336,
            "Fallback counts only 516 root updates after charging the failed handoff.");
        var fallback = checkpoint.Fork();
        fallback.Train(train, task, Experiment.BatchSize, 516, Experiment.Rate);
        Require(fallback.Weights.SequenceEqual(failed.Deployment.Model.Weights), "Fallback restarts at the shared warm checkpoint.");
        var root = checkpoint.Fork();
        root.Train(train, task, Experiment.BatchSize, 661, Experiment.Rate);
        var validation = Experiment.Data(seed, Experiment.ValidationDomain, Experiment.ValidationSize);
        var test = Experiment.Data(seed, Experiment.TestDomain, Experiment.TestSize);
        Near(Experiment.Mse(checkpoint, validation), 0.048505056113659045, "Legacy checkpoint validation");
        Near(Experiment.Mse(root, test), 0.04366462285422869, "Legacy full-budget root test");
        Near(Experiment.Mse(passed.Deployment.Model, validation), 0.0468583864135762, "Legacy expansion validation");
        Near(Experiment.Mse(passed.Deployment.Model, test), 0.046569139642567745, "Legacy expansion test");
    }

    private static void RandomDomain()
    {
        var draws = Experiment.Seeds.Select(Experiment.DrawPoint).ToArray();
        string[] order = ["C", "D", "E"];
        Require(draws.SequenceEqual(Experiment.Seeds.Select(seed => order[new RandomStream(seed, 30).Index(3)])),
            "Each proposal is exactly the first domain-30 draw in C,D,E order.");
        Require(!draws.SequenceEqual(Experiment.Seeds.Select(seed => order[new RandomStream(seed, 6).Index(3)])),
            "The proposal does not consume the task stream.");
        Require(draws.Contains("E"), "The random proposal keeps collisions with fixed E.");
    }

    private static void HeldOutDataDoesNotAffectDeployment()
    {
        int seed = Experiment.Seeds.First(seed => Experiment.DrawPoint(seed) == "E");
        var trial = Experiment.TrainAndLock(seed);
        var validation = Experiment.Data(seed, Experiment.ValidationDomain, Experiment.ValidationSize);
        var test = Experiment.Data(seed, Experiment.TestDomain, Experiment.TestSize);
        var initial = Experiment.Observe(trial, validation, test);
        var perturbed = Experiment.Observe(trial, [new Sample(0, 0, 10)], [new Sample(0, 0, -10)]);
        Require(initial.FixedE.Outcome.TestMse != perturbed.FixedE.Outcome.TestMse &&
            initial.FixedE.Outcome.ValidationMse != perturbed.FixedE.Outcome.ValidationMse &&
            initial.FixedE.Outcome.Cost == perturbed.FixedE.Outcome.Cost && initial.FixedE.Passed == perturbed.FixedE.Passed,
            "Changing holdouts changes measurements, not deployment or costs.");
        Require(initial.FixedE.Outcome == Experiment.Observe(trial, validation, test).FixedE.Outcome,
            "Holdout observation cannot retrain the model.");
        Require(trial.FixedE.Deployment.Model.Weights.SequenceEqual(trial.Random.Deployment.Model.Weights) &&
            !ReferenceEquals(trial.FixedE.Deployment.Model, trial.Random.Deployment.Model), "Equal draws are independent equivalent runs.");
    }

    private static void ReplayAndCheckPairs()
    {
        var report = ProposalReport.Create(Experiment.Run());
        Require(report.Pairs.Select(pair => pair.Seed).SequenceEqual(Experiment.Seeds) &&
            report.Summary.FixedEVsRandom.Pairs == 16 && report.Summary.FixedEVsMatchedContinue.Pairs == 16,
            "Both primary comparisons retain every preregistered seed.");
        foreach (var pair in report.Pairs)
        {
            CheckMatching(pair.FixedE, pair.MatchedFixedE);
            CheckMatching(pair.Random, pair.MatchedRandom);
            Require(pair.FullBudgetContinue.Cost == new TrainingCost(270_000, 24, 661, 408, 269_688, 0),
                "Full budget does not pay handoff.");
            if (pair.SamePoint)
                Require(pair.FixedE.PortRmse.SequenceEqual(pair.Random.PortRmse) && pair.FixedE.Passed == pair.Random.Passed &&
                    pair.FixedE.Outcome == pair.Random.Outcome && pair.MatchedFixedE == pair.MatchedRandom,
                    "Same-point deployments and matched controls are exact ties.");
        }
        var replay = ProposalReport.Create(Experiment.Run());
        Require(JsonSerializer.Serialize(report, ProposalJsonContext.Default.ProposalReport) ==
            JsonSerializer.Serialize(replay, ProposalJsonContext.Default.ProposalReport), "Whole report is deterministic.");
    }

    private static void CheckMatching(AttemptResult attempt, Outcome matched)
    {
        var spent = attempt.Outcome.Cost;
        long expectedRemainder = attempt.Passed ? 44 : 384;
        Require(attempt.ProposalCost == 0 && spent.UpfrontCost == attempt.Handoff.Total &&
            spent.TaskUpdates == (attempt.Passed ? 281 : 516) && spent.Remainder >= 0 && spent.Remainder < spent.TaskUpdateCost,
            "Spend only complete task updates after handoff.");
        var cost = matched.Cost;
        Require(cost.Limit == spent.ActualCost && cost.Parameters == 24 && cost.UpfrontCost == 0 &&
            cost.TaskUpdates == spent.ActualCost / 408 && cost.Remainder == spent.ActualCost % 408 &&
            cost.Remainder == expectedRemainder, "Match each arm's actual spend with only whole root updates.");
    }

    private static void Near(double actual, double expected, string name) =>
        Require(Math.Abs(actual - expected) <= 1e-12, $"{name}: expected {expected:G17}, got {actual:G17}.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
