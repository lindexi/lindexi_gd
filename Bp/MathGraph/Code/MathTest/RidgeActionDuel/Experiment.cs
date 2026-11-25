namespace MathGraph.RidgeActionDuel;

internal static class Experiment
{
    internal const string FixedPoint = "E";
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int DecisionSize = 32;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int LocalUpdates = 128;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const double Clip = 3;
    internal const double PortThreshold = 0.10;
    internal const long Budget = 270_000;
    internal const long PilotLimit = 83_072;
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
        [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279]);

    internal sealed record Handoff(HandoffAttempt Attempt, Network? Candidate);
    internal sealed record Snapshot(Network Model, ArmCost Cost);
    internal sealed record PilotSnapshot(Network Model, Segment Segment);
    internal sealed record PilotPair(PilotSnapshot Expansion, PilotSnapshot Operator);
    internal sealed record LockedDuel(DuelSelection Selection, Snapshot Deployment);
    internal sealed record LockedTrial(int Seed, int WarmupUpdates, Snapshot Continue, Snapshot FixedOperator,
        Snapshot FixedExpansion, LockedDuel Duel);

    internal static DuelReport Run()
    {
        var locked = Seeds.SelectMany(TrainAndLock).ToArray();
        // Final holdouts do not exist until every arm's deployment and training length is frozen.
        return new(new(), Checkpoints.Select(warmup => CheckpointReport.Create(warmup, locked
            .Where(trial => trial.WarmupUpdates == warmup)
            .Select(trial => Observe(trial, Data(trial.Seed, ValidationDomain, ValidationSize),
                Data(trial.Seed, TestDomain, TestSize))).ToArray())).ToArray());
    }

    internal static IEnumerable<LockedTrial> TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        foreach (var (warmup, checkpoint) in CreateCheckpoints(seed, train))
        {
            var batches = Batches(seed, TaskDomain, Updates(Budget, checkpoint.ParameterCount));
            var continued = Finish(checkpoint.Fork(), train, batches);
            var fixedOperator = Finish(checkpoint.Fork(quadraticE: true), train, batches);
            var fixedHandoff = PrepareHandoff(seed, checkpoint, train, calibration);
            var fixedExpansion = Finish(fixedHandoff.Candidate ?? checkpoint.Fork(), train, batches, fixedHandoff.Attempt);
            var duelHandoff = PrepareHandoff(seed, checkpoint, train, calibration);
            var duel = RunDuel(seed, checkpoint, duelHandoff, train, batches);
            yield return new(seed, warmup, continued, fixedOperator, fixedExpansion, duel);
        }
    }

    internal static IEnumerable<(int Warmup, Network Model)> CreateCheckpoints(int seed, Sample[] train)
    {
        var root = Network.Create(seed);
        var batches = Batches(seed, WarmupDomain, Checkpoints[^1]);
        int start = 0;
        foreach (int warmup in Checkpoints)
        {
            TrainSegment(root, train, batches, start, warmup - start);
            yield return (warmup, root.Fork());
            start = warmup;
        }
    }

    internal static Handoff PrepareHandoff(int seed, Network checkpoint, Sample[] train, Sample[] calibration)
    {
        var expanded = checkpoint.ExpandE(seed);
        var local = expanded.ExtractChildren();
        var trainTrace = checkpoint.Trace(FixedPoint, train);
        var calibrationTrace = checkpoint.Trace(FixedPoint, calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates), BatchSize, Rate);
        var portRmse = PortRmse(local, calibrationTrace, checkpoint.Graph.Leaves.Single(leaf => leaf.Id == FixedPoint).Outputs);
        var cost = new HandoffCost(train.Length * (long)checkpoint.ParameterCount,
            calibration.Length * (long)checkpoint.ParameterCount,
            new Segment(local.ParameterCount, LocalDomain, 0, LocalUpdates), calibration.Length * (long)local.ParameterCount);
        var attempt = new HandoffAttempt(portRmse, cost);
        if (!attempt.Passed) return new(attempt, null);

        expanded.InstallChildren(local);
        return new(attempt, expanded);
    }

    internal static LockedDuel RunDuel(int seed, Network checkpoint, Handoff handoff, Sample[] train, int[] batches)
    {
        if (handoff.Candidate is not { } fitted)
            return new(DuelSelection.ForcedOperatorHandoffFailed,
                Finish(checkpoint.Fork(quadraticE: true), train, batches, handoff.Attempt));

        var pilots = TrainPilots(checkpoint, fitted, handoff.Attempt, train, batches);
        var decision = Data(seed, DecisionDomain, DecisionSize);
        return CompleteDuel(handoff.Attempt, pilots, Mse(pilots.Expansion.Model, decision),
            Mse(pilots.Operator.Model, decision), train, batches);
    }

    internal static PilotPair TrainPilots(Network checkpoint, Network fitted, HandoffAttempt handoff, Sample[] train, int[] batches)
    {
        var expansion = fitted.Fork();
        var changed = checkpoint.Fork(quadraticE: true);
        return new(new(expansion, TrainSegment(expansion, train, batches, 0,
                Updates(PilotLimit - handoff.Cost.Total, expansion.ParameterCount))),
            new(changed, TrainSegment(changed, train, batches, 0, Updates(PilotLimit, changed.ParameterCount))));
    }

    internal static LockedDuel CompleteDuel(HandoffAttempt handoff, PilotPair pilots,
        double expansionMse, double operatorMse, Sample[] train, int[] batches)
    {
        var selection = expansionMse < operatorMse ? DuelSelection.ExpansionWon
            : expansionMse == operatorMse ? DuelSelection.OperatorWonTie : DuelSelection.OperatorWon;
        var evaluation = new EvaluationCost(DecisionDomain, DecisionSize,
            DecisionSize * (long)pilots.Expansion.Segment.Parameters, DecisionSize * (long)pilots.Operator.Segment.Parameters);
        var pilot = new PilotComparison(
            new(PilotLimit, handoff.Cost.Total, pilots.Expansion.Segment, expansionMse),
            new(PilotLimit, 0, pilots.Operator.Segment, operatorMse), evaluation);
        var winner = selection == DuelSelection.ExpansionWon ? pilots.Expansion : pilots.Operator;
        return new(selection, Finish(winner.Model, train, batches, handoff, pilot, winner.Segment.EndUpdateExclusive));
    }

    internal static Snapshot Finish(Network model, Sample[] train, int[] batches, HandoffAttempt? handoff = null,
        PilotComparison? pilot = null, int start = 0)
    {
        long committed = ArmCost.UpfrontCost(handoff, pilot);
        var segment = TrainSegment(model, train, batches, start, Updates(Budget - committed, model.ParameterCount));
        return new(model, new(Budget, handoff, pilot, segment));
    }

    private static Segment TrainSegment(Network model, Sample[] train, int[] batches, int start, int updates)
    {
        model.Train(train, batches.AsSpan(start * BatchSize, updates * BatchSize), BatchSize, Rate);
        return new(model.ParameterCount, TaskDomain, start, updates);
    }

    internal static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        var fixedOperator = Evaluate(trial.FixedOperator);
        var fixedExpansion = Evaluate(trial.FixedExpansion);
        var agreement = PilotAgreement.Measure(trial.Duel.Selection, fixedOperator.TestMse, fixedExpansion.TestMse);
        return new(trial.Seed, trial.Duel.Selection, agreement, Evaluate(trial.Continue), fixedOperator,
            fixedExpansion, Evaluate(trial.Duel.Deployment));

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

    internal static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
    internal static int Updates(long budget, int parameters) => checked((int)(budget / UpdateCost(parameters)));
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
