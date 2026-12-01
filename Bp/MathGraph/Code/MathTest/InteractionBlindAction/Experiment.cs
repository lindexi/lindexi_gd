namespace MathGraph.InteractionBlindAction;

internal static class Experiment
{
    internal const string FixedPoint = "E";
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int DecisionSize = 32;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int EarlyCheckpoint = 64;
    internal const int LateCheckpoint = 256;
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
    internal const int RootInitializationDomain = 4;
    internal const int WarmupDomain = 5;
    internal const int TaskDomain = 6;
    internal const int LocalDomain = 7;
    internal const int ReplacementInitializationDomain = 24;
    internal const int CalibrationDomain = 31;
    internal const int DecisionDomain = 32;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [827, 829, 839, 853, 857, 859, 863, 877, 881, 883, 887, 907, 911, 919, 929, 937]);

    internal sealed record Checkpoint(int Step, Network Model);
    internal sealed record Handoff(double PortRmse, HandoffCost Cost, Network? Candidate);
    internal sealed record Snapshot(Deployment Deployment, Network Model, ArmCost Cost, double? PortRmse);
    private sealed record LockedTrial(int Seed, int WarmupUpdates, ProbeResult Probe,
        Snapshot Rule, Snapshot FixedQuadratic, Snapshot AlwaysExpand, Snapshot Continue);

    internal static ActionReport Run()
    {
        var locked = Seeds.SelectMany(TrainAndLock).ToArray();
        // Neither holdout is generated until every action, handoff and task trajectory is frozen.
        var rows = locked.GroupBy(t => t.Seed).SelectMany(group =>
        {
            var validation = Data(group.Key, ValidationDomain, ValidationSize);
            var test = Data(group.Key, TestDomain, TestSize);
            return group.Select(t => Observe(t, validation, test));
        }).ToArray();
        return new(new(), rows.GroupBy(r => r.WarmupUpdates).Select(group =>
            CheckpointReport.Create(group.Key, group.ToArray())).ToArray());
    }

    private static IEnumerable<LockedTrial> TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var decision = Data(seed, DecisionDomain, DecisionSize);
        var batches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        foreach (var (step, root) in CreateCheckpoints(seed, train))
        {
            var charge = new ProbeCost(BlindRule.SamplesPerBatch, decision.Length, root.ParameterCount, 4);
            var probe = Probe(root, train, decision);
            var rule = probe.Selection == EAction.Quadratic
                ? Finish(Deployment.QuadraticE, root.WithLocalInteraction(), train, batches, charge)
                : FinishExpansion(root, PrepareHandoff(seed, root, train, calibration), train, batches, charge);

            yield return new(seed, step, probe, rule,
                Finish(Deployment.QuadraticE, root.WithLocalInteraction(), train, batches),
                FinishExpansion(root, PrepareHandoff(seed, root, train, calibration), train, batches),
                Finish(Deployment.Root, root.Fork(), train, batches));
        }
    }

    internal static ProbeResult Probe(Network root, Sample[] train, Sample[] decision) =>
        BlindRule.Decide(root.ObserveE(train.AsSpan(0, BlindRule.SamplesPerBatch)), root.ObserveE(decision));

    internal static Checkpoint[] CreateCheckpoints(int seed, Sample[] train)
    {
        var model = Network.Create(seed);
        var batches = Batches(seed, WarmupDomain, LateCheckpoint);
        model.Train(train, batches, EarlyCheckpoint);
        var early = model.Fork();
        model.Train(train, batches.AsSpan(EarlyCheckpoint * BatchSize), LateCheckpoint - EarlyCheckpoint);
        return [new(EarlyCheckpoint, early), new(LateCheckpoint, model)];
    }

    internal static Handoff PrepareHandoff(int seed, Network checkpoint, Sample[] train, Sample[] calibration)
    {
        var module = FivePointGraph.Template(FixedPoint + "/");
        var expanded = checkpoint.ExpandE(seed, module);
        var local = expanded.ExtractChildren(module);
        var trainTrace = checkpoint.TraceE(train);
        var calibrationTrace = checkpoint.TraceE(calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates));
        double portRmse = Math.Sqrt(calibrationTrace.Select(trace =>
            Square(local.PredictLocal(trace.Inputs) - trace.Outputs[0])).Average());
        var cost = new HandoffCost(train.Length * (long)checkpoint.ParameterCount,
            calibration.Length * (long)checkpoint.ParameterCount,
            new(local.ParameterCount, LocalUpdates, UpdateCost(local.ParameterCount)),
            calibration.Length * (long)local.ParameterCount);
        if (portRmse <= PortThreshold)
        {
            expanded.InstallChildren(local);
            return new(portRmse, cost, expanded);
        }
        return new(portRmse, cost, null);
    }

    internal static Snapshot FinishExpansion(Network checkpoint, Handoff handoff, Sample[] train, int[] batches, ProbeCost? probe = null) =>
        handoff.Candidate is { } candidate
            ? Finish(Deployment.ExpandedE, candidate, train, batches, probe, handoff.Cost, handoff.PortRmse)
            : Finish(Deployment.Root, checkpoint.Fork(), train, batches, probe, handoff.Cost, handoff.PortRmse);

    private static Snapshot Finish(Deployment deployment, Network model, Sample[] train, int[] batches,
        ProbeCost? probe = null, HandoffCost? handoff = null, double? portRmse = null)
    {
        long committed = (probe?.Total ?? 0) + (handoff?.Total ?? 0);
        int updates = Updates(Budget - committed, model.ParameterCount);
        model.Train(train, batches, updates);
        return new(deployment, model, new(Budget, probe, handoff,
            new(model.ParameterCount, updates, UpdateCost(model.ParameterCount))), portRmse);
    }

    private static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Seed, trial.WarmupUpdates, trial.Probe,
            Evaluate(trial.Rule), Evaluate(trial.FixedQuadratic), Evaluate(trial.AlwaysExpand), Evaluate(trial.Continue));

        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Deployment, snapshot.PortRmse,
            snapshot.PortRmse is null ? null : snapshot.Deployment == Deployment.ExpandedE,
            snapshot.Cost, Mse(snapshot.Model, validation), Mse(snapshot.Model, test));
    }

    private static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;

    internal static int Updates(long budget, int parameters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        return checked((int)(budget / UpdateCost(parameters)));
    }

    private static double Square(double value) => value * value;
    internal static double Mse(Network model, Sample[] samples) =>
        samples.Select(s => Square(model.Predict(s) - s.Y)).Average();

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
            double y = linear + 1.1 * x0 * x1 + 0.45 * (x0 * x0 - x1 * x1);
            return new Sample(x0, x1, y);
        }).ToArray();
    }
}
