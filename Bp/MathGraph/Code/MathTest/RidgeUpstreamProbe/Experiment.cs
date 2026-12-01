namespace MathGraph.RidgeUpstreamProbe;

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
    internal static IReadOnlyList<int> Checkpoints { get; } = Array.AsReadOnly<int>([64, 256]);
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [941, 947, 953, 967, 971, 977, 983, 991, 997, 1009, 1013, 1019, 1021, 1031, 1033, 1039]);

    internal sealed record Snapshot(Network Model, string Deployment, Handoff? Handoff, ArmCost Cost);
    internal sealed record LockedTrial(int Seed, int WarmupUpdates, Signals Probes,
        Snapshot FixedQuadratic, Snapshot FixedExpand, Snapshot Continue, Snapshot PaidClosedForm,
        Snapshot PaidCOnly, Snapshot PaidJoint);

    internal static CheckpointReport[] Run()
    {
        var locked = Seeds.SelectMany(TrainSeed).ToArray();
        // Only after every action and deployed model is locked do any final holdouts exist.
        return Checkpoints.Select(warmup => CheckpointReport.Create(warmup, locked
            .Where(trial => trial.WarmupUpdates == warmup).Select(Observe).ToArray())).ToArray();
    }

    internal static IEnumerable<LockedTrial> TrainSeed(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var decision = Data(seed, DecisionDomain, Probe.SampleCount);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var warmupBatches = Batches(seed, WarmupDomain, Checkpoints[^1]);
        var taskBatches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        var probeBatches = Batches(seed, Probe.ShortBatchDomain, Probe.ShortUpdates);
        var checkpoint = Network.Create(seed);
        int previous = 0;
        foreach (int warmup in Checkpoints)
        {
            checkpoint.Train(train, warmupBatches.AsSpan(previous * BatchSize, (warmup - previous) * BatchSize), BatchSize, Rate);
            previous = warmup;
            var probes = Probe.Measure(checkpoint, train, decision, probeBatches);
            yield return new(seed, warmup, probes,
                Deploy(Choice.Quadratic, seed, checkpoint, train, calibration, taskBatches, 0),
                Deploy(Choice.Expand, seed, checkpoint, train, calibration, taskBatches, 0),
                Finish(checkpoint.Fork(), "root", train, taskBatches),
                Deploy(probes.ClosedForm.Selection, seed, checkpoint, train, calibration, taskBatches, Probe.ClosedFormCost),
                Deploy(probes.COnly.Selection, seed, checkpoint, train, calibration, taskBatches, Probe.ShortCost),
                Deploy(probes.Joint.Selection, seed, checkpoint, train, calibration, taskBatches, Probe.ShortCost));
        }
    }

    internal static Snapshot Deploy(Choice choice, int seed, Network checkpoint, Sample[] train, Sample[] calibration,
        int[] batches, long probeCost) => choice == Choice.Quadratic
            ? Finish(checkpoint.Fork(quadraticE: true), "quadratic", train, batches, probeCost)
            : AttemptExpansion(seed, checkpoint, train, calibration, batches, probeCost);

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
        if (!passed) return Finish(checkpoint.Fork(), "root", train, batches, probeCost, handoff);
        expanded.InstallChildren(local);
        return Finish(expanded, "expandedE", train, batches, probeCost, handoff);
    }

    private static Snapshot Finish(Network model, string deployment, Sample[] train, int[] batches,
        long probeCost = 0, Handoff? handoff = null)
    {
        long handoffCost = handoff?.Cost.Total ?? 0;
        int updates = Updates(Budget - probeCost - handoffCost, model.ParameterCount);
        model.Train(train, batches.AsSpan(0, updates * BatchSize), BatchSize, Rate);
        return new(model, deployment, handoff,
            new(Budget, probeCost, handoffCost, model.ParameterCount, updates, UpdateCost(model.ParameterCount)));
    }

    internal static SeedResult Observe(LockedTrial trial)
    {
        var validation = Data(trial.Seed, ValidationDomain, ValidationSize);
        var test = Data(trial.Seed, TestDomain, TestSize);
        return new(trial.Seed, trial.Probes,
            new(Evaluate(trial.FixedQuadratic), Evaluate(trial.FixedExpand), Evaluate(trial.Continue),
                Evaluate(trial.PaidClosedForm), Evaluate(trial.PaidCOnly), Evaluate(trial.PaidJoint)));

        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Deployment, snapshot.Handoff, snapshot.Cost,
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
