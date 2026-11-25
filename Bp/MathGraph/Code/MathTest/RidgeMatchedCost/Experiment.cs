namespace MathGraph.RidgeMatchedCost;

internal enum Arm { Continue, Quad, Expand, MatchedContinue }

internal sealed record ActionLabel(Arm Arm, string Point);
internal sealed record CandidateScore(ActionLabel Label, int Parameters, int TaskUpdates, long HandoffCost,
    long ActualCost, double[]? PortRmse, double? ValidationMse)
{
    internal bool Eligible => ValidationMse.HasValue;
}

internal sealed record Selection(ActionLabel Deployment, ActionLabel ExpansionOnly, bool ExpansionFellBack,
    ActionLabel? SameLeafQuad, ActionLabel BestQuad);

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int CalibrationSize = 96;
    internal const int Warmup = 128;
    internal const int LocalUpdates = 128;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const double Clip = 3;
    internal const double PortThreshold = 0.10;
    internal const long Budget = 270_000;
    internal const int RootParameters = 24;
    internal const int TrainDomain = 1;
    internal const int ValidationDomain = 2;
    internal const int TestDomain = 3;
    internal const int CalibrationDomain = 4;
    internal const int WarmupDomain = 5;
    internal const int TaskDomain = 6;
    internal const int LocalDomain = 7;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [131, 137, 139, 149, 151, 157, 163, 167, 173, 179, 181, 191, 193, 197, 199, 211]);
    internal static IReadOnlyList<string> Points { get; } = Array.AsReadOnly<string>(["C", "D", "E"]);
    internal static ActionLabel ShortContinue { get; } = new(Arm.Continue, "root");

    internal sealed record Snapshot(CandidateScore Score, Network? Model);
    internal sealed record LockedTrial(int Seed, double CheckpointValidationMse, Snapshot[] Candidates,
        Selection Selection, Snapshot Matched, PairCosts Costs);

    internal static PairResult[] Run()
    {
        var trials = Seeds.Select(TrainAndLock).ToArray();
        // Only after all validation decisions and training lengths are locked is domain 3 opened.
        return trials.Select(trial => Observe(trial, Data(trial.Seed, TestDomain, TestSize))).ToArray();
    }

    internal static LockedTrial TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var validation = Data(seed, ValidationDomain, ValidationSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var checkpoint = CreateCheckpoint(seed, train);
        double checkpointMse = Mse(checkpoint, validation);
        int branches = 1 + 2 * Points.Count;
        var taskBatches = Batches(seed, TaskDomain, Updates(branches * Budget, RootParameters));
        var localBatches = Batches(seed, LocalDomain, LocalUpdates);

        var continued = TrainBranch(ShortContinue, checkpoint.Fork(), train, validation, taskBatches);
        var quadratics = Points.Select(point => TrainBranch(new(Arm.Quad, point), checkpoint.Fork(point),
            train, validation, taskBatches)).ToArray();
        var expansions = Points.Select(point => TryExpand(seed, checkpoint.Graph.Leaves.Single(leaf => leaf.Id == point),
            checkpoint, train, validation, calibration, localBatches, taskBatches)).ToArray();
        Snapshot[] candidates = [continued, .. quadratics, .. expansions];
        var selection = Select(candidates.Select(candidate => candidate.Score));

        long enumerationActual = candidates.Sum(candidate => candidate.Score.ActualCost);
        var matched = TrainBranch(new(Arm.MatchedContinue, "root"), checkpoint.Fork(), train, validation,
            taskBatches, budget: enumerationActual);
        var costs = new PairCosts(enumerationActual, matched.Score.ActualCost,
            enumerationActual - matched.Score.ActualCost, matched.Score.TaskUpdates,
            expansions.Where(candidate => !candidate.Score.Eligible).Sum(candidate => candidate.Score.HandoffCost));
        return new(seed, checkpointMse, candidates, selection, matched, costs);
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    private static Snapshot TryExpand(int seed, Leaf leaf, Network checkpoint, Sample[] train, Sample[] validation,
        Sample[] calibration, int[] localBatches, int[] taskBatches)
    {
        var expanded = checkpoint.Expand(leaf.Id, seed);
        var local = expanded.ExtractChildren(leaf);
        var trainTrace = checkpoint.Trace(leaf.Id, train);
        var calibrationTrace = checkpoint.Trace(leaf.Id, calibration);
        local.TrainLocal(trainTrace, localBatches, BatchSize, LocalUpdates, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace, leaf.Outputs);
        long handoffCost = (train.Length + calibration.Length) * (long)checkpoint.ParameterCount +
            LocalUpdates * UpdateCost(local.ParameterCount) + calibration.Length * (long)local.ParameterCount;
        var label = new ActionLabel(Arm.Expand, leaf.Id);
        if (!portRmse.All(rmse => rmse <= PortThreshold))
            return new(new(label, expanded.ParameterCount, 0, handoffCost, handoffCost, portRmse, null), null);

        expanded.InstallChildren(local);
        return TrainBranch(label, expanded, train, validation, taskBatches, handoffCost, portRmse);
    }

    private static Snapshot TrainBranch(ActionLabel label, Network model, Sample[] train, Sample[] validation,
        int[] taskBatches, long handoffCost = 0, double[]? portRmse = null, long budget = Budget)
    {
        int updates = Updates(budget - handoffCost, model.ParameterCount);
        model.Train(train, taskBatches, BatchSize, updates, Rate);
        return new(new(label, model.ParameterCount, updates, handoffCost,
            handoffCost + updates * UpdateCost(model.ParameterCount), portRmse, Mse(model, validation)), model);
    }

    internal static Selection Select(IEnumerable<CandidateScore> scores)
    {
        var ranked = scores.Where(score => score.Eligible)
            .OrderBy(score => score.ValidationMse)
            .ThenBy(score => score.Label.Arm)
            .ThenBy(score => score.Label.Point, StringComparer.Ordinal)
            .ToArray();
        var expansion = ranked.FirstOrDefault(score => score.Label.Arm == Arm.Expand);
        var bestQuad = ranked.First(score => score.Label.Arm == Arm.Quad);
        return new(ranked[0].Label, expansion?.Label ?? ShortContinue, expansion is null,
            expansion is null ? null : new(Arm.Quad, expansion.Label.Point), bestQuad.Label);
    }

    internal static PairResult Observe(LockedTrial trial, Sample[] test)
    {
        var candidates = trial.Candidates.Select(Evaluate).ToArray();
        var matched = Evaluate(trial.Matched);
        var byLabel = candidates.ToDictionary(candidate => candidate.Label);
        var selection = trial.Selection;
        double shortTest = Score(ShortContinue);
        double expansionTest = Score(selection.ExpansionOnly);
        double randomAll = RandomAllLeavesMean(candidates, shortTest);
        double? sameLeaf = selection.SameLeafQuad is { } label ? Score(label) : null;
        double bestQuad = Score(selection.BestQuad);
        double deployment = Score(selection.Deployment);
        double matchedTest = matched.TestMse.GetValueOrDefault();
        var auxiliary = new AuxiliaryTestMse(expansionTest, randomAll, sameLeaf, shortTest, bestQuad);
        var differences = new TestDifferences(deployment - matchedTest, deployment - shortTest, expansionTest - randomAll,
            expansionTest - sameLeaf, expansionTest - shortTest, expansionTest - bestQuad);
        return new(trial.Seed, trial.CheckpointValidationMse, selection, trial.Costs, candidates, matched,
            deployment, auxiliary, differences);

        double Score(ActionLabel action) => byLabel[action].TestMse ?? throw new InvalidOperationException();

        CandidateResult Evaluate(Snapshot snapshot) => new(snapshot.Score.Label, snapshot.Score.Eligible,
            snapshot.Score.Parameters, snapshot.Score.TaskUpdates, snapshot.Score.HandoffCost, snapshot.Score.ActualCost,
            snapshot.Score.PortRmse, snapshot.Score.ValidationMse, snapshot.Model is { } model ? Mse(model, test) : null);
    }

    internal static double RandomAllLeavesMean(CandidateResult[] candidates, double shortTest) => candidates
        .Where(candidate => candidate.Label.Arm == Arm.Expand).Average(candidate => candidate.TestMse ?? shortTest);

    private static double[] PortRmse(Network local, LeafTrace[] calibration, int outputs)
    {
        var sum = new double[outputs];
        foreach (var trace in calibration)
        {
            var predicted = local.PredictPorts(trace.Inputs);
            for (int o = 0; o < outputs; o++) sum[o] += Square(predicted[o] - trace.Outputs[o]);
        }
        return sum.Select(s => Math.Sqrt(s / calibration.Length)).ToArray();
    }

    internal static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
    private static int Updates(long budget, int parameters) => checked((int)(budget / UpdateCost(parameters)));
    private static double Square(double value) => value * value;
    internal static double Mse(Network model, Sample[] samples) => samples.Select(s => Square(model.Predict(s) - s.Y)).Average();

    internal static int[] Batches(int seed, int domain, int updates)
    {
        var stream = new RandomStream(seed, domain);
        return Enumerable.Range(0, updates * BatchSize).Select(_ => stream.Index(TrainSize)).ToArray();
    }

    internal static Sample[] Data(int seed, int domain, int count)
    {
        var random = new RandomStream(seed, domain);
        return Enumerable.Range(0, count).Select(_ =>
        {
            double x0 = 2 * random.Uniform() - 1;
            double x1 = 2 * random.Uniform() - 1;
            double linear = 0.25 + 0.65 * x0 - 0.35 * x1;
            double y = linear + 0.65 * Math.Tanh(4 * x0 - 2 * x1) - 0.4 * Math.Tanh(3 * x1 + x0);
            return new Sample(x0, x1, y);
        }).ToArray();
    }
}
