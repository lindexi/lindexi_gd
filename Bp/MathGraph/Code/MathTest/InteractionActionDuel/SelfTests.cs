using System.Text.Json;
using static MathGraph.InteractionActionDuel.Experiment;

namespace MathGraph.InteractionActionDuel;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedActions();
        OperatorGradient();
        LegacyAnchors();
        DataAndCheckpoints();
        PaidFailure();
        QualifiedDuel(selectExpansion: true);
        QualifiedDuel(selectExpansion: false);
        PilotTie();
        ReportAccounting();
    }

    private static void OrderedActions()
    {
        var root = Network.Create(719);
        Edge[] links = [new(new("A", 0), new("C", 0)), new(new("A", 1), new("D", 0)),
            new(new("B", 0), new("C", 1)), new(new("B", 1), new("D", 1)),
            new(new("C", 0), new("E", 0)), new(new("D", 0), new("E", 1))];
        Check(root.Graph.Edges.Take(6).SequenceEqual(links) && root.Graph.Leaves[^1] == new Leaf("E", 2, 1), "Ordered root and E ports");
        var module = FivePointGraph.Template("E/");
        var expanded = root.ExpandE(719, module);
        Check(root.ParameterCount == 24 && expanded.ParameterCount == 44 && expanded.Graph.Edges.Count == 15, "Topology size");
        Check(expanded.Graph.Leaves.Select(l => l.Id).SequenceEqual(["A", "B", "C", "D", "E/A", "E/B", "E/C", "E/D", "E/E"]), "No retained E");
        Check(expanded.Graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            expanded.Graph.Edges.Contains(new(new("D", 0), new("E/B", 0))) &&
            expanded.Graph.Edges.Contains(new(new("E/E", 0), new("T", 0))) &&
            expanded.Graph.Edges.Skip(9).SequenceEqual(links.Select(edge => new Edge(
                edge.From with { Vertex = "E/" + edge.From.Vertex }, edge.To with { Vertex = "E/" + edge.To.Vertex }))), "Ordered replacement edges");
        Check(root.Weights[..20].SequenceEqual(expanded.Weights[..20]), "Preserved non-E weights");
        root.ParametersAt("E").Fill(10);
        Check(expanded.Weights.SequenceEqual(root.ExpandE(719, module).Weights) &&
            !expanded.ParametersAt("E/A").SequenceEqual(expanded.ParametersAt("E/B")), "Children are not initialized from E or each other");
        var local = expanded.ExtractChildren(module);
        var sample = new Sample(0.31, -0.42, 0);
        Check(local.PredictPorts(root.TraceE([sample])[0].Inputs)[0] == expanded.Predict(sample), "Local and task boundaries agree");
    }

    private static void OperatorGradient()
    {
        var root = Network.Create(719);
        var model = root.WithLocalInteraction();
        var sample = new Sample(0.63, -0.27, -0.4);
        double baseline = root.Predict(sample);
        Check(model.ParameterCount == 25 && model.Graph == root.Graph && model.ParametersAt("E")[^1] == 0 &&
            model.Weights[..24].SequenceEqual(root.Weights) && model.Predict(sample) == baseline, "Only E gains a zero coefficient");
        model.ParametersAt("E")[^1] = 0.7;
        var inputs = root.TraceE([sample])[0].Inputs;
        Near(model.Predict(sample), baseline + 0.7 * inputs[0] * inputs[1], "Uses local inputs");

        const double h = 1e-6;
        var expected = new List<double>();
        foreach (var leaf in model.Graph.Leaves)
        {
            var weights = model.ParametersAt(leaf.Id);
            for (int i = 0; i < weights.Length; i++)
            {
                double original = weights[i];
                weights[i] = original + h;
                double above = Mse(model, [sample]);
                weights[i] = original - h;
                double below = Mse(model, [sample]);
                weights[i] = original;
                expected.Add((above - below) / (2 * h));
            }
        }
        var before = model.Weights.ToArray();
        Check(Math.Sqrt(expected.Sum(g => g * g)) < Clip, "Gradient fixture is unclipped");
        model.Train([sample], new int[BatchSize], 1);
        for (int i = 0; i < expected.Count; i++)
            Near((before[i] - model.Weights[i]) / Rate, expected[i], $"Full gradient parameter {i}", 1e-8);
    }

    private static void LegacyAnchors()
    {
        // 64-step anchors from the previous InteractionPaidAbstention report.
        CheckAnchor(719, 0.29980889514728565, false, 0.18033181151343258, 0.03181771671704676, 0.1852787443983594);
        CheckAnchor(727, 0.006441005117140745, true, 0.20013096918702003, 0.19278091610195772, 0.38551566764488093);

        static void CheckAnchor(int seed, double rmse, bool qualified, double rootTest, double operatorTest, double expansionTest)
        {
            var (train, checkpoint, handoff, batches) = Fixture(seed);
            var continued = checkpoint.Fork();
            continued.Train(train, batches, 661);
            var changed = checkpoint.WithLocalInteraction();
            changed.Train(train, batches, 635);
            var fixedExpansion = TryFixedExpansion(checkpoint, handoff, train, batches);
            var test = Data(seed, 3, 512);
            Check((handoff.Candidate is not null) == qualified, "Legacy handoff eligibility");
            Near(handoff.PortRmse, rmse, "Legacy handoff RMSE");
            Near(Mse(continued, test), rootTest, "Legacy continued test");
            Near(Mse(changed, test), operatorTest, "Legacy fixed operator test");
            Near(Mse(fixedExpansion.Model, test), expansionTest, "Legacy fixed expansion test (including fallback)");
        }
    }

    private static void DataAndCheckpoints()
    {
        const int seed = 1163;
        var config = new Configuration();
        DataStream[] streams = [config.Train, config.Handoff, config.Decision, config.Validation, config.Test];
        Check(streams.SequenceEqual([new(1, 96), new(31, 96), new(32, 32), new(2, 192), new(3, 512)]), "Exact data domains and sizes");
        Check(new[] { RootInitializationDomain, WarmupDomain, TaskDomain, LocalDomain, ReplacementInitializationDomain }
            .SequenceEqual([4, 5, 6, 7, 24]), "Exact initialization and batch domains");
        var samples = streams.Select(s => Data(seed, s.Domain, s.Samples)).ToArray();
        Check(samples.SelectMany(x => x).Select(s => (s.X0, s.X1)).Distinct().Count() == samples.Sum(x => x.Length), "Disjoint samples");
        Check(samples[0].SequenceEqual(Data(seed, 1, 96)), "Reproducible training data");
        var checkpoints = CreateCheckpoints(seed, samples[0]);
        Check(checkpoints.Select(x => x.Step).SequenceEqual([64, 256]), "Checkpoint steps");
        foreach (var checkpoint in checkpoints)
        {
            var whole = Network.Create(seed);
            whole.Train(samples[0], Batches(seed, 5, checkpoint.Step), checkpoint.Step);
            Check(whole.Weights.SequenceEqual(checkpoint.Model.Weights), "Warmup is a shared domain-5 prefix of the original graph");
        }
        var task = Batches(seed, 6, 661);
        Check(task.AsSpan(0, 195 * 16).SequenceEqual(Batches(seed, 6, 195)) &&
            !task.AsSpan(0, 32 * 16).SequenceEqual(Batches(seed, 5, 32)), "Shared task prefix independent of warmup");
    }

    private static void PaidFailure()
    {
        var (train, root, failed, batches) = Fixture(719);
        Check(failed.Candidate is null && failed.Cost == new HandoffCost(4608, 128, 52224, 2304), "Failed handoff has all fees");
        var duel = RunDuel(root, failed, train, batches, () => throw new InvalidOperationException("Failure must not load decision samples"));
        Check(duel.Decision == Decision.HandoffFailedForcedOperator && duel.ExpansionMse is null && duel.OperatorMse is null &&
            duel.Winner.Deployment == Deployment.LocalOperator && duel.Winner.Cost.Pilot is null, "Failure forces local operator without comparison");
        Check(duel.Winner.Cost.Followup == new Segment(25, 0, 496, 425) && duel.Winner.Cost.Remainder == 64, "Forced operator is paid from remaining budget");
        var fixedExpansion = TryFixedExpansion(root, failed, train, batches);
        Check(fixedExpansion.Deployment == Deployment.Root && fixedExpansion.Cost.Followup == new Segment(24, 0, 516, 408) &&
            fixedExpansion.Cost.Remainder == 336, "Fixed expansion instead pays for root fallback");
        var expected = root.WithLocalInteraction();
        expected.Train(train, batches, 496);
        Check(expected.Weights.SequenceEqual(duel.Winner.Model.Weights), "Failure trains from warmup root with c=0 on the task prefix");
    }

    private static void QualifiedDuel(bool selectExpansion)
    {
        const int seed = 727;
        var (train, root, handoff, batches) = Fixture(seed);
        var fitted = handoff.Candidate ?? throw new InvalidOperationException("Missing qualified fixture");
        var rootWeights = root.Weights.ToArray();
        var fittedWeights = fitted.Weights.ToArray();
        var independentExpansion = fitted.Fork();
        var independentOperator = root.WithLocalInteraction();
        independentExpansion.Train(train, batches, 32);
        independentOperator.Train(train, batches, 195);
        var preferred = selectExpansion ? independentExpansion : independentOperator;
        var decisionData = Data(seed, 32, 32).Select(s => s with { Y = preferred.Predict(s) }).ToArray();
        int reads = 0;
        var duel = RunDuel(root, handoff, train, batches, () => { reads++; return decisionData; });
        Check(reads == 1 && duel.ExpansionMse == Mse(independentExpansion, decisionData) &&
            duel.OperatorMse == Mse(independentOperator, decisionData), "Both real pilots use their independent task prefix and the same decision set");
        var cost = duel.Winner.Cost;
        Check(cost.Handoff == new HandoffCost(4608, 128, 52224, 2304) &&
            cost.Pilot == new PilotCost(83072, new(44, 0, 32, 748), new(25, 0, 195, 425), 32, 1408, 800) &&
            cost.ExpansionPilotCostIncludingHandoff == 83072 && cost.ExpansionPilotRemainder == 0 && cost.OperatorPilotRemainder == 197 &&
            cost.CommittedBeforeFollowup == 168155 && cost.BudgetBeforeFollowup == 101845, "Both pilots and both decision evaluations are charged");
        Check(duel.Decision == (selectExpansion ? Decision.QualifiedSelectedExpansion : Decision.QualifiedSelectedOperator) &&
            (selectExpansion ? duel.ExpansionMse < duel.OperatorMse : duel.OperatorMse < duel.ExpansionMse), "Strict winner selected");
        Check(cost.Followup == (selectExpansion ? new Segment(44, 32, 136, 748) : new Segment(25, 195, 239, 425)) &&
            cost.Remainder == (selectExpansion ? 117 : 270), "Exact continuation offset, update count and remainder");
        var whole = selectExpansion ? fitted.Fork() : root.WithLocalInteraction();
        whole.Train(train, batches, selectExpansion ? 168 : 434);
        Check(whole.Weights.SequenceEqual(duel.Winner.Model.Weights), "Split training equals one-shot task prefix");
        var fixedExpansion = TryFixedExpansion(root, handoff, train, batches);
        Check(fixedExpansion.Cost.Followup == new Segment(44, 0, 281, 748) && fixedExpansion.Cost.Remainder == 676 &&
            root.Weights.SequenceEqual(rootWeights) && fitted.Weights.SequenceEqual(fittedWeights), "Fixed and duel candidates cannot mutate their starting models");
    }

    private static void PilotTie()
    {
        var (train, root, handoff, batches) = Fixture(727);
        var candidate = handoff.Candidate ?? throw new InvalidOperationException("Missing qualified fixture");
        foreach (var leaf in root.Graph.Leaves) root.ParametersAt(leaf.Id).Clear();
        foreach (var leaf in candidate.Graph.Leaves) candidate.ParametersAt(leaf.Id).Clear();
        var zeros = train.Select(s => s with { Y = 0 }).ToArray();
        var duel = RunDuel(root, handoff, zeros, batches, () => Data(727, 32, 32).Select(s => s with { Y = 0 }).ToArray());
        Check(duel is { Decision: Decision.QualifiedSelectedOperator, ExpansionMse: 0, OperatorMse: 0 } &&
            duel.Winner.Cost.Followup == new Segment(25, 195, 239, 425), "Exact pilot tie chooses the already-trained operator");
        Check(FixedActionDiagnostic.Create(1, 1, Deployment.LocalOperator) == new FixedActionDiagnostic(FixedActionWinner.Tie, null), "Fixed test ties are separate diagnostics");
    }

    private static void ReportAccounting()
    {
        int[] expectedSeeds = [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279];
        var type = DuelJsonContext.Default.DuelReport;
        var report = Experiment.Run();
        var json = JsonSerializer.Serialize(report, type);
        var read = JsonSerializer.Deserialize(json, type) ?? throw new InvalidOperationException("Missing report");
        Check(JsonSerializer.Serialize(read, type) == json && JsonSerializer.Serialize(Experiment.Run(), type) == json, "JSON round trip and exact reproducibility");
        Check(read.Checkpoints.Select(c => c.WarmupUpdates).SequenceEqual([64, 256]), "Both checkpoints reported");
        var holdoutReads = new List<(int Seed, int Domain, int Count)>();
        var changed = Experiment.Run((seed, domain, count) =>
        {
            holdoutReads.Add((seed, domain, count));
            return Data(seed, domain, count).Select(s => s with { Y = s.Y + 100 }).ToArray();
        });
        Check(holdoutReads.SequenceEqual(expectedSeeds.SelectMany(seed => new[] { (seed, 2, 192), (seed, 3, 512) })), "Final holdouts loaded once per seed from the locked domains");

        foreach (var (checkpoint, shifted) in read.Checkpoints.Zip(changed.Checkpoints))
        {
            Check(checkpoint.Seeds.Select(r => r.Seed).SequenceEqual(expectedSeeds), "Every preregistered seed reported");
            Check(checkpoint.Selections.Qualified + checkpoint.Selections.HandoffFailedForcedOperator == 16 &&
                checkpoint.Selections.QualifiedSelectedOperator + checkpoint.Selections.QualifiedSelectedExpansion == checkpoint.Selections.Qualified, "Separate branch counts");
            var agreement = checkpoint.PostHocTestAgreement;
            Check(agreement.Qualified == checkpoint.Selections.Qualified && agreement.Matches + agreement.Mismatches + agreement.FullBudgetTestTies == agreement.Qualified, "Qualified-only agreement counts");
            foreach (var (row, altered) in checkpoint.Seeds.Zip(shifted.Seeds))
            {
                Check(row.HandoffPassed == (row.PortRmse <= 0.10) && row.HandoffPassed == (row.Duel.Cost.Pilot is not null) &&
                    row.HandoffPassed == (row.ExpansionPilotMse is not null) && row.HandoffPassed == (row.OperatorPilotMse is not null) &&
                    row.HandoffPassed == (row.PostHocFixedActions is not null), "No pilot or hindsight comparison on failure");
                Check(row.Continue.Cost.Followup.Updates == 661 && row.FixedOperator.Cost.Followup.Updates == 635 &&
                    row.FixedExpansion.Cost.Followup.Updates == (row.HandoffPassed ? 281 : 516), "Exact baseline updates");
                Check(row.PortRmse == altered.PortRmse && row.DuelDecision == altered.DuelDecision &&
                    row.ExpansionPilotMse == altered.ExpansionPilotMse && row.OperatorPilotMse == altered.OperatorPilotMse, "Final labels cannot affect qualification or pilots");
                foreach (var (arm, alteredArm) in Arms(row).Zip(Arms(altered)))
                {
                    Check(arm.Cost.Limit == 270000 && arm.Cost.Remainder >= 0 && arm.Cost.Remainder < arm.Cost.Followup.UnitCost, "Whole-update budget for every strategy");
                    Check(arm.Deployment == alteredArm.Deployment && arm.Cost == alteredArm.Cost &&
                        double.IsFinite(arm.TestMse) && double.IsFinite(arm.ValidationMse) &&
                        arm.TestMse != alteredArm.TestMse && arm.ValidationMse != alteredArm.ValidationMse, "Only final metrics change with altered holdouts");
                }
            }
        }
        Check(Comparison.Create([-3.0, -1.0, 0.0, 8.0]) == new Comparison(4, 1, -0.5, 2, 1, 1), "Paired mean, median and W/T/L");

        static Outcome[] Arms(SeedResult row) => [row.Continue, row.FixedOperator, row.FixedExpansion, row.Duel];
    }

    private static (Sample[] Train, Network Root, Handoff Handoff, int[] Batches) Fixture(int seed)
    {
        var train = Data(seed, 1, 96);
        var root = CreateCheckpoints(seed, train)[0].Model;
        return (train, root, PrepareHandoff(seed, root, train, Data(seed, 31, 96)), Batches(seed, 6, 661));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(double actual, double expected, string message, double tolerance = 1e-10) =>
        Check(Math.Abs(expected - actual) <= tolerance, FormattableString.Invariant($"{message}: expected {expected:R}, got {actual:R}"));
}
