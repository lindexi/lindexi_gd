namespace MathGraph.FivePointPlacement;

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
    internal const int ReplacementParameters = 44;
    internal const int LocalParameters = 24;
    internal const int TrainDomain = 1;
    internal const int ValidationDomain = 2;
    internal const int TestDomain = 3;
    internal const int CalibrationDomain = 31;
    internal const int RootInitializationDomain = 4;
    internal const int WarmupDomain = 5;
    internal const int TaskDomain = 6;
    internal const int LocalDomain = 7;
    internal const int ReplacementInitializationDomain = 24;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [503, 509, 521, 523, 541, 547, 557, 563, 569, 571, 577, 587, 593, 599, 601, 607]);

    internal sealed record Snapshot(Network Model, TrainingCost Cost);
    internal sealed record Handoff(double[] PortRmse, bool Passed, HandoffCost Cost, Network Deployment);
    internal sealed record Attempt(Handoff Handoff, Snapshot Trained);
    internal sealed record LockedTrial(int Seed, Network Checkpoint, Snapshot Continue, Attempt C, Attempt E);

    internal static PlacementReport Run()
    {
        var trials = Seeds.Select(TrainAndLock).ToArray();
        // No holdout is generated until every deployment and training length is fixed.
        return PlacementReport.Create(trials.Select(trial => Observe(trial,
            Data(trial.Seed, ValidationDomain, ValidationSize), Data(trial.Seed, TestDomain, TestSize))).ToArray());
    }

    internal static LockedTrial TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var checkpoint = CreateCheckpoint(seed, train);
        var batches = Batches(seed, TaskDomain, Updates(Budget, checkpoint.ParameterCount));
        return new(seed, checkpoint, TrainTask(checkpoint.Fork(), train, batches, upfront: 0),
            TryReplace("C", seed, checkpoint, train, calibration, batches),
            TryReplace("E", seed, checkpoint, train, calibration, batches));
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static Attempt TryReplace(string point, int seed, Network checkpoint, Sample[] train, Sample[] calibration, int[] taskBatches)
    {
        var handoff = PrepareHandoff(point, seed, checkpoint, train, calibration);
        return new(handoff, TrainTask(handoff.Deployment, train, taskBatches, handoff.Cost.Total));
    }

    internal static Handoff PrepareHandoff(string point, int seed, Network checkpoint, Sample[] train, Sample[] calibration)
    {
        var leaf = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == point);
        var module = FivePointGraph.Template(point + "/");
        var expanded = checkpoint.Expand(point, seed, module);
        var local = expanded.ExtractChildren(module);
        var trainTrace = checkpoint.Trace(point, train);
        var calibrationTrace = checkpoint.Trace(point, calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates), BatchSize, LocalUpdates, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace, leaf.Outputs);
        var cost = new HandoffCost((train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount);
        bool passed = portRmse.All(rmse => rmse <= PortThreshold);
        if (passed) expanded.InstallChildren(local);
        return new(portRmse, passed, cost, passed ? expanded : checkpoint.Fork());
    }

    internal static Snapshot TrainTask(Network model, Sample[] train, int[] batches, long upfront)
    {
        long updateCost = UpdateCost(model.ParameterCount);
        int updates = Updates(Budget - upfront, model.ParameterCount);
        model.Train(train, batches, BatchSize, updates, Rate);
        return new(model, new(Budget, model.ParameterCount, updates, updateCost, updates * updateCost, upfront));
    }

    internal static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Seed, Mse(trial.Checkpoint, validation), Evaluate(trial.Continue),
            EvaluateAttempt("C", trial.C), EvaluateAttempt("E", trial.E));

        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Cost, Mse(snapshot.Model, validation), Mse(snapshot.Model, test));
        AttemptResult EvaluateAttempt(string point, Attempt attempt) => new(attempt.Handoff.PortRmse, attempt.Handoff.Passed,
            attempt.Handoff.Passed ? point + "Replacement" : "rootFallback", attempt.Handoff.Cost, Evaluate(attempt.Trained));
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
