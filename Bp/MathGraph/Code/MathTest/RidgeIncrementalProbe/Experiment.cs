namespace MathGraph.RidgeIncrementalProbe;

internal enum Choice { Continue, Quadratic, Expand }
internal enum Deployment { Root, Quadratic, ExpandedE }

internal static class Experiment
{
    internal const string FixedPoint = "E";
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int LocalUpdates = 128;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const double Clip = 3;
    internal const double PortThreshold = 0.10;
    internal const long Budget = 270_000;
    internal const int TrainDomain = 1;
    internal const int ValidationDomain = 2;
    internal const int TestDomain = 3;
    internal const int RootInitializationDomain = 4;
    internal const int WarmupDomain = 5;
    internal const int TaskDomain = 6;
    internal const int LocalDomain = 7;
    internal const int ReplacementInitializationDomain = 24;
    internal const int CalibrationDomain = 31;
    internal const int DecisionDomain = 32;
    internal const int RootParameters = 24;
    internal const int QuadraticParameters = 25;
    internal const int ExpandedParameters = 44;
    internal static IReadOnlyList<int> Checkpoints { get; } = Array.AsReadOnly<int>([64, 256]);
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [1049, 1051, 1061, 1063, 1069, 1087, 1091, 1093, 1097, 1103, 1109, 1117, 1123, 1129, 1151, 1153]);

    internal sealed record Snapshot(Network Model, Choice Selection, Deployment Deployment, Handoff? Handoff, ArmCost Cost);
    private sealed record LockedTrial(int Seed, int WarmupUpdates, Signals Probes, Arms<Snapshot> Arms);

    internal static CheckpointReport[] Run()
    {
        var locked = Seeds.SelectMany(TrainSeed).ToArray();
        // No validation or test samples are generated until every choice and model is locked.
        return Checkpoints.Select(warmup => CheckpointReport.Create(warmup, locked
            .Where(trial => trial.WarmupUpdates == warmup).Select(Observe).ToArray())).ToArray();
    }

    private static IEnumerable<LockedTrial> TrainSeed(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var decision = Data(seed, DecisionDomain, Probe.SampleCount);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var warmupBatches = Batches(seed, WarmupDomain, Checkpoints[^1]);
        var taskBatches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        var probeBatches = Batches(seed, Probe.BatchDomain, Probe.ShortUpdates);
        var checkpoint = Network.Create(seed);
        int previous = 0;
        foreach (int warmup in Checkpoints)
        {
            checkpoint.Train(train, warmupBatches.AsSpan(previous * BatchSize, (warmup - previous) * BatchSize), BatchSize, Rate);
            previous = warmup;
            var probes = Probe.Measure(checkpoint, train, decision, probeBatches);
            yield return new(seed, warmup, probes, new(
                Arm(Choice.Continue, 0), Arm(Choice.Quadratic, 0), Arm(Choice.Expand, 0),
                Arm(probes.TotalSelection, Probe.SingleCost), Arm(probes.IncrementalSelection, Probe.PairedCost),
                Arm(probes.TotalSelection, Probe.PairedCost)));
        }

        Snapshot Arm(Choice choice, long probeCost) => Deploy(choice, seed, checkpoint, train, calibration, taskBatches, probeCost);
    }

    internal static Snapshot Deploy(Choice choice, int seed, Network checkpoint, Sample[] train, Sample[] calibration,
        int[] batches, long probeCost) => choice switch
        {
            Choice.Continue => Finish(checkpoint.Fork(), choice, Deployment.Root, train, batches, probeCost),
            Choice.Quadratic => Finish(checkpoint.Fork(quadraticE: true), choice, Deployment.Quadratic, train, batches, probeCost),
            Choice.Expand => AttemptExpansion(seed, checkpoint, train, calibration, batches, probeCost),
            _ => throw new ArgumentOutOfRangeException(nameof(choice))
        };

    private static Snapshot AttemptExpansion(int seed, Network checkpoint, Sample[] train, Sample[] calibration,
        int[] batches, long probeCost)
    {
        var expanded = checkpoint.ExpandE(seed);
        var local = expanded.ExtractChildren();
        var observer = checkpoint.Fork();
        var trainTrace = observer.TraceE(train);
        var calibrationTrace = observer.TraceE(calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates), BatchSize, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace);
        bool passed = portRmse.All(rmse => rmse <= PortThreshold);
        var handoff = new Handoff(portRmse, passed, new(
            (train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount));
        if (!passed) return Finish(checkpoint.Fork(), Choice.Expand, Deployment.Root, train, batches, probeCost, handoff);
        expanded.InstallChildren(local);
        return Finish(expanded, Choice.Expand, Deployment.ExpandedE, train, batches, probeCost, handoff);
    }

    private static Snapshot Finish(Network model, Choice selection, Deployment deployment, Sample[] train, int[] batches,
        long probeCost, Handoff? handoff = null)
    {
        long handoffCost = handoff?.Cost.Total ?? 0;
        int updates = Updates(Budget - probeCost - handoffCost, model.ParameterCount);
        model.Train(train, batches.AsSpan(0, updates * BatchSize), BatchSize, Rate);
        return new(model, selection, deployment, handoff,
            new(Budget, probeCost, handoffCost, model.ParameterCount, updates, UpdateCost(model.ParameterCount)));
    }

    private static SeedResult Observe(LockedTrial trial)
    {
        var validation = Data(trial.Seed, ValidationDomain, ValidationSize);
        var test = Data(trial.Seed, TestDomain, TestSize);
        return new(trial.Seed, trial.Probes, trial.Arms.Map(Evaluate));

        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Selection, snapshot.Deployment, snapshot.Handoff, snapshot.Cost,
            Mse(snapshot.Model, validation), Mse(snapshot.Model, test));
    }

    private static double[] PortRmse(Network local, LeafTrace[] calibration)
    {
        var sum = new double[calibration[0].Outputs.Length];
        foreach (var trace in calibration)
        {
            var predicted = local.PredictPorts(trace.Inputs);
            for (int o = 0; o < sum.Length; o++) sum[o] += Square(predicted[o] - trace.Outputs[o]);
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
