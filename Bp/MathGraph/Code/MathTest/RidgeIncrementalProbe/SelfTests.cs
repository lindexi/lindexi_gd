namespace MathGraph.RidgeIncrementalProbe;

internal static class SelfTests
{
    internal static void Run()
    {
        SignalRules();
        MaskAndClip();
        PairedTrainingAndFreshDeployment();
        UpstreamOnlyImprovementIsNotAnIncrement();
        HandoffAndBudget();
        PriorRidgeAnchors();
        RanksAndReport();
    }

    private static void SignalRules()
    {
        var scores = new Signals(4, 2, 3);
        Check(scores is { S: 0.25, A: 0.5, I: -0.25 } && Near(scores.S.Value, scores.A.Value + scores.I.Value), "Signed additive scores with common B");
        Check(new Signals(4, 2, 2) is { I: 0, TotalSelection: Choice.Quadratic, IncrementalSelection: Choice.Expand }, "Zero increment with positive total");
        Check(new Signals(4, 5, 6) is { S: -0.5, A: -0.25, I: -0.25 }, "Worse endpoints are not clamped");
        Check(new Signals(Signals.Epsilon, 0, 0) is
            { S: null, A: null, I: null, TotalSelection: Choice.Expand, IncrementalSelection: Choice.Expand }, "Baseline floor");
        Check(new Signals(20, 0, 19).TotalSelection == Choice.Expand &&
            new Signals(20, 0, Math.BitDecrement(19)).TotalSelection == Choice.Quadratic, "Strict total boundary");
        Check(new Signals(20, 2, 1).IncrementalSelection == Choice.Expand &&
            new Signals(20, Math.BitIncrement(2), 1).IncrementalSelection == Choice.Quadratic &&
            new Signals(20, Math.BitDecrement(2), 1).IncrementalSelection == Choice.Expand, "Strict increment boundary on B");
    }

    private static void MaskAndClip()
    {
        var root = Network.Create(941);
        var upstream = root.Fork(quadraticE: true);
        var joint = root.Fork(quadraticE: true);
        upstream.Weights[22] = joint.Weights[22] = -0.0;
        var initial = joint.Weights.ToArray();
        Check(initial.Length == 25 && BitsEqual(initial, upstream.Weights) && BitConverter.DoubleToInt64Bits(initial[^1]) == 0,
            "Both copies have the same 25 parameters and positive-zero c");

        Sample[] data = [new(0.6, -0.3, 1e5), new(-0.8, 0.4, 2e5)];
        int[] batch = [0, 1, 1, 0];
        var full = new double[25];
        joint.TaskGradient(data, batch, full);
        Check(full.All(g => Math.Abs(g) > 1e-4), "Full gradient includes E and c before masking");
        joint.Weights[^1] = 0.4;
        var feedback = new double[25];
        joint.TaskGradient(data, batch, feedback);
        Check(!BitsEqual(full.AsSpan(0, 20), feedback.AsSpan(0, 20)), "Nonzero c feeds back into upstream gradients");
        joint.Weights[^1] = 0;
        Verify(upstream, TrainMask.UpstreamOnly, 25);
        Verify(joint, TrainMask.UpstreamAndC, 24);

        void Verify(Network copy, TrainMask mask, int frozenEnd)
        {
            var gradient = full.ToArray();
            gradient.AsSpan(20, frozenEnd - 20).Clear();
            double norm = Math.Sqrt(gradient.Sum(g => g * g));
            Check(norm > Experiment.Clip, "Mask test exercises active clipping");
            var expected = initial.ToArray();
            double step = Experiment.Rate / (norm / Experiment.Clip);
            for (int i = 0; i < expected.Length; i++)
                if (i < 20 || i >= frozenEnd) expected[i] -= step * gradient[i];
            copy.Train(data, batch, batch.Length, Experiment.Rate, mask);
            Check(BitsEqual(expected, copy.Weights), $"Masked gradient clipped after masking: {mask}");
        }
    }

    private static void PairedTrainingAndFreshDeployment()
    {
        const int seed = 1049;
        var root = Network.Create(seed);
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var decision = Experiment.Data(seed, Experiment.DecisionDomain, Probe.SampleCount);
        var calibration = Experiment.Data(seed, Experiment.CalibrationDomain, Experiment.CalibrationSize);
        var warmup = Experiment.Batches(seed, Experiment.WarmupDomain, 256);
        root.Train(train, warmup.AsSpan(0, 64 * Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate);
        var initial = root.Weights.ToArray();
        var batches = Experiment.Batches(seed, Probe.BatchDomain, Probe.ShortUpdates);
        var scores = Probe.Measure(root, train, decision, batches);
        var upstream = root.Fork(quadraticE: true);
        var joint = root.Fork(quadraticE: true);
        Check(BitsEqual(upstream.Weights[..24], initial) && BitsEqual(upstream.Weights, joint.Weights), "Probe copies start from the checkpoint");
        for (int step = 0; step < Probe.ShortUpdates; step++)
        {
            var batch = batches.AsSpan(step * Experiment.BatchSize, Experiment.BatchSize);
            upstream.Train(train, batch, Experiment.BatchSize, Experiment.Rate, TrainMask.UpstreamOnly);
            joint.Train(train, batch, Experiment.BatchSize, Experiment.Rate, TrainMask.UpstreamAndC);
            Check(BitConverter.DoubleToInt64Bits(upstream.Weights[^1]) == 0 &&
                BitsEqual(upstream.Weights[20..24], initial.AsSpan(20)) && BitsEqual(joint.Weights[20..24], initial.AsSpan(20)),
                "c stays zero in up-only and original E stays frozen at every step");
        }
        Check(scores == new Signals(Experiment.Mse(root, decision), Experiment.Mse(upstream, decision), Experiment.Mse(joint, decision)),
            "Both endpoints use the same domain-33 batches and same decision samples");
        Check(joint.Weights[^1] != 0 && !BitsEqual(upstream.Weights[..20], initial.AsSpan(0, 20)), "Both masks permit their intended updates");
        Check(BitsEqual(root.Weights, initial), "Probes do not update the checkpoint");
        var taskBatches = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        var deployment = Experiment.Deploy(Choice.Quadratic, seed, root, train, calibration, taskBatches, Probe.PairedCost);
        var expected = root.Fork(quadraticE: true);
        Check(BitConverter.DoubleToInt64Bits(expected.Weights[^1]) == 0, "Fresh deployment starts at zero c");
        var taskPrefix = taskBatches.AsSpan(0, deployment.Cost.TaskUpdates * Experiment.BatchSize);
        expected.Train(train, taskPrefix, Experiment.BatchSize, Experiment.Rate);
        joint.Train(train, taskPrefix, Experiment.BatchSize, Experiment.Rate);
        Check(BitsEqual(deployment.Model.Weights, expected.Weights) && !BitsEqual(deployment.Model.Weights, joint.Weights) &&
            BitsEqual(root.Weights, initial), "Deployment uses original weights, not either probe endpoint");
    }

    private static void UpstreamOnlyImprovementIsNotAnIncrement()
    {
        var root = Network.Create(1049);
        root.Weights.Clear();
        root.Weights[20] = 1;
        // D stays at zero, so only the upstream C bias can improve the initially zero prediction.
        var data = Enumerable.Repeat(new Sample(0, 0, 1), Experiment.TrainSize).ToArray();
        var scores = Probe.Measure(root, data, data[..Probe.SampleCount], Experiment.Batches(1049, Probe.BatchDomain, Probe.ShortUpdates));
        Check(scores.U < scores.B && scores.J == scores.U && scores.I == 0 && scores.S == scores.A &&
            scores.TotalSelection == Choice.Quadratic && scores.IncrementalSelection == Choice.Expand, "Upstream learning without a c effect is removed from I");
    }

    private static void HandoffAndBudget()
    {
        const int seed = 827;
        var train = new Sample[Experiment.TrainSize];
        var calibration = Enumerable.Repeat(new Sample(1, 0, 0), Experiment.CalibrationSize).ToArray();
        var batches = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        var root = Network.Create(seed);
        var expanded = root.ExpandE(seed);
        Check(expanded.Graph.Leaves.Count == 9 && expanded.Graph.Leaves.All(l => l.Id != "E") &&
            expanded.Graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) && expanded.Graph.Edges.Contains(new(new("D", 0), new("E/B", 0))) &&
            expanded.Graph.Edges.Contains(new(new("E/E", 0), new("T", 0))) && expanded.ExtractChildren().ParameterCount == 24 &&
            BitsEqual(root.Weights[..20], expanded.Weights[..20]), "Real five-point replacement preserves ordered ports and upstream weights");
        Check(Probe.TrainingCost == 6800 && Probe.SingleCost == 8368 && Probe.PairedCost == 15968, "Per-policy probe charges");
        root.Weights.Clear();
        Check(Deploy(Choice.Continue, 0).Cost == new ArmCost(270000, 0, 0, 24, 661, 408), "Fixed continue cost");
        Check(Deploy(Choice.Quadratic, 0).Cost == new ArmCost(270000, 0, 0, 25, 635, 425), "Fixed quadratic cost");
        Check(Deploy(Choice.Quadratic, Probe.SingleCost).Cost == new ArmCost(270000, 8368, 0, 25, 615, 425), "Single total quadratic cost");
        Check(Deploy(Choice.Quadratic, Probe.PairedCost).Cost == new ArmCost(270000, 15968, 0, 25, 597, 425), "Paired quadratic cost");
        var success = Deploy(Choice.Expand, Probe.PairedCost);
        Check(success is { Deployment: Deployment.ExpandedE, Handoff.Passed: true } &&
            success.Cost == new ArmCost(270000, 15968, 59136, 44, 260, 748), "Paid expansion success cost");
        root.Weights[0] = 1;
        root.Weights[12] = 1;
        root.Weights[20] = 10;
        var failure = Deploy(Choice.Expand, Probe.PairedCost);
        Check(failure is { Selection: Choice.Expand, Deployment: Deployment.Root, Handoff.Passed: false } &&
            failure.Handoff.Cost == new HandoffCost(4608, 128, 52224, 2304) && BitsEqual(failure.Model.Weights, root.Weights) &&
            failure.Cost == new ArmCost(270000, 15968, 59136, 24, 477, 408), "Failed handoff restores original model but retains both charges");

        Experiment.Snapshot Deploy(Choice choice, long probeCost) => Experiment.Deploy(choice, seed, root, train, calibration, batches, probeCost);
    }

    private static void PriorRidgeAnchors()
    {
        // RidgeUpstreamProbe's recorded anchors; no runtime access to another project.
        const int seed = 827;
        var root = Network.Create(seed);
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var calibration = Experiment.Data(seed, Experiment.CalibrationDomain, Experiment.CalibrationSize);
        var decision = Experiment.Data(seed, Experiment.DecisionDomain, Probe.SampleCount);
        var test = Experiment.Data(seed, Experiment.TestDomain, Experiment.TestSize);
        var warmup = Experiment.Batches(seed, Experiment.WarmupDomain, 256);
        root.Train(train, warmup.AsSpan(0, 64 * Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate);
        var tasks = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        Check(Near(Experiment.Mse(root, decision), 0.03178022980154065) &&
            Near(Mse(Choice.Continue), 0.04314173296807528) && Near(Mse(Choice.Quadratic), 0.040855178289205284) &&
            Near(Mse(Choice.Expand), 0.036580640445083176), "Legacy ridge data, initialization and fixed deployment at 64");
        root.Train(train, warmup.AsSpan(64 * Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate);
        Check(Near(Experiment.Mse(root, decision), 0.03668460789902372), "Legacy ridge common domain-5 warmup prefix at 256");

        double Mse(Choice choice) => Experiment.Mse(Experiment.Deploy(choice, seed, root, train, calibration, tasks, 0).Model, test);
    }

    private static void RanksAndReport()
    {
        var tied = RankSummary.Ranks([1, 1, 3]);
        Check(tied.SequenceEqual([1.5, 1.5, 3]) && RankSummary.RankCorrelation(tied, [1, 2, 3]) is double rho && Near(rho, Math.Sqrt(3) / 2),
            "Spearman uses average ranks under ties");
        Check(RankSummary.RankCorrelation([1.5, 1.5], [1, 2]) is null && RankSummary.RankCorrelation([1, 2], [1.5, 1.5]) is null &&
            RankSummary.RankCorrelation([1], [1]) is null, "Constant and undersized groups return null");
        Check(PairSummary.Create([-3, -2, 0, 1]) == new PairSummary(4, -1, -1, 2, 1, 1), "Paired sign and median");
        var cost = new ArmCost(270000, 0, 59136, 24, 516, 408);
        var failed = new Outcome(Choice.Expand, Deployment.Root, new([0.2], false, new(4608, 128, 52224, 2304)), cost, 4, 3);
        var quadratic = new Outcome(Choice.Quadratic, Deployment.Quadratic, null, cost, 1, 2);
        var arms = new Arms<Outcome>(failed, quadratic, failed, quadratic, failed, quadratic);
        var rows = new SeedResult[] { new(1, new(1, 0.9, 0.8), arms), new(2, new(Signals.Epsilon, 0, 0), arms) };
        var report = CheckpointReport.Create(64, rows);
        Check(rows[0] is { T: 1, V: 3 } && report.Ranking.ExcludedSeeds.SequenceEqual([2]) &&
            report.Ranking is { RankedCount: 1, ExcludedCount: 1, RhoIMinusRhoST: null } &&
            report.Selections.FixedExpand.PaidFallbacks == 2 && report.Test.PairedIncremental.VsEqualCostTotal is { Losses: 2 },
            "Null scores excluded only from ranks; paid fallbacks included in ranking targets and comparisons");

        foreach (var checkpoint in Experiment.Run())
        {
            Check(checkpoint.Seeds.Select(row => row.Seed).SequenceEqual(Experiment.Seeds), "Each checkpoint has the same 16 paired seeds");
            foreach (var row in checkpoint.Seeds)
            {
                var a = row.Arms;
                Check(a.SingleTotal.Selection == row.Probes.TotalSelection && a.EqualCostTotal.Selection == a.SingleTotal.Selection &&
                    a.Incremental.Selection == row.Probes.IncrementalSelection && a.SingleTotal.Cost.ProbeCost == Probe.SingleCost &&
                    a.EqualCostTotal.Cost.ProbeCost == Probe.PairedCost && a.Incremental.Cost.ProbeCost == Probe.PairedCost,
                    "Real rule assignments and non-shared per-arm charges");
                Check(a.Incremental.Selection != a.EqualCostTotal.Selection ||
                    (a.Incremental.Cost == a.EqualCostTotal.Cost && a.Incremental.TestMse == a.EqualCostTotal.TestMse &&
                    a.Incremental.ValidationMse == a.EqualCostTotal.ValidationMse), "Equal-cost policies with same choice have identical outcomes");
                var budgets = a.Map(o => o.Cost.Remainder >= 0 && o.Cost.Remainder < o.Cost.UnitCost);
                Check(budgets == new Arms<bool>(true, true, true, true, true, true), "Each arm uses the maximum affordable whole updates");
                Check(row.Probes.S is not double s || Near(s, row.Probes.A.GetValueOrDefault() + row.Probes.I.GetValueOrDefault()), "Real signals add up");
            }
        }
    }

    private static bool Near(double x, double y) => Math.Abs(x - y) <= 1e-12;

    private static bool BitsEqual(ReadOnlySpan<double> x, ReadOnlySpan<double> y) =>
        System.Runtime.InteropServices.MemoryMarshal.Cast<double, long>(x).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.Cast<double, long>(y));

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
