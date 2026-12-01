using System.Runtime.InteropServices;

namespace MathGraph.InteractionUpstreamProbe;

internal static class SelfTests
{
    internal static void Run()
    {
        StrictRuleAndRanks();
        GraphAndFullGradient();
        MasksAndClip();
        ProbeIsolationAndCheckpointPrefixes();
        OldAnchorsAndCosts();
        ReportIncludesAllRows();
    }

    private static void StrictRuleAndRanks()
    {
        var fit = Enumerable.Repeat(new Observation(1, 1), 32).ToArray();
        var decision = new Observation[32];
        Array.Fill(decision, new Observation(0, 4), 0, 20);
        decision[0] = new(4, 4);
        Check(Probe.Fit(fit, decision) is { Slope: 1, BaselineMse: 10, FittedMse: 9.5, Selection: EAction.Expand },
            "Closed fit enforces the strict 5% threshold");
        Check(Probe.Fit(new Observation[32], decision).Slope == 0, "Zero feature energy gives zero slope");
        Check(new Signal(1, Math.BitDecrement(0.95)).Selection == EAction.Quadratic, "Strictly below the ratio switches");
        Check(new Signal(1, Math.BitIncrement(0.95)).Selection == EAction.Expand, "Strictly above the ratio expands");
        Check(new Signal(1e-24, 0) is { S: null, Selection: EAction.Expand }, "The baseline floor excludes ranking and switching");
        Check(new Signal(Math.BitIncrement(1e-24), 0) is { S: 1, Selection: EAction.Quadratic }, "Just above the floor is rankable");
        Check(new Signal(1, 2).S == -1, "Negative scores are retained");
        Check(Ranking.Spearman([1, 2, 3], [3, 2, 1]) == -1, "Reverse order correlation");
        Near(3 / Math.Sqrt(10), Ranking.Spearman([1, 2, 2, 4], [1, 2, 3, 4]) ?? double.NaN, 1e-14, "Average tied ranks");
        Check(Ranking.Spearman([1, 1], [1, 2]) is null && Ranking.Spearman([1, 2], [1, 1]) is null &&
            Ranking.Spearman([1], [1]) is null && Ranking.Spearman([], []) is null, "Undefined correlations are null");
    }

    private static void GraphAndFullGradient()
    {
        var root = Network.Create(941);
        var model = root.WithLocalInteraction();
        var sample = new Sample(0.63, -0.27, -0.4);
        Check(root.ParameterCount == 24 && model.ParameterCount == 25 && model.ParametersAt("E").Length == 5,
            "One extra parameter for E only");
        Check(SameBits(root.Weights, model.Weights[..^1]) && model.ParametersAt("E")[^1] == 0 &&
            root.Predict(sample) == model.Predict(sample), "Zero coefficient preserves the checkpoint");
        model.ParametersAt("E")[^1] = 0.7;
        var inputs = root.TraceE([sample])[0].Inputs;
        Near(root.Predict(sample) + 0.7 * inputs[0] * inputs[1], model.Predict(sample), 1e-14, "Interaction acts on E ports");

        var gradient = new double[25];
        model.BatchGradient([sample], new int[Experiment.BatchSize], gradient);
        const double h = 1e-6;
        int p = 0;
        foreach (var leaf in model.Graph.Leaves)
        {
            var weights = model.ParametersAt(leaf.Id);
            for (int i = 0; i < weights.Length; i++)
            {
                double original = weights[i];
                weights[i] = original + h;
                double above = Experiment.Mse(model, [sample]);
                weights[i] = original - h;
                double below = Experiment.Mse(model, [sample]);
                weights[i] = original;
                Near((above - below) / (2 * h), gradient[p++], 2e-8, "All task gradients, including product upstream contributions");
            }
        }
        Check(p == 25, "Finite differences cover the complete gradient");

        var module = FivePointGraph.Template("E/");
        var expanded = root.ExpandE(941, module);
        Check(expanded.ParameterCount == 44 && expanded.Graph.Leaves.Select(l => l.Id).SequenceEqual(
            ["A", "B", "C", "D", "E/A", "E/B", "E/C", "E/D", "E/E"]), "Five children replace the parent");
        Check(expanded.Graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            expanded.Graph.Edges.Contains(new(new("D", 0), new("E/B", 0))), "Ordered input ports remain C then D");
        Check(!SameBits(expanded.ParametersAt("E/A"), expanded.ParametersAt("E/B")) &&
            expanded.ExtractChildren(module).PredictLocal(inputs) == expanded.Predict(sample), "Independent children match the local forward");
    }

    private static void MasksAndClip()
    {
        var initial = Network.Create(941).WithLocalInteraction();
        initial.ParametersAt("E")[3] = -0.0;
        Sample[] data = [new(0.63, -0.27, 100_000)];
        var batch = new int[Experiment.BatchSize];
        var full = new double[25];
        initial.BatchGradient(data, batch, full);
        Check(full.All(g => g != 0), "Mask fixture has no zero gradient coordinates before masking");
        var cOnly = initial.Fork();
        var joint = initial.Fork();
        Check(SameBits(cOnly.Weights, joint.Weights), "Both masks start from identical bits");
        Verify(cOnly, UpdateScope.COnly, 0);
        Verify(joint, UpdateScope.Joint, 20);

        void Verify(Network copy, UpdateScope scope, int frozenStart)
        {
            var before = initial.Weights;
            var masked = full.ToArray();
            masked.AsSpan(frozenStart, 24 - frozenStart).Clear();
            double norm = Math.Sqrt(masked.Sum(g => g * g));
            Check(norm > Experiment.Clip, "Clip fixture activates clipping after masking");
            copy.Train(data, batch, 1, scope);
            Check(SameBits(before[frozenStart..24], copy.Weights[frozenStart..24]), "Frozen parameters are bitwise unchanged");
            double scale = Experiment.Rate / (norm / Experiment.Clip);
            for (int i = 0; i < 25; i++)
            {
                if (i >= frozenStart && i < 24) continue;
                Check(before[i] != copy.Weights[i], "Each active coordinate changes");
                Near(before[i] - scale * masked[i], copy.Weights[i], 1e-14, "Clipping uses only the masked gradient norm");
            }
        }
    }

    private static void ProbeIsolationAndCheckpointPrefixes()
    {
        const int seed = 941;
        var train = Experiment.Data(seed, 1, 96);
        var decision = Experiment.Data(seed, 32, 32);
        var checkpoints = Experiment.CreateCheckpoints(seed, train);
        Check(checkpoints.Select(t => t.Step).SequenceEqual([64, 256]), "Checkpoint numbers");
        foreach (var (step, model) in checkpoints)
        {
            var direct = Network.Create(seed);
            direct.Train(train, Experiment.Batches(seed, 5, step), step);
            Check(SameBits(direct.Weights, model.Weights), "Unexpanded checkpoint uses the same domain-5 prefix");
        }

        var root = checkpoints[0].Model;
        var before = root.Weights.ToArray();
        var batches = Experiment.Batches(seed, Experiment.ProbeBatchDomain, Probe.ShortUpdates);
        var stream = new RandomStream(seed, 33);
        var expectedBatch = Enumerable.Range(0, 16 * 16).Select(_ => stream.Index(96)).ToArray();
        Check(batches.SequenceEqual(expectedBatch) && batches.Max() >= 32 && batches.Distinct().Count() < batches.Length,
            "Identical domain-33 sequence samples all 96 with replacement, not just the closed fit slice");
        var cOnly = root.WithLocalInteraction();
        var joint = cOnly.Fork();
        Check(SameBits(cOnly.Weights, joint.Weights), "Short probes have identical zero-c initialization");
        cOnly.Train(train, expectedBatch, 16, UpdateScope.COnly);
        joint.Train(train, expectedBatch, 16, UpdateScope.Joint);
        double baseline = Experiment.Mse(root, decision);
        var pair = Probe.ShortTrain(root, train, decision, batches);
        Check(pair == (new Signal(baseline, Experiment.Mse(cOnly, decision)), new Signal(baseline, Experiment.Mse(joint, decision))),
            "Both reported predictions match separate training on the same complete batch sequence");
        Check(SameBits(root.Weights, before), "Short probes leave the original checkpoint intact");
        var closed = Probe.ClosedForm(root, train, decision);
        var changed = train.ToArray();
        changed.AsSpan(32).Fill(new(50, 25, 100));
        Check(Probe.ClosedForm(root, changed, decision) == closed, "Closed probe uses exactly the first 32 training samples");

        var task = Experiment.Batches(seed, 6, 661);
        var handoff = Experiment.PrepareHandoff(seed, root, train, Experiment.Data(seed, 31, 96));
        var deployed = Experiment.FinishPaid(new Signal(1, 0), Experiment.ShortCost, root, handoff, train, task);
        var fresh = root.WithLocalInteraction();
        Check(SameBits(fresh.Weights[..^1], before) && fresh.Weights[^1] == 0, "Task switch starts from the original weights and c=0");
        fresh.Train(train, task, 615);
        Check(deployed.Cost.Task.Updates == 615 && SameBits(fresh.Weights, deployed.Model.Weights), "No short-trained weights reach the task switch");
    }

    private static void OldAnchorsAndCosts()
    {
        const int seed = 827;
        var train = Experiment.Data(seed, 1, 96);
        var decision = Experiment.Data(seed, 32, 32);
        var checkpoints = Experiment.CreateCheckpoints(seed, train);
        var early = Probe.ClosedForm(checkpoints[0].Model, train, decision);
        var late = Probe.ClosedForm(checkpoints[1].Model, train, decision);
        Near(2.8641064950259247, early.Slope ?? double.NaN, 1e-12, "Old seed 827 early closed slope");
        Near(0.26473172289753966, early.BaselineMse, 1e-12, "Old seed 827 early B");
        Near(0.27164053255842485, early.FittedMse, 1e-12, "Old seed 827 early F");
        Near(0.18714033018079834, late.BaselineMse, 1e-12, "Old seed 827 late B");
        Near(0.18375892309172798, late.FittedMse, 1e-12, "Old seed 827 late F");
        Check(early.Selection == EAction.Expand && late.Selection == EAction.Expand, "Old seed 827 actions");
        Check(Experiment.ClosedCost.Total == 1792 && Experiment.ShortCost.Total == 8368 &&
            Experiment.ShortCost.Training == new StepCost(25, 16, 425), "Exact closed fee and equal full-gradient short-probe fee");
        Check(Experiment.Updates(270000, 24) == 661 && Experiment.Updates(270000, 25) == 635 &&
            Experiment.Updates(270000 - 59136, 44) == 281 && Experiment.Updates(270000 - 59136, 24) == 516,
            "Fixed-action task update counts");

        var root = checkpoints[0].Model;
        var calibration = Experiment.Data(seed, 31, 96);
        var handoff = Experiment.PrepareHandoff(seed, root, train, calibration);
        Near(0.2174759552606311, handoff.PortRmse, 1e-12, "Old calibration anchor");
        Check(handoff.Candidate is null && handoff.Cost == new HandoffCost(2304, 2304, new(24, 128, 408), 2304) &&
            handoff.Cost.Total == 59136, "Handoff fails but retains its full charge");
        var batches = Experiment.Batches(seed, 6, 661);
        var closed = Experiment.FinishPaid(early, Experiment.ClosedCost, root, handoff, train, batches);
        var test = Experiment.Data(seed, 3, 512);
        Near(0.18263187108417867, Experiment.Mse(closed.Model, test), 1e-12, "Old paid fallback test anchor");
        var paid = Experiment.FinishPaid(new Signal(1, 1), Experiment.ShortCost, root, handoff, train, batches);
        Check(paid is { Selected: ActionChoice.Expand, Deployment: Deployment.Root } && paid.Cost.Task == new StepCost(24, 496, 408) &&
            paid.Cost.Handoff == handoff.Cost && paid.Cost.Remaining == 128, "Short-paid fallback keeps both charges and floors its updates");
        var expected = root.Fork();
        expected.Train(train, batches, 496);
        Check(SameBits(expected.Weights, paid.Model.Weights), "Fallback uses the original checkpoint, not a probe");
    }

    private static void ReportIncludesAllRows()
    {
        var report = Experiment.Run();
        Check(report.Checkpoints.Select(c => c.WarmupUpdates).SequenceEqual([64, 256]), "Two checkpoint reports");
        foreach (var checkpoint in report.Checkpoints)
        {
            Check(checkpoint.Seeds.Select(r => r.Seed).SequenceEqual(Experiment.Seeds), "Every new seed is reported at each checkpoint");
            foreach (var row in checkpoint.Seeds)
            {
                Check(row.COnly.BaselineMse == row.Joint.BaselineMse, "Short probes used the same baseline");
                Check(row.PaidCOnly.Cost.Probe == row.PaidJoint.Cost.Probe && row.PaidJoint.Cost.Probe?.Total == 8368, "Short paid arms have equal fees");
                foreach (var outcome in new[] { row.Continue, row.FixedQuadratic, row.FixedExpand, row.PaidClosed, row.PaidCOnly, row.PaidJoint })
                    Check(outcome.Cost.Remaining >= 0 && outcome.Cost.Remaining < outcome.Cost.Task.UnitCost &&
                        double.IsFinite(outcome.TestMse) && double.IsFinite(outcome.ValidationMse), "Every arm stays under budget with finite held-out results");
                Check(row.T == row.FixedExpand.TestMse - row.FixedQuadratic.TestMse &&
                    row.V == row.FixedExpand.ValidationMse - row.FixedQuadratic.ValidationMse, "Fixed-action differences include all outcomes");
            }
        }

        var fixture = report.Checkpoints[0].Seeds.Take(3).ToArray();
        fixture[0] = fixture[0] with { Joint = new Signal(1e-24, 0) };
        var summary = CheckpointReport.Create(64, fixture);
        Check(summary.Seeds.Length == 3 && summary.Ranking.Joint.RankableCount == 2 &&
            summary.Ranking.Joint.ExcludedSeeds.SequenceEqual([fixture[0].Seed]) && summary.Seeds[0].Joint.S is null,
            "Unrankable rows are excluded from correlation without dropping results");
    }

    private static bool SameBits(ReadOnlySpan<double> left, ReadOnlySpan<double> right) =>
        MemoryMarshal.Cast<double, long>(left).SequenceEqual(MemoryMarshal.Cast<double, long>(right));

    private static void Near(double expected, double actual, double tolerance, string message) =>
        Check(Math.Abs(expected - actual) <= tolerance, $"{message}: expected {expected:R}, got {actual:R}");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
