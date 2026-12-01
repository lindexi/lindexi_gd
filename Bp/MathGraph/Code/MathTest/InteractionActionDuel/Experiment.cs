namespace MathGraph.InteractionActionDuel;

internal static class Experiment
{
    internal const string FixedPoint = "E";
    internal const string Target = "0.25 + 0.65*x0 - 0.35*x1 + 1.1*x0*x1 + 0.45*(x0^2 - x1^2)";
    internal const int TrainSize = 96, HandoffSize = 96, DecisionSize = 32, ValidationSize = 192, TestSize = 512;
    internal const int TrainDomain = 1, HandoffDomain = 31, DecisionDomain = 32, ValidationDomain = 2, TestDomain = 3;
    internal const int RootInitializationDomain = 4, WarmupDomain = 5, TaskDomain = 6, LocalDomain = 7, ReplacementInitializationDomain = 24;
    internal const int EarlyCheckpoint = 64, LateCheckpoint = 256, BatchSize = 16, LocalUpdates = 128;
    internal const double Rate = 0.035, Clip = 3, PortThreshold = 0.10;
    internal const long Budget = 270_000, PilotLimit = 83_072;
    internal const int RootParameters = 24, OperatorParameters = 25, ExpansionParameters = 44;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279]);

    internal sealed record Checkpoint(int Step, Network Model);
    internal sealed record Handoff(double PortRmse, HandoffCost Cost, Network? Candidate);
    internal sealed record Snapshot(Deployment Deployment, Network Model, ArmCost Cost);
    internal sealed record LockedDuel(Decision Decision, double? ExpansionMse, double? OperatorMse, Snapshot Winner);
    private sealed record LockedTrial(int Seed, int WarmupUpdates, double PortRmse, bool Qualified,
        Snapshot Continue, Snapshot FixedOperator, Snapshot FixedExpansion, LockedDuel Duel);

    internal static DuelReport Run(Func<int, int, int, Sample[]>? loadHoldout = null)
    {
        var locked = Seeds.SelectMany(TrainAndLock).ToArray();
        // No final holdout is generated until every strategy for every seed is frozen.
        loadHoldout ??= Data;
        var rows = locked.GroupBy(t => t.Seed).SelectMany(group =>
        {
            var validation = loadHoldout(group.Key, ValidationDomain, ValidationSize);
            var test = loadHoldout(group.Key, TestDomain, TestSize);
            return group.Select(t => Observe(t, validation, test));
        }).ToArray();
        return new(new(), rows.GroupBy(row => row.WarmupUpdates).Select(group =>
            CheckpointReport.Create(group.Key, group.ToArray())).ToArray());
    }

    private static IEnumerable<LockedTrial> TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var handoffData = Data(seed, HandoffDomain, HandoffSize);
        var batches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        foreach (var checkpoint in CreateCheckpoints(seed, train))
        {
            var root = checkpoint.Model;
            var continueRoot = Finish(Deployment.Root, root.Fork(), train, batches);
            var fixedOperator = Finish(Deployment.LocalOperator, root.WithLocalInteraction(), train, batches);
            var fixedExpansion = TryFixedExpansion(root, PrepareHandoff(seed, root, train, handoffData), train, batches);
            var duelHandoff = PrepareHandoff(seed, root, train, handoffData);
            var duel = RunDuel(root, duelHandoff, train, batches, () => Data(seed, DecisionDomain, DecisionSize));
            yield return new(seed, checkpoint.Step, duelHandoff.PortRmse, duelHandoff.Candidate is not null,
                continueRoot, fixedOperator, fixedExpansion, duel);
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

    internal static Handoff PrepareHandoff(int seed, Network checkpoint, Sample[] train, Sample[] handoffData)
    {
        var module = FivePointGraph.Template(FixedPoint + "/");
        var expanded = checkpoint.ExpandE(seed, module);
        var local = expanded.ExtractChildren(module);
        var trainTrace = checkpoint.TraceE(train);
        var handoffTrace = checkpoint.TraceE(handoffData);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates));
        double portRmse = Math.Sqrt(handoffTrace.Average(trace =>
            Square(local.PredictPorts(trace.Inputs)[0] - trace.Outputs[0])));
        var cost = new HandoffCost((train.Length + handoffData.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), handoffData.Length * (long)local.ParameterCount);
        if (!(portRmse <= PortThreshold)) return new(portRmse, cost, null);
        expanded.InstallChildren(local);
        return new(portRmse, cost, expanded);
    }

    internal static Snapshot TryFixedExpansion(Network checkpoint, Handoff handoff, Sample[] train, int[] batches) =>
        handoff.Candidate is { } candidate
            ? Finish(Deployment.ExpandedE, candidate.Fork(), train, batches, handoff.Cost)
            : Finish(Deployment.Root, checkpoint.Fork(), train, batches, handoff.Cost);

    internal static LockedDuel RunDuel(Network checkpoint, Handoff handoff, Sample[] train, int[] batches, Func<Sample[]> loadDecision)
    {
        var localOperator = checkpoint.WithLocalInteraction();
        if (handoff.Candidate is not { } fitted)
            return new(Decision.HandoffFailedForcedOperator, null, null,
                Finish(Deployment.LocalOperator, localOperator, train, batches, handoff.Cost));

        var expansion = fitted.Fork();
        var expansionPilot = TrainSegment(expansion, train, batches, 0, Updates(PilotLimit - handoff.Cost.Total, expansion.ParameterCount));
        var operatorPilot = TrainSegment(localOperator, train, batches, 0, Updates(PilotLimit, localOperator.ParameterCount));
        var decision = loadDecision();
        double expansionMse = Mse(expansion, decision);
        double operatorMse = Mse(localOperator, decision);
        var charges = new PilotCost(PilotLimit, expansionPilot, operatorPilot, decision.Length,
            decision.Length * (long)expansion.ParameterCount, decision.Length * (long)localOperator.ParameterCount);

        // Resume the trained winner on its own suffix; the loser's updates remain charged.
        return expansionMse < operatorMse
            ? new(Decision.QualifiedSelectedExpansion, expansionMse, operatorMse,
                Finish(Deployment.ExpandedE, expansion, train, batches, handoff.Cost, charges, expansionPilot.EndUpdateExclusive))
            : new(Decision.QualifiedSelectedOperator, expansionMse, operatorMse,
                Finish(Deployment.LocalOperator, localOperator, train, batches, handoff.Cost, charges, operatorPilot.EndUpdateExclusive));
    }

    private static Snapshot Finish(Deployment deployment, Network model, Sample[] train, int[] batches,
        HandoffCost? handoff = null, PilotCost? pilot = null, int start = 0)
    {
        long committed = (handoff?.Total ?? 0) + (pilot?.Total ?? 0);
        int updates = Updates(Budget - committed, model.ParameterCount);
        return new(deployment, model, new(Budget, handoff, pilot, TrainSegment(model, train, batches, start, updates)));
    }

    private static Segment TrainSegment(Network model, Sample[] train, int[] batches, int start, int updates)
    {
        model.Train(train, batches.AsSpan(start * BatchSize, updates * BatchSize), updates);
        return new(model.ParameterCount, start, updates, UpdateCost(model.ParameterCount));
    }

    private static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        var fixedOperator = Evaluate(trial.FixedOperator);
        var fixedExpansion = Evaluate(trial.FixedExpansion);
        var duel = Evaluate(trial.Duel.Winner);
        return new(trial.Seed, trial.WarmupUpdates, trial.PortRmse, trial.Qualified, trial.Duel.Decision,
            trial.Duel.ExpansionMse, trial.Duel.OperatorMse, Evaluate(trial.Continue), fixedOperator, fixedExpansion, duel,
            trial.Qualified ? FixedActionDiagnostic.Create(fixedExpansion.TestMse, fixedOperator.TestMse, duel.Deployment) : null);

        Outcome Evaluate(Snapshot snapshot) => new(snapshot.Deployment, snapshot.Cost, Mse(snapshot.Model, validation), Mse(snapshot.Model, test));
    }

    private static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;

    internal static int Updates(long budget, int parameters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        return checked((int)(budget / UpdateCost(parameters)));
    }

    private static double Square(double value) => value * value;
    internal static double Mse(Network model, Sample[] samples) => samples.Select(s => Square(model.Predict(s) - s.Y)).Average();

    internal static int[] Batches(int seed, int domain, int updates)
    {
        var random = new RandomStream(seed, domain);
        return Enumerable.Range(0, updates * BatchSize).Select(_ => random.Index(TrainSize)).ToArray();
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
