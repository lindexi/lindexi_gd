using System.Text.Json;

namespace MathGraph.RidgeActionDuel;

internal static class SelfTests
{
    private const int Seed = 1163;

    internal static void Run()
    {
        TopologyAndLocalProduct();
        LegacyRidgeAnchors();
        FailedEligibility();
        SuccessfulSettlements();
        IndependentDomainsAndCheckpointPrefix();
        ReproducibleExport();
    }

    private static void TopologyAndLocalProduct()
    {
        Leaf[] leaves = [new("A", 1, 2), new("B", 1, 2), new("C", 2, 1), new("D", 2, 1), new("E", 2, 1)];
        Edge[] edges =
        [
            new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E", 0)), new(new("D", 0), new("E", 1)),
            new(new("S0", 0), new("A", 0)), new(new("S1", 0), new("B", 0)), new(new("E", 0), new("T", 0))
        ];
        Edge[] expandedEdges =
        [
            .. edges.Take(4), new(new("C", 0), new("E/A", 0)), new(new("D", 0), new("E/B", 0)),
            edges[6], edges[7], new(new("E/E", 0), new("T", 0)),
            .. edges.Take(6).Select(e => new Edge(e.From with { Vertex = "E/" + e.From.Vertex },
                e.To with { Vertex = "E/" + e.To.Vertex }))
        ];
        var root = Network.Create(Seed);
        var expanded = root.ExpandE(Seed);
        var changed = root.Fork(quadraticE: true);
        Require(root.Graph.Leaves.SequenceEqual(leaves) && root.Graph.Edges.SequenceEqual(edges), "Ordered root DAG.");
        Require(ReferenceEquals(root.Graph, changed.Graph) && changed.ParameterCount == 25 && root.ParameterCount == 24 &&
            changed.Weights[..24].SequenceEqual(root.Weights) && changed.Weights[24] == 0, "Only c is added, initialized to zero.");
        Require(expanded.Graph.Leaves.SequenceEqual(leaves.Take(4).Concat(leaves.Select(l => l with { Id = "E/" + l.Id }))) &&
            expanded.Graph.Edges.SequenceEqual(expandedEdges) && expanded.ParameterCount == 44 &&
            expanded.Weights[..20].SequenceEqual(root.Weights[..20]), "True forward replacement with ordered ports and no original E.");

        var stream = new RandomStream(Seed, 24);
        foreach (var leaf in leaves)
        {
            var parameters = expanded.ParametersAt("E/" + leaf.Id);
            int p = 0;
            for (int o = 0; o < leaf.Outputs; o++)
            {
                for (int i = 0; i < leaf.Inputs; i++)
                    Require(parameters[p++] == 0.9 / Math.Sqrt(leaf.Inputs) * Draw(), "Child weight draws.");
                Require(parameters[p++] == 0.15 * Draw(), "Child bias draws.");
                Require(parameters[p++] == 0.25 * Draw(), "Child amplitude draws.");
            }
        }
        var altered = root.Fork();
        altered.ParametersAt("E").Fill(10);
        Require(expanded.Weights.SequenceEqual(altered.ExpandE(Seed).Weights), "Removed E does not supply the child initialization.");

        var sample = new Sample(0.63, -0.27, 0);
        var trace = root.Trace("E", [sample]).Single();
        double u = trace.Inputs[0], v = trace.Inputs[1];
        double localProduct = u * v;
        Require(Math.Abs(localProduct - sample.X0 * sample.X1) > 1e-3, "Fixture distinguishes local and task-coordinate products.");
        Require(root.Predict(sample) == changed.Predict(sample), "Adding c=0 preserves prediction.");
        Require(changed.PredictionGradient(sample)[24] == localProduct, "c has its local product gradient even at zero.");
        changed.Weights[24] = 0.37;
        Near(changed.Predict(sample), root.Predict(sample) + 0.37 * localProduct, 1e-13, "Only E's local output is adjusted.");
        Near(expanded.Predict(sample), EvaluateTemplate(expanded.Weights[20..], u, v), 1e-13, "Children use independent residual-tanh activations.");
        CheckGradient(changed, sample);
        CheckGradient(expanded, sample);

        double Draw() => 2 * stream.Uniform() - 1;
    }

    private static double EvaluateTemplate(ReadOnlySpan<double> w, double x0, double x1)
    {
        double c = Two(w[12..], One(w, x0), One(w[6..], x1));
        double d = Two(w[16..], One(w[3..], x0), One(w[9..], x1));
        return Two(w[20..], c, d);

        static double One(ReadOnlySpan<double> w, double x) => Activate(w[0] * x + w[1], w[2]);
        static double Two(ReadOnlySpan<double> w, double x, double y) => Activate(w[0] * x + w[1] * y + w[2], w[3]);
        static double Activate(double z, double a) => z + a * Math.Tanh(z);
    }

    private static void CheckGradient(Network model, Sample sample)
    {
        const double epsilon = 1e-6;
        var gradient = model.PredictionGradient(sample);
        for (int p = 0; p < gradient.Length; p++)
        {
            double value = model.Weights[p];
            model.Weights[p] = value + epsilon;
            double plus = model.Predict(sample);
            model.Weights[p] = value - epsilon;
            double minus = model.Predict(sample);
            model.Weights[p] = value;
            Near(gradient[p], (plus - minus) / (2 * epsilon), 2e-8, $"Finite difference of parameter {p}.");
        }
    }

    private static void LegacyRidgeAnchors()
    {
        Check(409, true, 0.016012279886471213, 0.03188906433349406, 0.037323638914452874);
        Check(419, false, 0.10233526825467637, 0.0397044548035584, 0.038040584797336484);

        static void Check(int seed, bool passed, double rmse, double expansionMse, double continueMse)
        {
            var (checkpoint, train, batches, handoff) = OldCheckpoint(seed);
            var expansion = Experiment.Finish(handoff.Candidate ?? checkpoint.Fork(), train, batches, handoff.Attempt);
            var continued = Experiment.Finish(checkpoint.Fork(), train, batches);
            var test = Experiment.Data(seed, 3, 512);
            Require(handoff.Attempt.Passed == passed, $"Legacy handoff eligibility for seed {seed}.");
            Near(handoff.Attempt.PortRmse.Single(), rmse, 1e-10, $"Legacy handoff RMSE for seed {seed}.");
            Near(Experiment.Mse(expansion.Model, test), expansionMse, 1e-10, $"Legacy fixed expansion MSE for seed {seed}.");
            Near(Experiment.Mse(continued.Model, test), continueMse, 1e-10, $"Legacy continue MSE for seed {seed}.");
        }
    }

    private static (Network Checkpoint, Sample[] Train, int[] Batches, Experiment.Handoff Handoff) OldCheckpoint(int seed)
    {
        var train = Experiment.Data(seed, 1, 96);
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Experiment.Batches(seed, 5, 128), 16, 0.035);
        return (checkpoint, train, Experiment.Batches(seed, 6, 661),
            Experiment.PrepareHandoff(seed, checkpoint, train, Experiment.Data(seed, 31, 96)));
    }

    private static void FailedEligibility()
    {
        var (checkpoint, train, batches, handoff) = OldCheckpoint(419);
        var initial = checkpoint.Weights.ToArray();
        Require(handoff.Candidate is null && !handoff.Attempt.Passed && handoff.Attempt.PortRmse.Single() > 0.10,
            "A candidate above the independent calibration threshold is ineligible.");
        Require(new HandoffAttempt([0.10], handoff.Attempt.Cost).Passed, "Exactly 0.10 is eligible.");
        CheckHandoffCost(handoff.Attempt.Cost);
        var failed = Experiment.RunDuel(419, checkpoint, handoff, train, batches);
        var cost = failed.Deployment.Cost;
        Require(failed.Selection == DuelSelection.ForcedOperatorHandoffFailed && cost.Pilot is null &&
            cost.ExpansionPilotMse is null && cost.OperatorPilotMse is null && cost.DecisionSamples == 0 &&
            cost.DecisionEvaluationCost == 0 && cost.CommittedBeforeFollowup == 59_136 && cost.AvailableForFollowup == 210_864,
            "Failure charges the handoff but has no pilot evaluations or decision costs.");
        CheckSettlement(failed.Deployment, 25, 0, 496, 269_936, 64);
        CheckReplay(failed.Deployment, checkpoint.Fork(quadraticE: true), train, batches);
        var fallback = Experiment.Finish(checkpoint.Fork(), train, batches, handoff.Attempt);
        CheckSettlement(fallback, 24, 0, 516, 269_664, 336);
        CheckReplay(fallback, checkpoint.Fork(), train, batches);
        Require(checkpoint.Weights.SequenceEqual(initial), "Failed handoff and deployments leave the checkpoint unchanged.");
        Require(PilotAgreement.Measure(failed.Selection, 1, 2) is null, "Forced decisions have no descriptive agreement.");
    }

    private static void SuccessfulSettlements()
    {
        var (checkpoint, train, batches, handoff) = OldCheckpoint(409);
        var fitted = handoff.Candidate ?? throw new InvalidOperationException("Passing fixture did not qualify.");
        var initial = checkpoint.Weights.ToArray();
        CheckHandoffCost(handoff.Attempt.Cost);
        var continued = Experiment.Finish(checkpoint.Fork(), train, batches);
        var fixedOperator = Experiment.Finish(checkpoint.Fork(quadraticE: true), train, batches);
        var fixedExpansion = Experiment.Finish(fitted.Fork(), train, batches, handoff.Attempt);
        CheckSettlement(continued, 24, 0, 661, 269_688, 312);
        CheckSettlement(fixedOperator, 25, 0, 635, 269_875, 125);
        CheckSettlement(fixedExpansion, 44, 0, 281, 269_324, 676);
        CheckDuel(0.05, 0.08, DuelSelection.ExpansionWon, fitted, 44, 32, 136, 269_883, 117);
        CheckDuel(0.08, 0.05, DuelSelection.OperatorWon, checkpoint.Fork(quadraticE: true), 25, 195, 239, 269_730, 270);
        CheckDuel(0.05, 0.05, DuelSelection.OperatorWonTie, checkpoint.Fork(quadraticE: true), 25, 195, 239, 269_730, 270);
        Require(checkpoint.Weights.SequenceEqual(initial), "Successful branches leave the checkpoint unchanged.");
        Require(PilotAgreement.Measure(DuelSelection.OperatorWonTie, 1, 1) == new PilotAgreement(FixedTestWinner.Tie, null),
            "Fixed-policy test ties are separate from pilot ties.");
        Require(PilotAgreement.Measure(DuelSelection.OperatorWonTie, 1, 2) == new PilotAgreement(FixedTestWinner.Operator, true),
            "A pilot tie deploys the operator and can agree with the fixed-policy comparison.");
        Require(PilotAgreement.Measure(DuelSelection.ExpansionWon, 1, 2) == new PilotAgreement(FixedTestWinner.Operator, false),
            "An eligible decision can disagree with the fixed-policy comparison.");

        void CheckDuel(double expandMse, double opMse, DuelSelection expected, Network baseline, int parameters,
            int start, int updates, long total, long remainder)
        {
            var pilots = Experiment.TrainPilots(checkpoint, fitted, handoff.Attempt, train, batches);
            var result = Experiment.CompleteDuel(handoff.Attempt, pilots, expandMse, opMse, train, batches);
            Require(result.Selection == expected, $"Duel selects {expected}.");
            var cost = result.Deployment.Cost;
            var pilot = cost.Pilot ?? throw new InvalidOperationException("No successful pilot ledger.");
            Require(pilot.Expansion == new PilotCandidate(83_072, 59_136, new Segment(44, 6, 0, 32), expandMse) &&
                pilot.Expansion.Cost == 83_072 && pilot.Expansion.Remainder == 0 &&
                pilot.Operator == new PilotCandidate(83_072, 0, new Segment(25, 6, 0, 195), opMse) &&
                pilot.Operator.Cost == 82_875 && pilot.Operator.Remainder == 197 &&
                pilot.Evaluation == new EvaluationCost(32, 32, 1_408, 800) && pilot.Evaluation.Total == 2_208 &&
                cost.CommittedBeforeFollowup == 168_155 && cost.AvailableForFollowup == 101_845,
                "Both matched pilots, handoff, and both decision evaluations are fully charged.");
            var winner = expected == DuelSelection.ExpansionWon ? pilots.Expansion : pilots.Operator;
            Require(ReferenceEquals(winner.Model, result.Deployment.Model), "The trained winner itself is resumed.");
            CheckSettlement(result.Deployment, parameters, start, updates, total, remainder);
            CheckReplay(result.Deployment, baseline.Fork(), train, batches);
        }
    }

    private static void CheckHandoffCost(HandoffCost cost) => Require(
        cost == new HandoffCost(2_304, 2_304, new Segment(24, 7, 0, 128), 2_304) &&
        cost.LocalTraining.Cost == 52_224 && cost.Total == 59_136, "Handoff ledger.");

    private static void CheckSettlement(Experiment.Snapshot snapshot, int parameters, int start, int updates, long total, long remainder)
    {
        var cost = snapshot.Cost;
        Require(snapshot.Model.ParameterCount == parameters && cost.Limit == 270_000 &&
            cost.Followup == new Segment(parameters, 6, start, updates) && cost.DeployedTaskUpdates == start + updates &&
            cost.ActualCost == total && cost.Remainder == remainder && remainder < cost.Followup.UnitCost, "Arm settlement.");
    }

    private static void CheckReplay(Experiment.Snapshot snapshot, Network baseline, Sample[] train, int[] batches)
    {
        baseline.Train(train, batches.AsSpan(0, snapshot.Cost.DeployedTaskUpdates * 16), 16, 0.035);
        Require(snapshot.Model.Weights.SequenceEqual(baseline.Weights), "A paid prefix plus its suffix equals one uninterrupted task run.");
    }

    private static void IndependentDomainsAndCheckpointPrefix()
    {
        (int Domain, int Size)[] sets = [(1, 96), (31, 96), (32, 32), (2, 192), (3, 512)];
        var samples = sets.Select(s => Experiment.Data(Seed, s.Domain, s.Size)).ToArray();
        var coordinates = samples.SelectMany(set => set).Select(s => (s.X0, s.X1)).ToArray();
        Require(coordinates.Distinct().Count() == sets.Sum(s => s.Size), "Train, calibration, decision, validation and test are distinct sample streams.");
        Require(samples.Zip(sets).All(pair => pair.First.SequenceEqual(Experiment.Data(Seed, pair.Second.Domain, pair.Second.Size))),
            "Each sample stream is reproducible independently.");
        Require(new[] { 4, 5, 6, 7, 24 }.Select(d => new RandomStream(Seed, d).Uniform()).Distinct().Count() == 5,
            "Initialization and update domains are separate.");
        var checkpoints = Experiment.CreateCheckpoints(Seed, samples[0]).ToArray();
        foreach (var (warmup, model) in checkpoints)
        {
            var direct = Network.Create(Seed);
            direct.Train(samples[0], Experiment.Batches(Seed, 5, warmup), 16, 0.035);
            Require(model.ParameterCount == 24 && direct.Weights.SequenceEqual(model.Weights), $"Warmup {warmup} is an unchanged baseline prefix.");
        }
    }

    private static void ReproducibleExport()
    {
        var report = Experiment.Run();
        string json = JsonSerializer.Serialize(report, DuelJsonContext.Default.DuelReport);
        Require(json == JsonSerializer.Serialize(Experiment.Run(), DuelJsonContext.Default.DuelReport), "The full report is reproducible.");
        using var parsed = JsonDocument.Parse(json);
        var checkpoints = parsed.RootElement.GetProperty("checkpoints");
        Require(checkpoints.GetArrayLength() == 2, "Both checkpoints are exported.");
        foreach (var checkpoint in checkpoints.EnumerateArray())
        {
            var rows = checkpoint.GetProperty("seeds");
            Require(rows.EnumerateArray().Select(r => r.GetProperty("seed").GetInt32()).SequenceEqual(Experiment.Seeds), "All prespecified seeds are exported in order.");
            foreach (var row in rows.EnumerateArray())
            {
                var cost = row.GetProperty("duel").GetProperty("cost");
                bool passed = cost.GetProperty("handoff").GetProperty("passed").GetBoolean();
                Require(passed == (cost.GetProperty("expansionPilotMse").ValueKind == JsonValueKind.Number) &&
                    passed == (cost.GetProperty("operatorPilotMse").ValueKind == JsonValueKind.Number), "Both pilot scores are exported only for eligible handoffs.");
            }
        }
    }

    private static void Near(double actual, double expected, double tolerance, string message) =>
        Require(Math.Abs(actual - expected) <= tolerance, $"{message} Expected {expected:R}, got {actual:R}");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
