namespace MathGraph.ForwardSingleProposal;

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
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
    internal const int ProposalDomain = 30;
    internal const string FixedPoint = "E";
    internal const long ProposalCost = 0;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [223, 227, 229, 233, 239, 241, 251, 257, 263, 269, 271, 277, 281, 283, 293, 307]);
    internal static IReadOnlyList<string> Points { get; } = Array.AsReadOnly<string>(["C", "D", "E"]);

    internal sealed record Snapshot(Network Model, TrainingCost Cost);
    internal sealed record Attempt(string Point, double[] PortRmse, bool Passed, HandoffCost Handoff, Snapshot Deployment);
    internal sealed record LockedTrial(int Seed, Network Checkpoint, Attempt FixedE, Attempt Random,
        Snapshot MatchedFixedE, Snapshot MatchedRandom, Snapshot FullBudgetContinue);

    internal static PairResult[] Run()
    {
        var trials = Seeds.Select(TrainAndLock).ToArray();
        // Holdout samples are generated only after every deployment and training length is locked.
        return trials.Select(trial => Observe(trial, Data(trial.Seed, ValidationDomain, ValidationSize),
            Data(trial.Seed, TestDomain, TestSize))).ToArray();
    }

    internal static string DrawPoint(int seed) => Points[new RandomStream(seed, ProposalDomain).Index(Points.Count)];

    internal static LockedTrial TrainAndLock(int seed)
    {
        string randomPoint = DrawPoint(seed);
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var checkpoint = CreateCheckpoint(seed, train);
        var localBatches = Batches(seed, LocalDomain, LocalUpdates);
        var taskBatches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));

        var fixedE = TryExpand(seed, FixedPoint, checkpoint, train, calibration, localBatches, taskBatches);
        var random = TryExpand(seed, randomPoint, checkpoint, train, calibration, localBatches, taskBatches);
        var matchedFixed = Continue(checkpoint, train, taskBatches, fixedE.Deployment.Cost.ActualCost);
        var matchedRandom = Continue(checkpoint, train, taskBatches, random.Deployment.Cost.ActualCost);
        var full = Continue(checkpoint, train, taskBatches, Budget);
        return new(seed, checkpoint, fixedE, random, matchedFixed, matchedRandom, full);
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static Attempt TryExpand(int seed, string point, Network checkpoint, Sample[] train,
        Sample[] calibration, int[] localBatches, int[] taskBatches)
    {
        var leaf = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == point);
        var expanded = checkpoint.Expand(leaf.Id, seed);
        var local = expanded.ExtractChildren(leaf);
        var trainTrace = checkpoint.Trace(leaf.Id, train);
        var calibrationTrace = checkpoint.Trace(leaf.Id, calibration);
        local.TrainLocal(trainTrace, localBatches, BatchSize, LocalUpdates, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace, leaf.Outputs);
        var handoff = new HandoffCost((train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount);
        bool passed = portRmse.All(rmse => rmse <= PortThreshold);
        Network deployment;
        if (passed)
        {
            expanded.InstallChildren(local);
            deployment = expanded;
        }
        else
        {
            deployment = checkpoint.Fork();
        }

        return new(point, portRmse, passed, handoff,
            TrainTask(deployment, train, taskBatches, Budget, ProposalCost + handoff.Total));
    }

    private static Snapshot Continue(Network checkpoint, Sample[] train, int[] taskBatches, long limit) =>
        TrainTask(checkpoint.Fork(), train, taskBatches, limit, upfront: 0);

    private static Snapshot TrainTask(Network model, Sample[] train, int[] batches, long limit, long upfront)
    {
        long updateCost = UpdateCost(model.ParameterCount);
        int updates = Updates(limit - upfront, model.ParameterCount);
        model.Train(train, batches, BatchSize, updates, Rate);
        return new(model, new(limit, model.ParameterCount, updates, updateCost, updates * updateCost, upfront));
    }

    internal static PairResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Seed, Mse(trial.Checkpoint, validation), trial.FixedE.Point == trial.Random.Point,
            EvaluateAttempt(trial.FixedE), EvaluateAttempt(trial.Random), Evaluate(trial.MatchedFixedE),
            Evaluate(trial.MatchedRandom), Evaluate(trial.FullBudgetContinue));

        AttemptResult EvaluateAttempt(Attempt attempt) => new(attempt.Point, attempt.Passed, attempt.PortRmse,
            attempt.Passed ? "expanded" : "rootFallback", ProposalCost, attempt.Handoff, Evaluate(attempt.Deployment));
        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Cost, Mse(snapshot.Model, validation), Mse(snapshot.Model, test));
    }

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

    private static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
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
