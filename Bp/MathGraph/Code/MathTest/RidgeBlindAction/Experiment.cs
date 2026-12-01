namespace MathGraph.RidgeBlindAction;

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
    internal const int ProbeOverheadPerSample = 4;
    internal const long ProbeCost = 2L * BlindRule.SampleCount * (RootParameters + ProbeOverheadPerSample);
    internal static IReadOnlyList<int> Checkpoints { get; } = Array.AsReadOnly<int>([64, 256]);
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [827, 829, 839, 853, 857, 859, 863, 877, 881, 883, 887, 907, 911, 919, 929, 937]);

    internal sealed record Snapshot(Network Model, string Deployment, Handoff? Handoff, ArmCost Cost);
    internal sealed record LockedTrial(int Seed, int WarmupUpdates, ProbeResult Probe,
        Snapshot PaidRule, Snapshot FixedQuadratic, Snapshot FixedExpand, Snapshot Continue);

    internal static ActionReport Run()
    {
        var locked = Seeds.SelectMany(seed => Checkpoints.Select(warmup => TrainAndLock(seed, warmup))).ToArray();
        // No holdout is constructed before every deployment and training length is locked.
        return new(new(), Checkpoints.Select(warmup => CheckpointReport.Create(warmup, locked
            .Where(trial => trial.WarmupUpdates == warmup)
            .Select(trial => Observe(trial, Data(trial.Seed, ValidationDomain, ValidationSize),
                Data(trial.Seed, TestDomain, TestSize))).ToArray())).ToArray());
    }

    internal static LockedTrial TrainAndLock(int seed, int warmupUpdates)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var checkpoint = CreateCheckpoint(seed, train, warmupUpdates);
        var decision = Data(seed, DecisionDomain, BlindRule.SampleCount);
        var probe = Probe(checkpoint, train, decision);
        var batches = Batches(seed, TaskDomain, Updates(Budget, checkpoint.ParameterCount));
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var paid = DeployPaid(probe.Selection, seed, checkpoint, train, calibration, batches);
        return new(seed, warmupUpdates, probe, paid,
            Finish(checkpoint.Fork(quadraticE: true), "quadratic", train, batches),
            AttemptExpansion(seed, checkpoint, train, calibration, batches, probeCost: 0),
            Finish(checkpoint.Fork(), "root", train, batches));
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train, int warmupUpdates)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, warmupUpdates), BatchSize, Rate);
        return checkpoint;
    }

    internal static ProbeResult Probe(Network checkpoint, Sample[] train, Sample[] decision)
    {
        var observer = checkpoint.Fork();
        Span<ProbeSample> fit = stackalloc ProbeSample[BlindRule.SampleCount];
        Span<ProbeSample> evaluation = stackalloc ProbeSample[BlindRule.SampleCount];
        for (int i = 0; i < fit.Length; i++) fit[i] = observer.ProbeAtE(train[i]);
        for (int i = 0; i < evaluation.Length; i++) evaluation[i] = observer.ProbeAtE(decision[i]);
        return BlindRule.Decide(fit, evaluation);
    }

    internal static Snapshot DeployPaid(BlindAction action, int seed, Network checkpoint, Sample[] train,
        Sample[] calibration, int[] batches) => action == BlindAction.Quadratic
            ? Finish(checkpoint.Fork(quadraticE: true), "quadratic", train, batches, ProbeCost)
            : AttemptExpansion(seed, checkpoint, train, calibration, batches, ProbeCost);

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

    private static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Seed, trial.Probe.B, trial.Probe.BaselineMse, trial.Probe.FittedMse,
            trial.Probe.Selection == BlindAction.Quadratic ? "quadratic" : "expand",
            Evaluate(trial.PaidRule), Evaluate(trial.FixedQuadratic), Evaluate(trial.FixedExpand), Evaluate(trial.Continue));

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

    private static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
    private static int Updates(long budget, int parameters) => checked((int)(budget / UpdateCost(parameters)));
    private static double Square(double value) => value * value;
    private static double Mse(Network model, Sample[] samples) => samples.Select(s => Square(model.Predict(s) - s.Y)).Average();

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
