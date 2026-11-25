using System.Runtime.InteropServices;

namespace MathGraph.InteractionIncrementalProbe;

internal static class SelfTests
{
    internal static void Run()
    {
        StrictRulesAndRanks();
        GraphAndFullGradient();
        MasksAndClip();
        PairedBatchesAndCheckpointPrefixes();
        RestartAndCosts();
        ReportRetainsOutcomes();
    }

    private static void StrictRulesAndRanks()
    {
        Check(new ProbeScores(1, 1, 0.95).TotalDecision == ActionChoice.Expand, "Total threshold is strict");
        Check(new ProbeScores(1, 1, Math.BitDecrement(0.95)).TotalDecision == ActionChoice.Quadratic, "Total just below ratio switches");
        Check(new ProbeScores(1, 1, Math.BitIncrement(0.95)).TotalDecision == ActionChoice.Expand, "Total just above ratio expands");
        Check(new ProbeScores(20, 2, 1).IncrementDecision == ActionChoice.Expand, "Increment threshold is strict");
        Check(new ProbeScores(20, Math.BitIncrement(2), 1).IncrementDecision == ActionChoice.Quadratic, "Increment just above threshold switches");
        Check(new ProbeScores(20, Math.BitDecrement(2), 1).IncrementDecision == ActionChoice.Expand, "Increment just below threshold expands");
        Check(new ProbeScores(20, 2, 1.5) is { I: 0.025, IncrementDecision: ActionChoice.Expand, TotalDecision: ActionChoice.Quadratic },
            "Increment uses B, not U, as its denominator");
        Check(new ProbeScores(1e-24, 1, 0) is { S: null, A: null, I: null, TotalDecision: ActionChoice.Expand,
            IncrementDecision: ActionChoice.Expand }, "The baseline floor excludes all scores and switching");
        Check(new ProbeScores(Math.BitIncrement(1e-24), 1, 0) is { S: 1, TotalDecision: ActionChoice.Quadratic,
            IncrementDecision: ActionChoice.Quadratic }, "Just above the baseline floor is rankable");
        CheckIdentity(new(0.31, 0.38, 0.34));
        CheckIdentity(new(0.31, 0.25, 0.29));
        Check(Ranking.Spearman([1, 2, 3], [3, 2, 1]) == -1, "Reverse order correlation");
        Near(3 / Math.Sqrt(10), Ranking.Spearman([1, 2, 2, 4], [1, 2, 3, 4]) ?? double.NaN, 1e-14, "Average tied ranks");
        Check(Ranking.Spearman([1, 1], [1, 2]) is null && Ranking.Spearman([1, 2], [1, 1]) is null &&
            Ranking.Spearman([1], [1]) is null && Ranking.Spearman([], []) is null, "Undefined ranks are null");
    }

    private static void GraphAndFullGradient()
    {
        const int seed = 1049;
        var root = Network.Create(seed);
        var model = root.WithLocalInteraction();
        var sample = new Sample(0.63, -0.27, -0.4);
        Check(root.ParameterCount == 24 && model.ParameterCount == 25 && model.ParametersAt("E").Length == 5,
            "One extra parameter at E only");
        Check(SameBits(root.Weights, model.Weights[..^1]) && BitConverter.DoubleToInt64Bits(model.Weights[^1]) == 0 &&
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
                Near((above - below) / (2 * h), gradient[p++], 2e-8, "Full task gradient includes product upstream contributions");
            }
        }
        Check(p == 25, "Finite differences cover all 25 parameters");

        var module = FivePointGraph.Template("E/");
        var expanded = root.ExpandE(seed, module);
        Check(expanded.ParameterCount == 44 && expanded.Graph.Leaves.Select(l => l.Id).SequenceEqual(
            ["A", "B", "C", "D", "E/A", "E/B", "E/C", "E/D", "E/E"]), "Five children replace the parent");
        Check(expanded.Graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            expanded.Graph.Edges.Contains(new(new("D", 0), new("E/B", 0))), "Ordered input ports remain C then D");
        var local = expanded.ExtractChildren(module);
        Check(local.ParameterCount == 24 && local.PredictLocal(inputs) == expanded.Predict(sample), "The local forward matches the replacement");
    }

    private static void MasksAndClip()
    {
        var initial = Network.Create(1049).WithLocalInteraction();
        initial.ParametersAt("E")[3] = -0.0;
        Sample[] data = [new(0.63, -0.27, 100_000)];
        var batch = new int[16];
        var full = new double[25];
        initial.BatchGradient(data, batch, full);
        Check(full.All(g => g != 0), "All gradient coordinates are computed before masking");
        Verify(UpdateScope.UpstreamOnly, 25);
        Verify(UpdateScope.Joint, 24);

        void Verify(UpdateScope scope, int frozenEnd)
        {
            var copy = initial.Fork();
            var before = initial.Weights;
            var masked = full.ToArray();
            masked.AsSpan(20, frozenEnd - 20).Clear();
            double norm = Math.Sqrt(masked.Sum(g => g * g));
            Check(norm > 3, "Fixture requires clipping after masking");
            copy.Train(data, batch, 1, scope);
            Check(SameBits(before[20..frozenEnd], copy.Weights[20..frozenEnd]), "Frozen parameters are bitwise unchanged");
            double scale = 0.035 / (norm / 3);
            for (int p = 0; p < masked.Length; p++)
            {
                if (p >= 20 && p < frozenEnd) continue;
                Check(before[p] != copy.Weights[p], "Each active coordinate changes");
                Near(before[p] - scale * masked[p], copy.Weights[p], 1e-14, "Clipping uses only the masked gradient norm");
            }
        }
    }

    private static void PairedBatchesAndCheckpointPrefixes()
    {
        const int seed = 1049;
        var train = Experiment.Data(seed, 1, 96);
        var decision = Experiment.Data(seed, 32, 32);
        var checkpoints = Experiment.CreateCheckpoints(seed, train);
        Check(checkpoints.Select(t => t.Step).SequenceEqual([64, 256]), "Checkpoint numbers");
        foreach (var (step, model) in checkpoints)
        {
            var direct = Network.Create(seed);
            direct.Train(train, Experiment.Batches(seed, 5, step), step);
            Check(SameBits(direct.Weights, model.Weights), "Unexpanded checkpoint follows the domain-5 prefix");
        }

        var root = checkpoints[0].Model;
        var before = root.Weights.ToArray();
        var batches = Experiment.Batches(seed, Experiment.ProbeBatchDomain, Probe.ShortUpdates);
        var stream = new RandomStream(seed, 33);
        var expected = Enumerable.Range(0, 16 * 16).Select(_ => stream.Index(96)).ToArray();
        Check(expected.SequenceEqual(batches), "Paired batches follow domain 33");
        var upstream = root.WithLocalInteraction();
        var joint = root.WithLocalInteraction();
        Check(SameBits(upstream.Weights, joint.Weights), "Both branches have identical zero-c initialization");
        upstream.Train(train, expected, 16, UpdateScope.UpstreamOnly);
        Check(SameBits(root.Weights, joint.Weights[..^1]) && joint.Weights[^1] == 0, "The branches own independent weights");
        joint.Train(train, expected, 16, UpdateScope.Joint);
        Check(SameBits(before.AsSpan(20), upstream.Weights[20..24]) && SameBits(before.AsSpan(20), joint.Weights[20..24]),
            "Original E remains frozen across both 16-step trajectories");
        Check(BitConverter.DoubleToInt64Bits(upstream.Weights[^1]) == 0 && joint.Weights[^1] != 0, "Only the joint coefficient moves");
        Check(!SameBits(before.AsSpan(0, 20), upstream.Weights[..20]) && !SameBits(before.AsSpan(0, 20), joint.Weights[..20]),
            "Both branches update upstream");
        var pair = Probe.Measure(root, train, decision, batches);
        Check(pair == new ProbeScores(Experiment.Mse(root, decision), Experiment.Mse(upstream, decision), Experiment.Mse(joint, decision)),
            "Scores match independent training using the same complete batch order");
        Check(SameBits(root.Weights, before), "The short probes leave the checkpoint intact");
    }

    private static void RestartAndCosts()
    {
        Check(Experiment.SingleBranchCost == new ProbeCost(1, 1568, new(25, 16, 425)) &&
            Experiment.SingleBranchCost.Total == 8368, "Exact single-branch fee");
        Check(Experiment.TwoBranchCost == new ProbeCost(2, 2368, new(25, 16, 425)) &&
            Experiment.TwoBranchCost.Total == 15968, "Exact two-branch fee");
        Check(Experiment.Updates(270000, 24) == 661 && Experiment.Updates(270000, 25) == 635 &&
            Experiment.Updates(270000 - 59136, 44) == 281 && Experiment.Updates(270000 - 59136, 24) == 516,
            "Fixed arm step counts");

        const int seed = 827;
        var train = Experiment.Data(seed, 1, 96);
        var root = Experiment.CreateCheckpoints(seed, train)[0].Model;
        var before = root.Weights.ToArray();
        var handoff = Experiment.PrepareHandoff(seed, root, train, Experiment.Data(seed, 31, 96));
        Near(0.2174759552606311, handoff.PortRmse, 1e-12, "Original failed handoff anchor");
        Check(handoff.Candidate is null && handoff.Cost == new HandoffCost(2304, 2304, new(24, 128, 408), 2304) &&
            handoff.Cost.Total == 59136, "A failed handoff retains its exact full charge");
        var task = Experiment.Batches(seed, 6, 661);
        Probe.Measure(root, train, Experiment.Data(seed, 32, 32), Experiment.Batches(seed, 33, 16));
        var quadratic = Experiment.FinishPaid(ActionChoice.Quadratic, Experiment.TwoBranchCost, root, handoff, train, task);
        var fresh = root.WithLocalInteraction();
        Check(SameBits(before, fresh.Weights[..^1]) && BitConverter.DoubleToInt64Bits(fresh.Weights[^1]) == 0,
            "Action starts at the original checkpoint with zero c");
        fresh.Train(train, task, 597);
        Check(quadratic.Cost.Upfront == 15968 && quadratic.Cost.Task == new StepCost(25, 597, 425) &&
            SameBits(fresh.Weights, quadratic.Model.Weights), "Deployment matches a fresh, budgeted quadratic run");
        VerifyFallback(Experiment.SingleBranchCost, 496, 128);
        VerifyFallback(Experiment.TwoBranchCost, 477, 280);
        Check(SameBits(root.Weights, before), "Handoff and deployment do not mutate the checkpoint");

        void VerifyFallback(ProbeCost probe, int steps, long remainder)
        {
            var fallback = Experiment.FinishPaid(ActionChoice.Expand, probe, root, handoff, train, task);
            Check(fallback is { Selected: ActionChoice.Expand, Deployment: Deployment.Root } &&
                fallback.Cost.Probe == probe && fallback.Cost.Handoff == handoff.Cost &&
                fallback.Cost.Task == new StepCost(24, steps, 408) && fallback.Cost.Remaining == remainder,
                "Fallback keeps both charges and spends only whole steps");
            var direct = root.Fork();
            direct.Train(train, task, steps);
            Check(SameBits(direct.Weights, fallback.Model.Weights), "Fallback restarts from the original graph on the domain-6 prefix");
        }
    }

    private static void ReportRetainsOutcomes()
    {
        var report = Experiment.Run();
        Check(report.Checkpoints.Select(c => c.WarmupUpdates).SequenceEqual([64, 256]), "Both checkpoint reports exist");
        foreach (var checkpoint in report.Checkpoints)
        {
            Check(checkpoint.Seeds.Select(row => row.Seed).SequenceEqual(Experiment.Seeds), "All 16 seeds are retained in order");
            foreach (var row in checkpoint.Seeds)
            {
                CheckIdentity(row.Scores);
                var a = row.Arms;
                Check(a.MatchedCostS.Cost.Probe == a.Increment.Cost.Probe && a.Increment.Cost.Probe == Experiment.TwoBranchCost &&
                    a.SingleBranchS.Cost.Probe == Experiment.SingleBranchCost, "The diagnostic and increment pay the same two-branch fee");
                Check(a.SingleBranchS.Selected == a.MatchedCostS.Selected && a.MatchedCostS.Selected == row.Scores.TotalDecision &&
                    a.Increment.Selected == row.Scores.IncrementDecision, "Each deployment uses only its specified signal");
                if (a.MatchedCostS.Selected == a.Increment.Selected)
                    Check(a.MatchedCostS == a.Increment, "Equal-cost arms executing the same action have identical outcomes");
                Check(row.T == a.FixedExpand.TestMse - a.FixedQuadratic.TestMse &&
                    row.V == a.FixedExpand.ValidationMse - a.FixedQuadratic.ValidationMse, "Fixed comparisons include all outcomes");
                a.Map(VerifyOutcome);
            }
        }

        var fixture = report.Checkpoints[0].Seeds.Take(3).ToArray();
        fixture[0] = fixture[0] with { Scores = new(1e-24, 0, 0) };
        var summary = CheckpointReport.Create(64, fixture);
        Check(summary.Seeds.Length == 3 && summary.Ranking.RankableCount == 2 &&
            summary.Ranking.ExcludedSeeds.SequenceEqual([fixture[0].Seed]) && summary.PairedTest.VersusFixedExpand.Pairs == 3,
            "Unrankable scores are excluded only from correlations");
    }

    private static bool VerifyOutcome(Outcome outcome)
    {
        var cost = outcome.Cost;
        Check(cost.Remaining >= 0 && cost.Remaining < cost.Task.UnitCost &&
            double.IsFinite(outcome.TestMse) && double.IsFinite(outcome.ValidationMse), "Every arm has finite outcomes within budget");
        if (outcome.Selected == ActionChoice.Expand)
        {
            bool passed = outcome.PortRmse <= 0.10;
            Check(outcome.PortRmse.HasValue && cost.Handoff?.Total == 59136 && outcome.HandoffPassed == passed &&
                cost.Task.Parameters == (passed ? 44 : 24) && cost.Task.UnitCost == (passed ? 748 : 408) &&
                outcome.Deployment == (passed ? Deployment.ExpandedE : Deployment.Root), "Expansion obeys the calibration gate and pays even on failure");
        }
        else
        {
            Check(cost.Handoff is null && outcome.PortRmse is null && outcome.HandoffPassed is null, "Other actions do not pay for handoff");
        }
        return true;
    }

    private static void CheckIdentity(ProbeScores scores) => Near(scores.S ?? double.NaN,
        (scores.A ?? double.NaN) + (scores.I ?? double.NaN), 1e-14, "S = A + I within floating-point tolerance");

    private static bool SameBits(ReadOnlySpan<double> left, ReadOnlySpan<double> right) =>
        MemoryMarshal.Cast<double, long>(left).SequenceEqual(MemoryMarshal.Cast<double, long>(right));

    private static void Near(double expected, double actual, double tolerance, string message) =>
        Check(Math.Abs(expected - actual) <= tolerance, $"{message}: expected {expected:R}, got {actual:R}");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
