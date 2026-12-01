using System.Text.Json;

namespace MathGraph.RidgePaidAbstention;

internal static class SelfTests
{
    private const int Seed = 719;

    internal static void Run()
    {
        ReferenceTopologyAndGradient();
        LegacyRidgeAnchors();
        PaidBranchesAndBatchContinuation();
        IndependentDomainsAndReport();
    }

    private static void ReferenceTopologyAndGradient()
    {
        Leaf[] rootLeaves = [new("A", 1, 2), new("B", 1, 2), new("C", 2, 1), new("D", 2, 1), new("E", 2, 1)];
        Edge[] rootEdges =
        [
            new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E", 0)), new(new("D", 0), new("E", 1)),
            new(new("S0", 0), new("A", 0)), new(new("S1", 0), new("B", 0)), new(new("E", 0), new("T", 0))
        ];
        Edge[] expandedBoundary =
        [
            .. rootEdges.Take(4), new(new("C", 0), new("E/A", 0)), new(new("D", 0), new("E/B", 0)),
            rootEdges[6], rootEdges[7], new(new("E/E", 0), new("T", 0))
        ];

        var root = Network.Create(Seed);
        var expanded = root.ExpandE(Seed);
        Require(root.Graph.Leaves.SequenceEqual(rootLeaves) && root.Graph.Edges.SequenceEqual(rootEdges), "Ordered root DAG.");
        Require(expanded.Graph.Leaves.SequenceEqual(rootLeaves.Take(4).Concat(rootLeaves.Select(l => l with { Id = "E/" + l.Id }))) &&
            expanded.Graph.Edges.SequenceEqual(expandedBoundary.Concat(rootEdges.Take(6).Select(e => new Edge(
                e.From with { Vertex = "E/" + e.From.Vertex }, e.To with { Vertex = "E/" + e.To.Vertex })))),
            "E is removed; all five children and six internal edges use ordered ports, with no bypass.");
        Require(root.ParameterCount == 24 && expanded.ParameterCount == 44 && expanded.Weights[..20].SequenceEqual(root.Weights[..20]),
            "Only the replaced leaf parameters change.");

        var stream = new RandomStream(Seed, 24);
        foreach (var leaf in rootLeaves)
        {
            var parameters = expanded.ParametersAt("E/" + leaf.Id);
            int p = 0;
            for (int o = 0; o < leaf.Outputs; o++)
            {
                for (int i = 0; i < leaf.Inputs; i++)
                    Require(parameters[p++] == 0.9 / Math.Sqrt(leaf.Inputs) * Draw(), "Independent child weight draw.");
                Require(parameters[p++] == 0.15 * Draw(), "Independent child bias draw.");
                Require(parameters[p++] == 0.25 * Draw(), "Independent child amplitude draw.");
            }
        }
        root.ParametersAt("E").Fill(10);
        Require(expanded.Weights.SequenceEqual(root.ExpandE(Seed).Weights), "Removed E cannot supply an initialization shortcut.");
        Require(!expanded.Weights[20..].SequenceEqual(root.ExpandE(Seed + 1).Weights[20..]), "Child initialization uses the seed.");
        root = Network.Create(Seed);

        var sample = new Sample(0.63, -0.27, 0);
        var trace = root.Trace("E", [sample]).Single();
        var local = expanded.ExtractChildren();
        Near(expanded.Predict(sample), local.PredictPorts(trace.Inputs).Single(), "Replacement consumes old E's ordered inputs");
        Near(root.Predict(sample), EvaluateTemplate(root.Weights, sample.X0, sample.X1), "Reference root prediction");
        Near(expanded.Predict(sample), EvaluateTemplate(expanded.Weights[20..], trace.Inputs[0], trace.Inputs[1]), "Reference E module prediction");
        foreach (var model in new[] { root, expanded })
        {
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
                Near(gradient[p], (plus - minus) / (2 * epsilon), $"Finite difference {model.ParameterCount}:{p}", 1e-8);
            }
        }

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

    private static void LegacyRidgeAnchors()
    {
        // FivePointPlacement's fixed-E anchors at the old warmup, not part of the new export.
        Check(409, true, 0.016012279886471213, 0.03188906433349406, 0.037323638914452874);
        Check(419, false, 0.10233526825467637, 0.0397044548035584, 0.038040584797336484);

        static void Check(int seed, bool passed, double rmse, double alwaysMse, double continueMse)
        {
            var locked = Experiment.TrainAndLock(seed, 128);
            var result = Experiment.Observe(locked, Experiment.Data(seed, 2, 192), Experiment.Data(seed, 3, 512));
            Require(result.HandoffPassed == passed, $"Legacy E handoff pass {seed}.");
            Near(result.PortRmse.Single(), rmse, $"Legacy E handoff RMSE {seed}");
            Near(result.AlwaysAttempt.TestMse, alwaysMse, $"Legacy always-attempt {seed}");
            Near(result.Continue.TestMse, continueMse, $"Legacy continue {seed}");
        }
    }

    private static void PaidBranchesAndBatchContinuation()
    {
        var checkpoint = Network.Create(Seed);
        checkpoint.Weights.Clear();
        checkpoint.ParametersAt("A")[0] = 1;
        checkpoint.ParametersAt("C")[0] = 1;
        checkpoint.ParametersAt("E")[0] = 1_000;
        double[] initial = checkpoint.Weights.ToArray();
        var train = Enumerable.Repeat(new Sample(0, 0, 0.4), 96).ToArray();
        var failCalibration = Enumerable.Repeat(new Sample(1, 0, 0.4), 96).ToArray();
        var batches = Experiment.Batches(Seed, 6, 661);
        var fail = Experiment.PrepareHandoff(Seed, checkpoint, train, failCalibration);
        var failed = Experiment.RunGate(checkpoint, fail, train, batches, []);
        var failedAlways = Experiment.AlwaysAttempt(checkpoint, fail, train, batches);
        var handoffCost = new HandoffCost(4_608, 128, 52_224, 2_304);
        Require(fail.Candidate is null && fail.PortRmse.Single() > 0.10 && fail.Cost == handoffCost && handoffCost.Total == 59_136,
            "Failed handoff is charged in full.");
        Require(failed.Decision == "handoffFailed" && failed.Deployment.Cost.Pilot is null && failed.Deployment.Cost == failedAlways.Cost,
            "Failed handoff has no pilot and falls back under the always-attempt ledger.");
        CheckRun(failed.Deployment, checkpoint, 24, 0, 516, 269_664, 336);
        Require(failedAlways.Model.Weights.SequenceEqual(failed.Deployment.Model.Weights), "Both paid fallbacks agree.");

        Require(checkpoint.Weights.SequenceEqual(initial), "Paid failure leaves the warmup checkpoint unchanged.");

        const int passingSeed = 409;
        train = Experiment.Data(passingSeed, 1, 96);
        checkpoint = Experiment.CreateCheckpoint(passingSeed, train, 128);
        initial = checkpoint.Weights.ToArray();
        batches = Experiment.Batches(passingSeed, 6, 661);
        var pass = Experiment.PrepareHandoff(passingSeed, checkpoint, train, Experiment.Data(passingSeed, 31, 96));
        var fitted = pass.Candidate ?? throw new InvalidOperationException("The pass fixture must fit.");
        Require(pass.PortRmse.Single() <= 0.10 && pass.Cost == handoffCost && fitted.Weights[..20].SequenceEqual(initial.AsSpan(0, 20)),
            "A passed handoff installs only fitted children.");
        CheckRun(Experiment.AlwaysAttempt(checkpoint, pass, train, batches), fitted, 44, 0, 281, 269_324, 676);

        var candidatePilot = fitted.Fork();
        var rootPilot = checkpoint.Fork();
        candidatePilot.Train(train, batches.AsSpan(0, 32 * 16), 16, 0.035);
        rootPilot.Train(train, batches.AsSpan(0, 203 * 16), 16, 0.035);
        var decision = Enumerable.Repeat(new Sample(0.05, -0.08, 0), 32).ToArray();
        RunDecision("keepExpansion", candidatePilot, fitted, 44, 32, 136, 269_800, 200);
        RunDecision("abstain", rootPilot, checkpoint, 24, 203, 249, 269_664, 336);
        RunDecision("abstain", null, checkpoint, 24, 203, 249, 269_664, 336);
        Require(checkpoint.Weights.SequenceEqual(initial), "No pilot or fallback may modify the warmup checkpoint.");

        void RunDecision(string expected, Network? target, Network start, int parameters, int offset, int updates, long total, long remainder)
        {
            // A large exactly representable label makes the two finite squared errors identical for the tie test.
            var labels = decision.Select(s => s with { Y = target?.Predict(s) ?? (1L << 60) }).ToArray();
            var gate = Experiment.RunGate(checkpoint, pass, train, batches, labels);
            var pilot = gate.Deployment.Cost.Pilot ?? throw new InvalidOperationException("A pass must run both pilots.");
            Require(gate.Decision == expected && (target is not null || pilot.CandidateDecisionMse == pilot.RootDecisionMse), "Strict decision, including ties.");
            Require(pilot.Candidate == new Segment(44, 0, 32, 748) && pilot.Root == new Segment(24, 0, 203, 408) &&
                pilot.EvaluationSamples == 32 && pilot.EvaluationCost == 2_176 && gate.Deployment.Cost.CommittedBeforeFollowup == 168_072,
                "Both pilots and their shared decision evaluation are charged.");
            Require(pilot.CandidateDecisionMse == Experiment.Mse(candidatePilot, labels) && pilot.RootDecisionMse == Experiment.Mse(rootPilot, labels),
                "Both pilots are scored on the same labeled samples, before further training.");
            CheckRun(gate.Deployment, start, parameters, offset, updates, total, remainder);
        }

        void CheckRun(Experiment.Snapshot actual, Network start, int parameters, int offset, int updates, long total, long remainder)
        {
            var cost = actual.Cost;
            Require(cost.Limit == 270_000 && cost.Followup == new Segment(parameters, offset, updates, 17 * parameters) &&
                cost.ActualCost == total && cost.Remainder == remainder && cost.DeployedTaskUpdates == offset + updates,
                "Expected budget, update count, and first followup batch.");
            var expected = start.Fork();
            expected.Train(train, batches.AsSpan(0, (offset + updates) * 16), 16, 0.035);
            Require(actual.Model.Weights.SequenceEqual(expected.Weights), "Segmented training matches one-shot training without replay or reset.");
        }
    }

    private static void IndependentDomainsAndReport()
    {
        var streams = new[] { new DataStream(1, 96), new(31, 96), new(32, 32), new(2, 192), new(3, 512) };
        var data = streams.Select(s => Experiment.Data(Seed, s.Domain, s.Samples)).ToArray();
        Require(data.SelectMany(samples => samples).Select(s => (s.X0, s.X1)).Distinct().Count() == 928,
            "Training, calibration, decision, diagnostic and test data use disjoint inputs.");
        var config = new Configuration();
        Require(streams.SequenceEqual(new[] { config.Train, config.Calibration, config.StructureDecision, config.DiagnosticValidation, config.Test }),
            "The report exposes the agreed domain and sample counts.");

        var warmBatches = Experiment.Batches(Seed, 5, 256);
        var path = Experiment.CreateCheckpoint(Seed, data[0], 64);
        Require(path.ParameterCount == 24, "The earlier checkpoint is a root graph.");
        path.Train(data[0], warmBatches.AsSpan(64 * 16), 16, 0.035);
        var late = Experiment.CreateCheckpoint(Seed, data[0], 256);
        Require(late.ParameterCount == 24 && path.Weights.SequenceEqual(late.Weights), "Both checkpoints are prefixes of the same unexpanded trajectory.");
        Require(!warmBatches.AsSpan(0, 64 * 16).SequenceEqual(Experiment.Batches(Seed, 6, 64)), "Task batches do not use the warmup stream.");

        var trial = Experiment.TrainAndLock(Seed, 64);
        double[] gateWeights = trial.Gate.Deployment.Model.Weights.ToArray();
        var row = Experiment.Observe(trial, data[3], data[4]);
        var swapped = Experiment.Observe(trial, data[4], data[3]);
        Require(row.GateDecision == swapped.GateDecision && row.Gate.Cost == swapped.Gate.Cost && row.Gate.TestMse == swapped.Gate.ValidationMse &&
            row.Gate.ValidationMse == swapped.Gate.TestMse && trial.Gate.Deployment.Model.Weights.SequenceEqual(gateWeights),
            "Changing holdouts changes diagnostics, not training, selection, or cost.");
        Require(row.Continue.Cost.Followup == new Segment(24, 0, 661, 408) && row.Continue.Cost.ActualCost == 269_688 &&
            row.Continue.Cost.Remainder == 312 && row.Continue.Cost.Pilot is null && row.Continue.Cost.Handoff is null,
            "The continue arm spends only on checkpoint continuation.");
        var pilot = row.Gate.Cost.Pilot ?? throw new InvalidOperationException("The decision-domain fixture must run both pilots.");
        var fitted = trial.Handoff.Candidate ?? throw new InvalidOperationException("A pilot requires a fitted model.");
        var batches = Experiment.Batches(Seed, 6, 203);
        var candidate = fitted.Fork();
        var root = Experiment.CreateCheckpoint(Seed, data[0], 64);
        candidate.Train(data[0], batches.AsSpan(0, 32 * 16), 16, 0.035);
        root.Train(data[0], batches, 16, 0.035);
        Require(pilot.CandidateDecisionMse == Experiment.Mse(candidate, data[2]) && pilot.RootDecisionMse == Experiment.Mse(root, data[2]),
            "The locked decision specifically uses domain 32.");

        var report = new AbstentionReport(config, [CheckpointReport.Create(64, [row])]);
        var context = AbstentionJsonContext.Default.AbstentionReport;
        var parsed = JsonSerializer.Deserialize(JsonSerializer.Serialize(report, context), context);
        var parsedCheckpoint = parsed?.Checkpoints.Single() ?? throw new InvalidOperationException("JSON checkpoint is missing.");
        Require(parsedCheckpoint.Seeds.Single().Gate == row.Gate && parsedCheckpoint.Test.Paired.GateMinusContinue.MeanDifference == row.Gate.TestMse - row.Continue.TestMse,
            "JSON round-trip preserves the cost, metrics, and paired summary.");
        Require(Comparison.Measure([-4, 0, 2, 6]) == new Comparison(4, 1, 1, 1, 1, 2), "Paired aggregation counts exact ties and uses paired differences.");
    }

    private static void Near(double actual, double expected, string message, double tolerance = 1e-12) =>
        Require(Math.Abs(actual - expected) <= tolerance, $"{message}: expected {expected:R}, got {actual:R}.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
