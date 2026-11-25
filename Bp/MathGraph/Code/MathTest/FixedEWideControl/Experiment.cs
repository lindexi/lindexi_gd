namespace MathGraph.FixedEWideControl;

internal static class Experiment
{
    internal const string FixedPoint = "E";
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
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [409, 419, 421, 431, 433, 439, 443, 449, 457, 461, 463, 467, 479, 487, 491, 499]);

    internal sealed record Snapshot(Network Model, TrainingCost Cost);
    internal sealed record Handoff(double[] PortRmse, bool Passed, HandoffCost Cost, Network Deployment);
    internal sealed record Attempt(Handoff Handoff, Snapshot Trained);
    internal sealed record LockedTrial(int Seed, Snapshot Continue, Attempt FivePoint, Attempt WideSix);

    internal static WideReport Run()
    {
        var trials = Seeds.Select(TrainAndLock).ToArray();
        // Generate holdouts only after every deployment and training length is fixed.
        return WideReport.Create(trials.Select(trial => Observe(trial,
            Data(trial.Seed, ValidationDomain, ValidationSize), Data(trial.Seed, TestDomain, TestSize))).ToArray());
    }

    internal static LockedTrial TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var checkpoint = CreateCheckpoint(seed, train);
        var taskBatches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        var continued = TrainTask(checkpoint.Fork(), train, taskBatches, upfront: 0);
        var fivePoint = TryReplace(seed, checkpoint, train, calibration, taskBatches, wide: false);
        var wideSix = TryReplace(seed, checkpoint, train, calibration, taskBatches, wide: true);
        return new(seed, continued, fivePoint, wideSix);
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static Attempt TryReplace(int seed, Network checkpoint, Sample[] train, Sample[] calibration, int[] taskBatches, bool wide)
    {
        var handoff = PrepareHandoff(seed, checkpoint, train, calibration, wide);
        return new(handoff, TrainTask(handoff.Deployment, train, taskBatches, handoff.Cost.Total));
    }

    internal static Handoff PrepareHandoff(int seed, Network checkpoint, Sample[] train, Sample[] calibration, bool wide)
    {
        var leaf = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == FixedPoint);
        string prefix = leaf.Id + "/";
        var expanded = wide ? checkpoint.Widen(leaf.Id, seed) : checkpoint.Expand(leaf.Id, seed);
        var module = wide ? FivePointGraph.WideTemplate(prefix) : FivePointGraph.Template(prefix);
        var local = expanded.ExtractChildren(module);
        var trainTrace = checkpoint.Trace(leaf.Id, train);
        var calibrationTrace = checkpoint.Trace(leaf.Id, calibration);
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
        return new(trial.Seed, Evaluate(trial.Continue), EvaluateAttempt(trial.FivePoint), EvaluateAttempt(trial.WideSix));

        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Cost, Mse(snapshot.Model, validation), Mse(snapshot.Model, test));
        AttemptResult EvaluateAttempt(Attempt attempt) => new(attempt.Handoff.PortRmse, attempt.Handoff.Passed,
            attempt.Handoff.Passed ? "replacement" : "rootFallback", attempt.Handoff.Cost, Evaluate(attempt.Trained));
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

    internal static int ExpansionDomain(string point) => 20 + point[0] - 'A';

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
