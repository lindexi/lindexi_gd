namespace MathGraph.RidgeMatchedCost;

internal static class SelfTests
{
    internal static void Run()
    {
        LegacyRidgeRegression();
        OrderedGraphAndQuadraticFork();
        ValidationRanking();
        FailedExpansionFallback();
        MatchedCostAndBatches();
        TestOutcomesDoNotChangeChoices();
        Console.WriteLine("Self-test passed: old ridge scalars, ordered topology, zero-start quad, branch independence, validation ties, failed handoff/fallback, cost and batch replay, and test isolation.");
    }

    private static void LegacyRidgeRegression()
    {
        // Scalars from the archived ridge/11 arms; no archived asset is read at runtime.
        var trial = Experiment.TrainAndLock(11);
        Near(trial.CheckpointValidationMse, 0.048505056113659045, "Legacy checkpoint");
        var observed = Experiment.Observe(trial, Experiment.Data(11, Experiment.TestDomain, Experiment.TestSize));
        var continued = observed.Candidates.Single(candidate => candidate.Label == Experiment.ShortContinue);
        Near(continued.TestMse, 0.04366462285422869, "Legacy short continue");
        var quad = observed.Candidates.Single(candidate => candidate.Label == new ActionLabel(Arm.Quad, "C"));
        Near(quad.ValidationMse, 0.038512149764766496, "Legacy quad validation");
        Near(quad.TestMse, 0.03966941269834913, "Legacy quad test");
        var expansion = observed.Candidates.Single(candidate => candidate.Label == new ActionLabel(Arm.Expand, "C"));
        Near(expansion.PortRmse?.Single(), 0.009297020183379376, "Legacy calibration");
        Near(expansion.ValidationMse, 0.0468583864135762, "Legacy expansion validation");
        Near(expansion.TestMse, 0.046569139642567745, "Legacy expansion test");
        var failed = observed.Candidates.Single(candidate => candidate.Label == new ActionLabel(Arm.Expand, "D"));
        Require(!failed.Eligible && failed.TaskUpdates == 0 && failed.ValidationMse is null && failed.TestMse is null &&
            failed.ActualCost == 59_136 && failed.HandoffCost == failed.ActualCost, "Failed handoff is retained and charged");
        Near(observed.AuxiliaryTestMse.RandomAllLeaves, (0.046569139642567745 + 2 * 0.04366462285422869) / 3,
            "Random choice weights failed leaves too");
        Require(trial.Costs == new PairCosts(1_466_909, 1_466_760, 149, 3595, 118_272), "Legacy seed cost ledger");
    }

    private static void OrderedGraphAndQuadraticFork()
    {
        const int seed = 131;
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var checkpoint = Experiment.CreateCheckpoint(seed, train);
        var before = checkpoint.Weights.ToArray();
        int[] batches = Experiment.Batches(seed, Experiment.TaskDomain, 1);
        foreach (string point in Experiment.Points)
        {
            var quad = checkpoint.Fork(point);
            Require(ReferenceEquals(quad.Graph, checkpoint.Graph) && quad.ParameterCount == 25 &&
                quad.Weights[..24].SequenceEqual(before) && quad.Weights[24] == 0, "Quad adds a single zero coefficient");
            Require(train.All(sample => BitConverter.DoubleToInt64Bits(quad.Predict(sample)) ==
                BitConverter.DoubleToInt64Bits(checkpoint.Predict(sample))), "Zero coefficients preserve predictions");
            quad.Train(train, batches, Experiment.BatchSize, 1, Experiment.Rate);
            Require(quad.Weights[24] != 0, "The quad coefficient learns immediately");

            var expanded = checkpoint.Expand(point, seed);
            Require(expanded.ParameterCount == 44 && expanded.Graph.Edges.Count == 15 && expanded.Graph.Leaves.Count == 9 &&
                expanded.Graph.Leaves.All(leaf => leaf.Id != point), "Five real children replace the parent");
            var expectedInputs = checkpoint.Graph.Edges.Where(edge => edge.To.Vertex == point)
                .OrderBy(edge => edge.To.Index).Select(edge => edge.From);
            Port[] actualInputs = [
                expanded.Graph.Edges.Single(edge => edge.To == new Port(point + "/A", 0)).From,
                expanded.Graph.Edges.Single(edge => edge.To == new Port(point + "/B", 0)).From];
            Require(expectedInputs.SequenceEqual(actualInputs), "Splice preserves input order");
            var outsideOutput = checkpoint.Graph.Edges.Single(edge => edge.From == new Port(point, 0)).To;
            Require(expanded.Graph.Edges.Single(edge => edge.To == outsideOutput).From == new Port(point + "/E", 0),
                "Splice preserves the output port");
        }
        Require(checkpoint.Weights.SequenceEqual(before), "Branches must not update the checkpoint");
    }

    private static void ValidationRanking()
    {
        CandidateScore[] scores = [Score(Arm.Expand, "E", 1), Score(Arm.Expand, "D", 1), Score(Arm.Expand, "C", 1),
            Score(Arm.Quad, "E", 1), Score(Arm.Quad, "D", 1), Score(Arm.Quad, "C", 1), Score(Arm.Continue, "root", 1)];
        var selection = Experiment.Select(scores);
        Require(selection == new Selection(Experiment.ShortContinue, new(Arm.Expand, "C"), false,
            new(Arm.Quad, "C"), new(Arm.Quad, "C")), "Validation ties use continue, quad, expand, ordinal leaf");
        scores[^1] = Score(Arm.Continue, "root", 2);
        Require(Experiment.Select(scores).Deployment == new ActionLabel(Arm.Quad, "C"), "Quad wins a tie with expansion");
        scores[0] = Score(Arm.Expand, "E", 0.5);
        Require(Experiment.Select(scores).Deployment == new ActionLabel(Arm.Expand, "E"), "Strictly better validation wins");
    }

    private static void FailedExpansionFallback()
    {
        CandidateScore[] scores = [Score(Arm.Continue, "root", 2), Score(Arm.Quad, "E", 1),
            .. Experiment.Points.Select(point => Score(Arm.Expand, point, null))];
        var selection = Experiment.Select(scores);
        Require(selection.ExpansionFellBack && selection.ExpansionOnly == Experiment.ShortContinue && selection.SameLeafQuad is null,
            "All rejected expansions fall back to short continue and have no same-leaf quad comparator");
        Require(selection.Deployment == new ActionLabel(Arm.Quad, "E"), "Deployment still compares quad when expansions fail");
        var rejected = scores.Where(score => score.Label.Arm == Arm.Expand)
            .Select(score => new CandidateResult(score.Label, false, 44, 0, 59_136, 59_136, [0.2], null, null)).ToArray();
        Require(Experiment.RandomAllLeavesMean(rejected, 0.25) == 0.25, "Uniform random expansion also falls back after failure");
    }

    private static void MatchedCostAndBatches()
    {
        const int seed = 131;
        var trial = Experiment.TrainAndLock(seed);
        var costs = trial.Costs;
        foreach (var branch in trial.Candidates)
        {
            var score = branch.Score;
            Require(score.ActualCost == score.HandoffCost + score.TaskUpdates * 17L * score.Parameters && score.ActualCost <= 270_000,
                "Charge all actual updates and handoff costs within the arm cap");
            Require(!score.Eligible || score.ActualCost + 17L * score.Parameters > 270_000, "No whole update may fit after an eligible arm stops");
        }
        Require(costs.EnumerationActual == trial.Candidates.Sum(branch => branch.Score.ActualCost) &&
            costs.MatchedActual == costs.MatchedUpdates * 408L && costs.Remainder == costs.EnumerationActual - costs.MatchedActual &&
            costs.Remainder is >= 0 and < 408, "Per-seed matched floor and remainder");
        int[] longBatches = Experiment.Batches(seed, Experiment.TaskDomain, costs.MatchedUpdates);
        int[] shortBatches = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        Require(longBatches.AsSpan(0, shortBatches.Length).SequenceEqual(shortBatches), "Domain-6 prefix is identical");
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var replay = Experiment.CreateCheckpoint(seed, train);
        replay.Train(train, longBatches, Experiment.BatchSize, costs.MatchedUpdates, Experiment.Rate);
        Require(trial.Matched.Model is { } matched && replay.Weights.SequenceEqual(matched.Weights),
            "Matched model replays from the untouched warmed checkpoint");
        var continued = trial.Candidates.Single(branch => branch.Score.Label == Experiment.ShortContinue);
        replay = Experiment.CreateCheckpoint(seed, train);
        replay.Train(train, shortBatches, Experiment.BatchSize, 661, Experiment.Rate);
        Require(continued.Model is { } shortModel && replay.Weights.SequenceEqual(shortModel.Weights), "Short branch is the same fresh prefix");
    }

    private static void TestOutcomesDoNotChangeChoices()
    {
        var trial = Experiment.TrainAndLock(137);
        var first = Experiment.Observe(trial, [new(0.1, -0.2, 0.3)]);
        var second = Experiment.Observe(trial, [new(0.1, -0.2, 1000)]);
        Require(first.DeploymentTestMse != second.DeploymentTestMse && first.Selection == second.Selection && first.Costs == second.Costs,
            "Changing test outcomes must not affect choices or costs");
    }

    private static CandidateScore Score(Arm arm, string point, double? validation) => new(new(arm, point), 0, 0, 0, 0, null, validation);

    private static void Near(double? value, double expected, string message) =>
        Require(value is double actual && Math.Abs(actual - expected) < 1e-12, $"{message}: expected {expected:R}, observed {value:R}");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
