using System.Text.Json;

namespace MathGraph.InteractionPaidAbstention;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedReplacement();
        IndependentDomainsAndCheckpoints();
        OperatorGradient();
        PaidBranches();
        TieKeepsRoot();
        ReportAccounting();
    }

    private static void OrderedReplacement()
    {
        var root = Network.Create(719);
        var module = FivePointGraph.Template("E/");
        var expanded = root.ExpandE(719, module);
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
        var local = expanded.ExtractChildren(module);
        var sample = new Sample(0.31, -0.42, 0);
        double expected = local.PredictPorts(root.TraceE([sample])[0].Inputs)[0];
        Check(expected == expanded.Predict(sample), "Local module and rewired task agree at the ordered boundary");
    }

    private static void IndependentDomainsAndCheckpoints()
    {
        const int seed = 719;
        var config = new Configuration();
        var streams = new[] { config.Train, config.Calibration, config.StructureDecision, config.DiagnosticValidation, config.Test };
        Check(streams.SequenceEqual([new(1, 96), new(31, 96), new(32, 32), new(2, 192), new(3, 512)]), "Exact data domains and sizes");
        Check(new[] { config.RootInitializationDomain, config.WarmupBatchDomain, config.TaskBatchDomain,
            config.LocalBatchDomain, config.ReplacementInitializationDomain }.SequenceEqual([4, 5, 6, 7, 24]), "Exact initialization and batch domains");
        var data = streams.Select(s => Experiment.Data(seed, s.Domain, s.Samples)).ToArray();
        Check(data.SelectMany(d => d).Select(s => (s.X0, s.X1)).Distinct().Count() == data.Sum(d => d.Length), "Disjoint input samples");
        Check(Experiment.Data(seed, 1, 96).SequenceEqual(data[0]), "Reproducible data");

        var checkpoints = Experiment.CreateCheckpoints(seed, data[0]);
        Check(checkpoints.Select(c => c.Step).SequenceEqual([64, 256]), "Exact warmup checkpoints");
        foreach (var checkpoint in checkpoints)
        {
            var whole = Network.Create(seed);
            whole.Train(data[0], Experiment.Batches(seed, 5, checkpoint.Step), checkpoint.Step);
            Check(whole.Weights.SequenceEqual(checkpoint.Model.Weights), "Both checkpoints equal their one-shot warmup prefixes");
        }
        Check(Experiment.Batches(seed, 6, 32).AsSpan().SequenceEqual(Experiment.Batches(seed, 6, 203).AsSpan(0, 32 * 16)),
            "Task batches have a common prefix");
        Check(!Experiment.Batches(seed, 6, 32).SequenceEqual(Experiment.Batches(seed, 5, 32)), "Task and warmup batches are distinct");
    }

    private static void OperatorGradient()
    {
        var root = Network.Create(719);
        var model = root.WithLocalInteraction();
        var sample = new Sample(0.63, -0.27, -0.4);
        Check(model.ParameterCount == 25 && model.Graph == root.Graph && model.ParametersAt("E")[^1] == 0,
            "Only E gains a zero-initialized coefficient");
        Check(model.Weights[..24].SequenceEqual(root.Weights) && model.Predict(sample) == root.Predict(sample),
            "Zero interaction preserves the warmup weights and prediction");
        model.ParametersAt("E")[^1] = 0.7;
        var inputs = root.TraceE([sample])[0].Inputs;
        Near(root.Predict(sample) + 0.7 * inputs[0] * inputs[1], model.Predict(sample), 1e-14, "Uses E-local inputs");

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
        Check(Math.Sqrt(expected.Sum(g => g * g)) < Experiment.Clip, "Finite difference fixture is unclipped");
        model.Train([sample], new int[Experiment.BatchSize], 1);
        for (int i = 0; i < expected.Count; i++)
            Near(expected[i], (before[i] - model.Weights[i]) / Experiment.Rate, 1e-8, $"Full gradient parameter {i}");
    }

    private static void PaidBranches()
    {
        const int seed = 719;
        var train = Experiment.Data(seed, 1, 96);
        var calibration = Experiment.Data(seed, 31, 96);
        var decision = Experiment.Data(seed, 32, 32);
        var batches = Experiment.Batches(seed, 6, 661);
        var checkpoint = Experiment.CreateCheckpoints(seed, train)[1].Model;
        var fitted = Experiment.PrepareHandoff(seed, checkpoint, train, calibration);
        Check(fitted.Cost == new HandoffCost(4608, 128, 52224, 2304), "Exact handoff fees");
        var failed = fitted with { PortRmse = 0.11, Candidate = null };
        var fallback = Experiment.RunGate(checkpoint, failed, train, batches, []);
        var alwaysFallback = Experiment.AlwaysAttempt(checkpoint, failed, train, batches);
        Check(fallback.Decision == GateDecision.HandoffFailed && fallback.Deployment.Cost == alwaysFallback.Cost &&
            fallback.Deployment.Model.Weights.SequenceEqual(alwaysFallback.Model.Weights), "Failure is identical to paid always-attempt fallback");
        Check(fallback.Deployment.Cost.Pilot is null && fallback.Deployment.Cost.Followup.Updates == 516 &&
            fallback.Deployment.Cost.Remainder == 336, "No trial or decision fees on handoff failure");

        // Synthetic decision targets exercise each branch without changing the production decision rule.
        var candidate = fitted.Candidate ?? checkpoint.ExpandE(seed, FivePointGraph.Template("E/"));
        var passed = fitted with { PortRmse = 0.10, Candidate = candidate };
        var candidatePilot = candidate.Fork();
        var rootPilot = checkpoint.Fork();
        candidatePilot.Train(train, batches, 32);
        rootPilot.Train(train, batches, 203);
        var keep = Experiment.RunGate(checkpoint, passed, train, batches, TargetsFrom(candidatePilot));
        var abstain = Experiment.RunGate(checkpoint, passed, train, batches, TargetsFrom(rootPilot));
        Verify(keep, GateDecision.KeepExpansion, candidate, 32, 136, 200);
        Verify(abstain, GateDecision.Abstain, checkpoint, 203, 249, 336);

        Sample[] TargetsFrom(Network model) => decision.Select(s => s with { Y = model.Predict(s) }).ToArray();

        void Verify(Experiment.LockedGate gate, GateDecision label, Network start, int offset, int updates, long remainder)
        {
            var cost = gate.Deployment.Cost;
            var pilot = cost.Pilot ?? throw new InvalidOperationException("Missing qualified pilots");
            Check(gate.Decision == label && !pilot.Tied, "Strict winner on decision MSE");
            Check(pilot.Candidate == new Segment(44, 0, 32, 748) && pilot.Root == new Segment(24, 0, 203, 408), "Exact pilot segments");
            Check(pilot.CandidateEvaluationCost == 1408 && pilot.RootEvaluationCost == 768 && cost.CommittedBeforeFollowup == 168072 &&
                cost.BudgetBeforeFollowup == 101928, "Both trial branches and their evaluation are charged");
            Check(cost.Followup.StartUpdate == offset && cost.Followup.Updates == updates && cost.Remainder == remainder, "Exact continuation and remainder");
            var whole = start.Fork();
            whole.Train(train, batches, offset + updates);
            Check(whole.Weights.SequenceEqual(gate.Deployment.Model.Weights), "Split task training exactly matches one-shot prefix");
        }
    }

    private static void TieKeepsRoot()
    {
        var root = Network.Create(719);
        foreach (var leaf in root.Graph.Leaves) root.ParametersAt(leaf.Id).Clear();
        var candidate = root.ExpandE(719, FivePointGraph.Template("E/"));
        foreach (var leaf in candidate.Graph.Leaves) candidate.ParametersAt(leaf.Id).Clear();
        var train = Experiment.Data(719, 1, 96).Select(s => s with { Y = 0 }).ToArray();
        var decision = Experiment.Data(719, 32, 32).Select(s => s with { Y = 0 }).ToArray();
        var result = Experiment.RunGate(root, new(0, new(4608, 128, 52224, 2304), candidate), train,
            Experiment.Batches(719, 6, 661), decision);
        Check(result.Decision == GateDecision.Abstain && result.Deployment.Deployment == Deployment.Root &&
            result.Deployment.Cost.Pilot is { Tied: true, CandidateDecisionMse: 0, RootDecisionMse: 0 }, "Exact tie retains root");
    }

    private static void ReportAccounting()
    {
        var report = Experiment.Run();
        var json = JsonSerializer.Serialize(report, AbstentionJsonContext.Default.AbstentionReport);
        var read = JsonSerializer.Deserialize(json, AbstentionJsonContext.Default.AbstentionReport)
            ?? throw new InvalidOperationException("Report JSON is missing");
        Check(read.Checkpoints.Select(c => c.WarmupUpdates).SequenceEqual([64, 256]), "One report per checkpoint");
        foreach (var checkpoint in read.Checkpoints)
        {
            Check(checkpoint.Seeds.Select(r => r.Seed).SequenceEqual(Experiment.Seeds), "All preregistered seeds in each checkpoint");
            Check(checkpoint.Selections.HandoffFailed + checkpoint.Selections.Qualified == 16 &&
                checkpoint.Selections.KeptExpansion + checkpoint.Selections.Abstained == checkpoint.Selections.Qualified, "Separate gate outcomes");
            foreach (var row in checkpoint.Seeds)
            {
                Check(row.HandoffPassed == (row.PortRmse <= 0.10), "Report uses exact calibration threshold");
                Check(row.Continue.Cost.Followup.Updates == 661 && row.OperatorOnly.Cost.Followup.Updates == 635 &&
                    row.AlwaysAttempt.Cost.Followup.Updates == (row.HandoffPassed ? 281 : 516), "Exact control updates");
                Check(row.HandoffPassed == (row.Gate.Cost.Pilot is not null), "Only qualified rows run pilots");
                Check(row.HandoffPassed || row.Gate == row.AlwaysAttempt, "Reported failed arms remain identical");
                foreach (var arm in new[] { row.Continue, row.OperatorOnly, row.AlwaysAttempt, row.Gate })
                {
                    Check(arm.Cost.ActualCost <= 270000 && arm.Cost.Remainder >= 0 && arm.Cost.Remainder < arm.Cost.Followup.UnitCost,
                        "Individual budget is exhausted to a whole-step remainder");
                    Check(double.IsFinite(arm.TestMse) && double.IsFinite(arm.ValidationMse), "Finite independent holdout metrics");
                }
            }
        }
        Check(Experiment.Updates(747, 44) == 0 && Experiment.Updates(748, 44) == 1 && Experiment.Updates(1495, 44) == 1,
            "Whole-step budget floors at boundary");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(double expected, double actual, double tolerance, string message) =>
        Check(Math.Abs(expected - actual) <= tolerance, $"{message}: expected {expected:G17}, got {actual:G17}");
}
