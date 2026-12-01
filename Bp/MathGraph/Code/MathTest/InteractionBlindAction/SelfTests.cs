using System.Text.Json;

namespace MathGraph.InteractionBlindAction;

internal static class SelfTests
{
    internal static void Run()
    {
        AnalyticFit();
        StrictFivePercent();
        EnergyBoundaries();
        ReadOnlyProbe();
        OrderedReplacement();
        OperatorGradient();
        PaidFallback();
        IndependentDomainsAndCheckpoints();
        ReportAccounting();
    }

    private static void AnalyticFit()
    {
        var fit = Enumerable.Range(1, 32).Select(i => new Observation(i, 2 * i)).ToArray();
        var decision = Enumerable.Repeat(new Observation(0.5, 1), 32).ToArray();
        var result = BlindRule.Decide(fit, decision);
        Check(result == new ProbeResult(2, 1, 0, EAction.Quadratic), "Analytic slope, B, and F");
        Check(result == BlindRule.Decide(fit.ToArray(), decision.ToArray()), "Only pair values determine the decision; no task, seed or step input");
        Check(BlindRule.Decide(fit, decision.Select(p => p with { R = -p.R }).ToArray()).Selection == EAction.Expand,
            "Independent decision pairs can reject an exact train fit");
    }

    private static void StrictFivePercent()
    {
        var fit = Enumerable.Repeat(new Observation(1, 1), 32).ToArray();
        var decision = new Observation[32];
        Array.Fill(decision, new Observation(0, 4), 0, 20);
        decision[0] = new(4, 4);
        var exact = BlindRule.Decide(fit, decision);
        Check(exact is { BaselineMse: 10, FittedMse: 9.5, Selection: EAction.Expand }, "Exactly 5% improvement must expand");
        decision[0] = new(3.5, 4);
        Check(BlindRule.Decide(fit, decision).Selection == EAction.Expand, "Below 5% improvement must expand");
        decision[0] = new(4, 4);
        decision[1] = new(0.5, 4);
        Check(BlindRule.Decide(fit, decision).Selection == EAction.Quadratic, "Above 5% improvement must switch family");
    }

    private static void EnergyBoundaries()
    {
        var valid = Enumerable.Repeat(new Observation(1, 1), 32).ToArray();
        var zero = new Observation[32];
        Check(BlindRule.Decide(zero, valid) == new ProbeResult(0, 1, 1, EAction.Expand), "Zero fit energy and tied losses");
        zero[0] = new(1e-12, 1);
        Check(BlindRule.Decide(zero, valid).Slope == 0, "Fit energy at or below floor is inactive");
        zero[0] = new(2e-12, 1);
        Check(BlindRule.Decide(zero, valid).Slope > 0, "Fit energy above floor is active");
        Check(BlindRule.Decide(valid, new Observation[32]) == new ProbeResult(1, 0, 0, EAction.Expand), "Zero decision residual energy");
        var small = Enumerable.Repeat(new Observation(1e-13, 1e-13), 32).ToArray();
        Check(BlindRule.Decide(valid, small) is { FittedMse: 0, Selection: EAction.Expand }, "Decision energy below floor despite exact fit");
        var larger = Enumerable.Repeat(new Observation(2e-12, 2e-12), 32).ToArray();
        Check(BlindRule.Decide(valid, larger).Selection == EAction.Quadratic, "Decision energy above floor with exact fit");
    }

    private static void ReadOnlyProbe()
    {
        const int seed = 827;
        var train = Experiment.Data(seed, 1, 96);
        var decision = Experiment.Data(seed, 32, 32);
        var root = Experiment.CreateCheckpoints(seed, train)[0].Model;
        var before = root.Weights.ToArray();
        var result = Experiment.Probe(root, train, decision);
        train.AsSpan(32).Fill(new(10, 10, 100));
        Check(result == Experiment.Probe(root, train, decision), "Only first 32 training samples are used");
        Check(root.Weights.SequenceEqual(before), "Probing leaves the checkpoint weights unchanged");
        Check(!root.WithLocalInteraction().ParametersAt("E")[^1].Equals(result.Slope) || result.Slope == 0,
            "Probe slope is not a deployed weight");
        var sample = train[0];
        var input = root.TraceE([sample])[0].Inputs;
        Check(root.ObserveE([sample])[0] == new Observation(input[0] * input[1], sample.Y - root.Predict(sample)), "Pairs use E's local inputs and target minus root prediction");
    }

    private static void OrderedReplacement()
    {
        var root = Network.Create(827);
        var module = FivePointGraph.Template("E/");
        var expanded = root.ExpandE(827, module);
        Check(root.ParameterCount == 24 && expanded.ParameterCount == 44, "Root and expansion parameter counts");
        Check(root.Graph.Edges.Count == 9 && expanded.Graph.Edges.Count == 15, "Six internal edges per template");
        Check(expanded.Graph.Leaves.Select(l => l.Id).SequenceEqual(["A", "B", "C", "D", "E/A", "E/B", "E/C", "E/D", "E/E"]),
            "Five physical children and no retained parent");
        Check(expanded.Graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            expanded.Graph.Edges.Contains(new(new("D", 0), new("E/B", 0))) &&
            expanded.Graph.Edges.Contains(new(new("E/E", 0), new("T", 0))), "Ordered E boundary");
        foreach (string name in new[] { "A", "B", "C", "D" })
            Check(root.ParametersAt(name).SequenceEqual(expanded.ParametersAt(name)), "Remaining root parameters unchanged");
        Check(!expanded.ParametersAt("E/A").SequenceEqual(expanded.ParametersAt("E/B")), "Independent child initialization");
        var sample = new Sample(0.31, -0.42, 0);
        double local = expanded.ExtractChildren(module).PredictLocal(root.TraceE([sample])[0].Inputs);
        Check(local == expanded.Predict(sample), "Local module matches the rewired graph at the ordered boundary");
    }

    private static void OperatorGradient()
    {
        var root = Network.Create(827);
        var model = root.WithLocalInteraction();
        var sample = new Sample(0.63, -0.27, -0.4);
        Check(model.ParameterCount == 25 && model.Graph == root.Graph && model.ParametersAt("E")[^1] == 0, "Operator has one zero-initialized coefficient on original E");
        Check(model.Weights[..^1].SequenceEqual(root.Weights) && root.Predict(sample) == model.Predict(sample), "Predictions and original weights are preserved at switch");
        model.ParametersAt("E")[^1] = 0.7;
        var inputs = root.TraceE([sample])[0].Inputs;
        Near(root.Predict(sample) + 0.7 * inputs[0] * inputs[1], model.Predict(sample), 1e-14, "Operator uses local inputs");

        const double h = 1e-6;
        var expected = new List<double>();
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
                expected.Add((above - below) / (2 * h));
            }
        }
        var before = model.Weights.ToArray();
        Check(Math.Sqrt(expected.Sum(g => g * g)) < Experiment.Clip, "Finite-difference fixture is unclipped");
        model.Train([sample], new int[Experiment.BatchSize], 1);
        for (int i = 0; i < expected.Count; i++)
            Near(expected[i], (before[i] - model.Weights[i]) / Experiment.Rate, 1e-8, $"Full gradient parameter {i}");
    }

    private static void PaidFallback()
    {
        const int seed = 827;
        var train = Experiment.Data(seed, 1, 96);
        var root = Experiment.CreateCheckpoints(seed, train)[0].Model;
        var before = root.Weights.ToArray();
        var handoff = Experiment.PrepareHandoff(seed, root, train, Experiment.Data(seed, 31, 96));
        Check(root.Weights.SequenceEqual(before), "Handoff preserves the checkpoint");
        Check(handoff.Cost == new HandoffCost(2304, 2304, new(24, 128, 408), 2304) && handoff.Cost.Total == 59136, "Exact handoff fees");
        var batches = Experiment.Batches(seed, 6, 661);
        var failed = handoff with { PortRmse = 0.11, Candidate = null };
        var paid = Experiment.FinishExpansion(root, failed, train, batches, new(32, 32, 24, 4));
        var control = Experiment.FinishExpansion(root, failed, train, batches);
        Verify(paid, 512, 176);
        Verify(control, 516, 336);
        Check(Experiment.Updates(747, 44) == 0 && Experiment.Updates(748, 44) == 1 && Experiment.Updates(1495, 44) == 1,
            "Whole-step budget floors at the boundary");

        void Verify(Experiment.Snapshot snapshot, int updates, long remaining)
        {
            Check(snapshot.Deployment == Deployment.Root && snapshot.Cost.Task == new StepCost(24, updates, 408) &&
                snapshot.Cost.Remaining == remaining && snapshot.Cost.Handoff == failed.Cost, "No refund or second action on handoff failure");
            var expected = root.Fork();
            expected.Train(train, batches, updates);
            Check(expected.Weights.SequenceEqual(snapshot.Model.Weights), "Fallback uses the exact task prefix from the original checkpoint");
        }
    }

    private static void IndependentDomainsAndCheckpoints()
    {
        const int seed = 827;
        var config = new Configuration();
        var streams = new[] { config.Train, config.Calibration, config.Decision, config.Validation, config.Test };
        Check(streams.SequenceEqual([new(1, 96), new(31, 96), new(32, 32), new(2, 192), new(3, 512)]), "Exact data domains and sizes");
        Check(new[] { config.RootInitializationDomain, config.WarmupBatchDomain, config.TaskBatchDomain,
            config.LocalBatchDomain, config.ReplacementInitializationDomain }.SequenceEqual([4, 5, 6, 7, 24]), "Exact initialization and batch domains");
        var data = streams.Select(s => Experiment.Data(seed, s.Domain, s.Samples)).ToArray();
        Check(data.SelectMany(d => d).Select(s => (s.X0, s.X1)).Distinct().Count() == data.Sum(d => d.Length), "Disjoint inputs across domains");
        Check(Experiment.Data(seed, 1, 96).SequenceEqual(data[0]), "Reproducible data");
        var checkpoints = Experiment.CreateCheckpoints(seed, data[0]);
        Check(checkpoints.Select(c => c.Step).SequenceEqual([64, 256]), "Exact checkpoints");
        foreach (var (step, model) in checkpoints)
        {
            var whole = Network.Create(seed);
            whole.Train(data[0], Experiment.Batches(seed, 5, step), step);
            Check(whole.Weights.SequenceEqual(model.Weights), "Checkpoints match their one-shot warmup prefixes");
        }
        var taskPrefix = Experiment.Batches(seed, 6, 32);
        Check(taskPrefix.AsSpan().SequenceEqual(Experiment.Batches(seed, 6, 661).AsSpan(0, taskPrefix.Length)), "Shared task batch prefix");
        Check(!taskPrefix.SequenceEqual(Experiment.Batches(seed, 5, 32)) && !taskPrefix.SequenceEqual(Experiment.Batches(seed, 7, 32)),
            "Task batches differ from warmup and local batches");
    }

    private static void ReportAccounting()
    {
        var type = ActionJsonContext.Default.ActionReport;
        string json = JsonSerializer.Serialize(Experiment.Run(), type);
        Check(json == JsonSerializer.Serialize(Experiment.Run(), type), "Full report is reproducible");
        var report = JsonSerializer.Deserialize(json, type) ?? throw new InvalidOperationException("Report is empty");
        Check(report.Checkpoints.Select(c => c.WarmupUpdates).SequenceEqual([64, 256]), "Two checkpoint reports");
        foreach (var checkpoint in report.Checkpoints)
        {
            Check(checkpoint.Seeds.Select(r => r.Seed).SequenceEqual(Experiment.Seeds), "All preregistered seeds in each checkpoint");
            var counts = checkpoint.Selections;
            Check(counts.RuleQuadratic + counts.RuleExpand == 16 && counts.RuleHandoffPassed + counts.RuleHandoffFailed == counts.RuleExpand &&
                counts.AlwaysExpandHandoffPassed + counts.AlwaysExpandHandoffFailed == 16, "Counts reconcile per checkpoint");
            foreach (var row in checkpoint.Seeds)
            {
                bool expand = row.Probe.Selection == EAction.Expand;
                Check(row.Rule.Cost.Probe is { RootForwardCost: 1536, ArithmeticCost: 256, Total: 1792 } &&
                    row.Continue.Cost.Probe is null && row.FixedQuadratic.Cost.Probe is null && row.AlwaysExpand.Cost.Probe is null,
                    "Only the blind rule pays the two-batch probe fee");
                Check(expand ? row.Rule.Cost.Handoff == row.AlwaysExpand.Cost.Handoff && row.Rule.PortRmse == row.AlwaysExpand.PortRmse
                    : row.Rule.Cost.Handoff is null && row.Rule.PortRmse is null, "Rule expansion attempts exactly the same handoff as its control");
                Check(row.Continue.Cost.Task == new StepCost(24, 661, 408) && row.FixedQuadratic.Cost.Task == new StepCost(25, 635, 425) &&
                    row.AlwaysExpand.Cost.Task.Updates == (row.AlwaysExpand.HandoffPassed == true ? 281 : 516) &&
                    row.Rule.Cost.Task.Updates == (expand ? row.Rule.HandoffPassed == true ? 279 : 512 : 631), "Exact update counts for each arm");
                foreach (var arm in new[] { row.Rule, row.FixedQuadratic, row.AlwaysExpand, row.Continue })
                {
                    Check(arm.HandoffPassed == (arm.PortRmse is { } rmse ? rmse <= 0.10 : null as bool?), "Exact handoff threshold");
                    Check(arm.Cost.Limit == 270000 && arm.Cost.Remaining >= 0 && arm.Cost.Remaining < arm.Cost.Task.UnitCost,
                        "Each arm exhausts its limit to a whole-step remainder");
                    Check(double.IsFinite(arm.TestMse) && double.IsFinite(arm.ValidationMse), "Finite holdout metrics");
                }
            }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(double expected, double actual, double tolerance, string message) =>
        Check(Math.Abs(expected - actual) <= tolerance, $"{message}: expected {expected:G17}, got {actual:G17}");
}
