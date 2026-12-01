using System.Text.Json;

namespace MathGraph.ReverseHandoffBudget;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedPorts();
        FixedThreshold();
        ArchiveAnchors();
        PrefixAndFrozenWeights();
        BudgetArms();
        ReproducibilityAndAccounting();
        Console.WriteLine("Self-test passed: ordered ports, threshold, six archived anchors, batch prefixes, frozen weights, costs, coverage and reproducibility.");
    }

    private static void OrderedPorts()
    {
        var root = FivePointGraph.Create();
        var reverse = FivePointGraph.Template("", false);
        Require(reverse.Inputs.SequenceEqual(new Port[] { new("E", 0) }) &&
            reverse.Outputs.SequenceEqual(new Port[] { new("A", 0), new("B", 0) }), "Reverse boundary order.");
        foreach (string leaf in new[] { "A", "B" })
        {
            var expanded = root.Expand(leaf);
            Require(expanded.Leaves.Count == 9 && expanded.Edges.Count == 15 && expanded.Leaves.All(l => l.Id != leaf),
                "The parent must be replaced by five real children.");
            var originalEdges = root.Edges.Where(edge => edge.From.Vertex == leaf).OrderBy(edge => edge.From.Index).ToArray();
            Require(expanded.Edges.Contains(new(new(leaf + "/A", 0), originalEdges[0].To)) &&
                expanded.Edges.Contains(new(new(leaf + "/B", 0), originalEdges[1].To)), "Reverse splice order.");
        }

        var checkpoint = Network.Create(11);
        var original = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == "A");
        var local = checkpoint.Expand("A", 11).ExtractChildren(original);
        // Asymmetric fixture weights reveal even a swap between two internal ports.
        foreach (var child in reverse.Leaves)
        {
            var weights = local.ParametersAt("A/" + child.Id);
            weights.Clear();
            int p = 0;
            for (int o = 0; o < child.Outputs; o++)
            {
                for (int i = 0; i < child.Inputs; i++) weights[p++] = i == 0 ? 1 : 10;
                weights[p++] = child.Id[0] - 'A' + 1 + 100 * o;
                p++;
            }
        }
        Require(local.PredictPorts([1]).SequenceEqual(new double[] { 1110, 2211 }), "Ordered reverse predictions.");
        Require(Experiment.PortRmse(local, [new([1], [1112, 2207])]).SequenceEqual(new double[] { 2, 4 }), "Ordered RMSE.");
    }

    private static void FixedThreshold()
    {
        const double at = 0.10;
        double over = Math.BitIncrement(at);
        Require(Experiment.Classify(at, at) == Outcome.Pass, "Threshold must be inclusive on both ports.");
        Require(Experiment.Classify(over, at) == Outcome.OnlyPort0Fails, "Only port 0 fails.");
        Require(Experiment.Classify(at, over) == Outcome.OnlyPort1Fails, "Only port 1 fails.");
        Require(Experiment.Classify(over, over) == Outcome.BothFail, "Both ports fail.");
    }

    private static void ArchiveAnchors()
    {
        // LeafHandoff/results/handoff.json, seed 11, ordered portRmse after 128 local updates.
        Check("affine", [0.2711162194596469, 0.055469541713598004], [0.05153284004901527, 0.026531273063802447]);
        Check("interaction", [0.2720983970869, 0.051992781571027144], [0.06331142607747321, 0.0358028578621335]);
        Check("ridge", [0.23586109321900797, 0.012428433686675261], [0.22678589647620104, 0.21745265409262082]);

        static void Check(string task, double[] a, double[] b)
        {
            var rows = Experiment.Run(11, task);
            foreach (var (leaf, expected) in new[] { ("A", a), ("B", b) })
            {
                var row = rows.Single(row => row.Leaf == leaf && row.Updates == 128);
                Require(row.PortRmse.Zip(expected).All(port => Math.Abs(port.First - port.Second) < 1e-12),
                    $"Archived 128-step anchor: {task}, seed 11, leaf {leaf}.");
            }
        }
    }

    private static void PrefixAndFrozenWeights()
    {
        const int seed = 131;
        const string task = "ridge";
        var train = Experiment.Data(task, Experiment.TrainSize, new(seed, Experiment.TrainDomain));
        var calibration = Experiment.Data(task, Experiment.CalibrationSize, new(seed, Experiment.CalibrationDomain));
        Require(!train.Select(sample => (sample.X0, sample.X1)).Intersect(calibration.Select(sample => (sample.X0, sample.X1))).Any(),
            "Separate training and calibration inputs.");
        var root = Experiment.CreateCheckpoint(seed, train);
        var rootWeights = root.Weights.ToArray();
        var fullBatches = Experiment.Batches(seed, Experiment.LocalBatchDomain, 512);
        foreach (var leaf in root.Graph.Leaves.Where(leaf => leaf.Id is "A" or "B"))
        {
            var expanded = root.Expand(leaf.Id, seed);
            var expandedWeights = expanded.Weights.ToArray();
            var local = expanded.ExtractChildren(leaf);
            var trainTrace = root.Trace(leaf.Id, train);
            var calibrationTrace = root.Trace(leaf.Id, calibration);
            var rows = Experiment.Observe(task, seed, leaf.Id, root.ParameterCount, local, trainTrace, calibrationTrace, fullBatches);
            foreach (var row in rows)
            {
                var independent = expanded.ExtractChildren(leaf);
                var prefix = Experiment.Batches(seed, Experiment.LocalBatchDomain, row.Updates);
                Require(fullBatches.AsSpan(0, prefix.Length).SequenceEqual(prefix), "Budget arms must share the domain-7 prefix.");
                independent.TrainLocal(trainTrace, prefix, Experiment.BatchSize, row.Updates, Experiment.Rate);
                Require(Experiment.PortRmse(independent, calibrationTrace).SequenceEqual(row.PortRmse),
                    "An independent prefix run must exactly match the observed trajectory.");
                if (row.Updates == 512)
                    Require(local.Weights.SequenceEqual(independent.Weights), "Intermediate calibration must not affect final weights.");
            }
            Require(expanded.Weights.SequenceEqual(expandedWeights), "Local training must leave the expanded graph frozen.");
        }
        Require(root.Weights.SequenceEqual(rootWeights), "Local training must leave the original checkpoint frozen.");
    }

    private static void BudgetArms()
    {
        var root = Network.Create(11);
        foreach (var leaf in root.Graph.Leaves.Where(leaf => leaf.Id is "A" or "B"))
        {
            var expanded = root.Expand(leaf.Id, 11);
            var local = expanded.ExtractChildren(leaf);
            Require((root.ParameterCount, local.ParameterCount, expanded.ParameterCount) == (24, 26, 44), "Parameter counts.");
        }
        var costs = Experiment.Checkpoints.Select(updates => BudgetArm.Calculate(updates, 24, 26, 44)).ToArray();
        Require(costs.Select(arm => arm.HandoffCost).SequenceEqual(new long[] { 7104, 63680, 120256, 233408 }), "Independent arm costs.");
        Require(costs.Select(arm => arm.PotentialWholeGraphUpdates).SequenceEqual(new long[] { 351, 275, 200, 48 }), "Whole graph update capacity.");
        Require(costs.All(arm => !arm.ExceedsBudget) && BudgetArm.Calculate(600, 24, 26, 44).ExceedsBudget, "Budget ceiling.");
        Require(Experiment.DiagnosticCost(512, 4, 24, 26) == 240896, "Diagnostic must charge three extra calibration predictions per sample.");
    }

    private static void ReproducibilityAndAccounting()
    {
        var report = Report.Run();
        Require(JsonSerializer.Serialize(report) == JsonSerializer.Serialize(Report.Run()), "Complete report reproducibility.");
        Require(report.Observations.Length == 384 && report.Pairs.Length == 192 &&
            report.Observations.Select(row => (row.Task, row.Seed, row.Leaf, row.Updates)).Distinct().Count() == 384,
            "Three tasks, sixteen seeds, two leaves and four checkpoints.");
        Require(report.Observations.All(row => row.PortRmse.Length == 2 && row.PortRmse.All(double.IsFinite) &&
            row.Outcome == Experiment.Classify(row.PortRmse[0], row.PortRmse[1])), "Finite ordered calibration metrics and correct classification.");
        foreach (var group in report.Summaries)
        {
            foreach (var step in group.Checkpoints)
            {
                Require(step.Pass + step.OnlyPort0Fails + step.OnlyPort1Fails + step.BothFail == step.Leaves, "Outcomes partition observations.");
                Require(step.Pairs * 2 == step.Leaves, "Each pair has two leaf observations.");
            }
            var t = group.Transitions128To512;
            Require(t.PassToPass + t.PassToFail == group.Checkpoints.Single(step => step.Updates == 128).Pass &&
                t.PassToPass + t.FailToPass == group.Checkpoints.Single(step => step.Updates == 512).Pass &&
                t.PassToPass + t.PassToFail + t.FailToPass + t.FailToFail == group.Checkpoints[0].Leaves,
                "Transitions agree with both endpoint counts.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
