namespace MathGraph.FixedEActions;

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
    internal const int TrainDomain = 1;
    internal const int ValidationDomain = 2;
    internal const int TestDomain = 3;
    internal const int CalibrationDomain = 4;
    internal const int RootInitializationDomain = 4;
    internal const int WarmupDomain = 5;
    internal const int TaskDomain = 6;
    internal const int LocalDomain = 7;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [311, 313, 317, 331, 337, 347, 349, 353, 359, 367, 373, 379, 383, 389, 397, 401]);

    internal sealed record Snapshot(Network Model, TrainingCost Cost);
    internal sealed record Attempt(double[] PortRmse, bool Passed, HandoffCost Handoff, Snapshot Deployment);
    internal sealed record LockedTrial(int Seed, Snapshot Continue, Snapshot Quadratic, Attempt Expand);

    internal static ActionsReport Run()
    {
        var trials = Seeds.Select(TrainAndLock).ToArray();
        // Generate holdouts only after every deployment and training length is fixed.
        return ActionsReport.Create(trials.Select(trial => Observe(trial,
            Data(trial.Seed, ValidationDomain, ValidationSize), Data(trial.Seed, TestDomain, TestSize))).ToArray());
    }

    internal static LockedTrial TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var checkpoint = CreateCheckpoint(seed, train);
        var taskBatches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        var continued = TrainTask(checkpoint.Fork(), train, taskBatches, upfront: 0);
        var quadratic = TrainTask(checkpoint.Fork(quadraticE: true), train, taskBatches, upfront: 0);
        var expansion = TryExpand(seed, checkpoint, train, Data(seed, CalibrationDomain, CalibrationSize), taskBatches);
        return new(seed, continued, quadratic, expansion);
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static Attempt TryExpand(int seed, Network checkpoint, Sample[] train, Sample[] calibration, int[] taskBatches)
    {
        var leaf = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == FixedPoint);
        var expanded = checkpoint.Expand(leaf.Id, seed);
        var local = expanded.ExtractChildren(leaf);
        var trainTrace = checkpoint.Trace(leaf.Id, train);
        var calibrationTrace = checkpoint.Trace(leaf.Id, calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates), BatchSize, LocalUpdates, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace, leaf.Outputs);
        var handoff = new HandoffCost((train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount);
        bool passed = portRmse.All(rmse => rmse <= PortThreshold);
        if (passed) expanded.InstallChildren(local);
        var deployment = passed ? expanded : checkpoint.Fork();
        return new(portRmse, passed, handoff, TrainTask(deployment, train, taskBatches, handoff.Total));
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
        return new(trial.Seed, trial.Expand.PortRmse, trial.Expand.Passed, trial.Expand.Passed ? "expanded" : "rootFallback",
            trial.Expand.Handoff, Evaluate(trial.Continue), Evaluate(trial.Quadratic), Evaluate(trial.Expand.Deployment));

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
