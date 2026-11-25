namespace MathGraph.RidgePaidAbstention;

internal static class Experiment
{
    internal const string FixedPoint = "E";
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int DecisionSize = 32;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int LocalUpdates = 128;
    internal const int CandidatePilotUpdates = 32;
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
    internal static IReadOnlyList<int> Checkpoints { get; } = Array.AsReadOnly<int>([64, 256]);
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [719, 727, 733, 739, 743, 751, 757, 761, 769, 773, 787, 797, 809, 811, 821, 823]);

    internal sealed record Handoff(double[] PortRmse, HandoffCost Cost, Network? Candidate);
    internal sealed record Snapshot(Network Model, ArmCost Cost);
    internal sealed record LockedGate(string Decision, Snapshot Deployment);
    internal sealed record LockedTrial(int Seed, int WarmupUpdates, Handoff Handoff, Snapshot Continue,
        Snapshot AlwaysAttempt, LockedGate Gate);

    internal static AbstentionReport Run()
    {
        var locked = Seeds.SelectMany(seed => Checkpoints.Select(warmup => TrainAndLock(seed, warmup))).ToArray();
        // Holdouts are not generated until every deployment and training length is locked.
        return new(new(), Checkpoints.Select(warmup => CheckpointReport.Create(warmup, locked
            .Where(trial => trial.WarmupUpdates == warmup)
            .Select(trial => Observe(trial, Data(trial.Seed, ValidationDomain, ValidationSize),
                Data(trial.Seed, TestDomain, TestSize))).ToArray())).ToArray());
    }

    internal static LockedTrial TrainAndLock(int seed, int warmupUpdates)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var checkpoint = CreateCheckpoint(seed, train, warmupUpdates);
        var batches = Batches(seed, TaskDomain, Updates(Budget, checkpoint.ParameterCount));
        var continued = Finish(checkpoint.Fork(), train, batches, null, null);
        var alwaysHandoff = PrepareHandoff(seed, checkpoint, train, calibration);
        var always = AlwaysAttempt(checkpoint, alwaysHandoff, train, batches);
        var gateHandoff = PrepareHandoff(seed, checkpoint, train, calibration);
        var gate = RunGate(checkpoint, gateHandoff, train, batches, Data(seed, DecisionDomain, DecisionSize));
        return new(seed, warmupUpdates, gateHandoff, continued, always, gate);
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train, int warmupUpdates)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, warmupUpdates), BatchSize, Rate);
        return checkpoint;
    }

    internal static Handoff PrepareHandoff(int seed, Network checkpoint, Sample[] train, Sample[] calibration)
    {
        var expanded = checkpoint.ExpandE(seed);
        var local = expanded.ExtractChildren();
        var trainTrace = checkpoint.Trace(FixedPoint, train);
        var calibrationTrace = checkpoint.Trace(FixedPoint, calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates), BatchSize, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace, checkpoint.Graph.Leaves.Single(leaf => leaf.Id == FixedPoint).Outputs);
        var cost = new HandoffCost((train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount);
        if (!portRmse.All(rmse => rmse <= PortThreshold))
            return new(portRmse, cost, null);

        expanded.InstallChildren(local);
        return new(portRmse, cost, expanded);
    }

    internal static Snapshot AlwaysAttempt(Network checkpoint, Handoff handoff, Sample[] train, int[] batches) =>
        Finish((handoff.Candidate ?? checkpoint).Fork(), train, batches, handoff.Cost, null);

    internal static LockedGate RunGate(Network checkpoint, Handoff handoff, Sample[] train, int[] batches, Sample[] decision)
    {
        if (handoff.Candidate is not { } fitted)
            return new("handoffFailed", Finish(checkpoint.Fork(), train, batches, handoff.Cost, null));

        var candidate = fitted.Fork();
        var root = checkpoint.Fork();
        var candidatePilot = TrainSegment(candidate, train, batches, 0, CandidatePilotUpdates);
        int rootPilotUpdates = Updates(handoff.Cost.Total + candidatePilot.Cost, root.ParameterCount);
        var rootPilot = TrainSegment(root, train, batches, 0, rootPilotUpdates);
        double candidateMse = Mse(candidate, decision);
        double rootMse = Mse(root, decision);
        var pilot = new Pilot(candidatePilot, rootPilot, decision.Length, decision.Length * (long)(candidate.ParameterCount + root.ParameterCount),
            candidateMse, rootMse);
        bool keep = candidateMse < rootMse;
        return new(keep ? "keepExpansion" : "abstain",
            Finish(keep ? candidate : root, train, batches, handoff.Cost, pilot, keep ? candidatePilot : rootPilot));
    }

    private static Snapshot Finish(Network model, Sample[] train, int[] batches, HandoffCost? handoff, Pilot? pilot,
        Segment? winningPilot = null)
    {
        long committed = (handoff?.Total ?? 0) + (pilot?.Total ?? 0);
        int start = winningPilot?.EndUpdateExclusive ?? 0;
        int updates = Updates(Budget - committed, model.ParameterCount);
        var followup = TrainSegment(model, train, batches, start, updates);
        return new(model, new(Budget, handoff, pilot, followup));
    }

    private static Segment TrainSegment(Network model, Sample[] train, int[] batches, int start, int updates)
    {
        model.Train(train, batches.AsSpan(start * BatchSize, updates * BatchSize), BatchSize, Rate);
        return new(model.ParameterCount, start, updates, UpdateCost(model.ParameterCount));
    }

    internal static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Seed, trial.Handoff.PortRmse, trial.Handoff.Candidate is not null, trial.Gate.Decision,
            Evaluate(trial.Continue), Evaluate(trial.AlwaysAttempt), Evaluate(trial.Gate.Deployment));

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
