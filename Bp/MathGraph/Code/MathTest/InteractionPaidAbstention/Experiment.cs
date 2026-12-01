namespace MathGraph.InteractionPaidAbstention;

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
    internal const int CandidatePilotUpdates = 32;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const double Clip = 3;
    internal const double PortThreshold = 0.10;
    internal const long Budget = 270_000;
    internal const int RootParameters = 24;
    internal const int OperatorParameters = 25;
    internal const int ReplacementParameters = 44;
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
        [719, 727, 733, 739, 743, 751, 757, 761, 769, 773, 787, 797, 809, 811, 821, 823]);

    internal sealed record Checkpoint(int Step, Network Model);
    internal sealed record Handoff(double PortRmse, HandoffCost Cost, Network? Candidate);
    internal sealed record Snapshot(Deployment Deployment, Network Model, ArmCost Cost);
    internal sealed record LockedGate(GateDecision Decision, Snapshot Deployment);
    private sealed record LockedTrial(int Seed, int WarmupUpdates, Handoff Handoff,
        Snapshot Continue, Snapshot OperatorOnly, Snapshot AlwaysAttempt, LockedGate Gate);

    internal static AbstentionReport Run()
    {
        var locked = Seeds.SelectMany(TrainAndLock).ToArray();
        // Holdouts are materialized only after all deployments have been frozen.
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
        foreach (var checkpoint in CreateCheckpoints(seed, train))
        {
            var root = checkpoint.Model;
            var handoff = PrepareHandoff(seed, root, train, calibration);
            yield return new(seed, checkpoint.Step, handoff,
                Finish(Deployment.Root, root.Fork(), train, batches),
                Finish(Deployment.LocalOperator, root.WithLocalInteraction(), train, batches),
                AlwaysAttempt(root, handoff, train, batches),
                RunGate(root, handoff, train, batches, decision));
        }
    }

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
        double portRmse = PortRmse(local, calibrationTrace);
        var cost = new HandoffCost((train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount);
        if (portRmse <= PortThreshold)
        {
            expanded.InstallChildren(local);
            return new(portRmse, cost, expanded);
        }
        return new(portRmse, cost, null);
    }

    internal static Snapshot AlwaysAttempt(Network checkpoint, Handoff handoff, Sample[] train, int[] batches) =>
        handoff.Candidate is { } candidate
            ? Finish(Deployment.ExpandedE, candidate.Fork(), train, batches, handoff.Cost)
            : Finish(Deployment.Root, checkpoint.Fork(), train, batches, handoff.Cost);

    internal static LockedGate RunGate(Network checkpoint, Handoff handoff, Sample[] train, int[] batches, Sample[] decision)
    {
        if (handoff.Candidate is not { } fitted)
            return new(GateDecision.HandoffFailed, Finish(Deployment.Root, checkpoint.Fork(), train, batches, handoff.Cost));

        var candidate = fitted.Fork();
        var root = checkpoint.Fork();
        var candidatePilot = TrainSegment(candidate, train, batches, 0, CandidatePilotUpdates);
        int rootPilotUpdates = Updates(handoff.Cost.Total + candidatePilot.Cost, root.ParameterCount);
        var rootPilot = TrainSegment(root, train, batches, 0, rootPilotUpdates);
        var pilot = new Pilot(candidatePilot, rootPilot, decision.Length,
            decision.Length * (long)candidate.ParameterCount, decision.Length * (long)root.ParameterCount,
            Mse(candidate, decision), Mse(root, decision));

        return pilot.CandidateDecisionMse < pilot.RootDecisionMse
            ? new(GateDecision.KeepExpansion, Finish(Deployment.ExpandedE, candidate, train, batches, handoff.Cost, pilot, candidatePilot.EndUpdateExclusive))
            : new(GateDecision.Abstain, Finish(Deployment.Root, root, train, batches, handoff.Cost, pilot, rootPilot.EndUpdateExclusive));
    }

    private static Snapshot Finish(Deployment deployment, Network model, Sample[] train, int[] batches,
        HandoffCost? handoff = null, Pilot? pilot = null, int start = 0)
    {
        long committed = (handoff?.Total ?? 0) + (pilot?.Total ?? 0);
        int updates = Updates(Budget - committed, model.ParameterCount);
        var followup = TrainSegment(model, train, batches, start, updates);
        return new(deployment, model, new(Budget, handoff, pilot, followup));
    }

    private static Segment TrainSegment(Network model, Sample[] train, int[] batches, int start, int updates)
    {
        model.Train(train, batches.AsSpan(start * BatchSize, updates * BatchSize), updates);
        return new(model.ParameterCount, start, updates, UpdateCost(model.ParameterCount));
    }

    private static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Seed, trial.WarmupUpdates, trial.Handoff.PortRmse, trial.Handoff.Candidate is not null, trial.Gate.Decision,
            Evaluate(trial.Continue), Evaluate(trial.OperatorOnly), Evaluate(trial.AlwaysAttempt), Evaluate(trial.Gate.Deployment));

        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Deployment, snapshot.Cost,
            Mse(snapshot.Model, validation), Mse(snapshot.Model, test));
    }

    private static double PortRmse(Network local, LeafTrace[] calibration)
    {
        double sum = 0;
        foreach (var trace in calibration)
            sum += Square(local.PredictPorts(trace.Inputs)[0] - trace.Outputs[0]);
        return Math.Sqrt(sum / calibration.Length);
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
