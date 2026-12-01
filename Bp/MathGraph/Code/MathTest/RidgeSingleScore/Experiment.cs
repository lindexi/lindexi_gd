namespace MathGraph.RidgeSingleScore;

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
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
    internal const int ReplacementInitializationDomain = 24;
    internal const int RandomProposalDomain = 30;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [613, 617, 619, 631, 641, 643, 647, 653, 659, 661, 673, 677, 683, 691, 701, 709]);

    internal sealed record Checkpoint(int WarmupUpdates, Network Model);
    internal sealed record Handoff(double[] PortRmse, bool Passed, HandoffCost Cost, Network Deployment);
    internal sealed record TrainedArm(string? Proposal, Handoff? Handoff, Network Model, TrainingCost Cost);
    internal sealed record LockedTrial(Checkpoint Checkpoint, LeafScores Scores, TrainedArm PaidScore,
        TrainedArm FixedE, TrainedArm Random, TrainedArm Continue, TrainedArm FreeSamePointDiagnostic);
    internal sealed record LockedSeed(int Seed, LockedTrial Early, LockedTrial Late);

    internal static ScoreReport Run()
    {
        var trials = Seeds.Select(TrainAndLock).ToArray();
        // Generate the holdouts only after all seeds and both checkpoints have been locked.
        var rows = trials.Select(trial =>
        {
            var validation = Data(trial.Seed, ValidationDomain, ValidationSize);
            var test = Data(trial.Seed, TestDomain, TestSize);
            return new SeedResult(trial.Seed, Observe(trial.Early, validation, test), Observe(trial.Late, validation, test));
        }).ToArray();
        return ScoreReport.Create(rows);
    }

    internal static LockedSeed TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var (early, late) = CreateCheckpoints(seed, train);
        var taskBatches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        string randomPoint = SingleScore.Points[new RandomStream(seed, RandomProposalDomain).Index(SingleScore.Points.Count)];
        return new(seed, Lock(early), Lock(late));

        LockedTrial Lock(Checkpoint checkpoint)
        {
            var model = checkpoint.Model;
            var scores = SingleScore.Evaluate(model, train);
            return new(checkpoint, scores,
                TrainArm(scores.Winner, SingleScore.Cost, seed, model, train, calibration, taskBatches),
                TrainArm("E", 0, seed, model, train, calibration, taskBatches),
                TrainArm(randomPoint, 0, seed, model, train, calibration, taskBatches),
                TrainArm(null, 0, seed, model, train, calibration, taskBatches),
                TrainArm(scores.Winner, 0, seed, model, train, calibration, taskBatches));
        }
    }

    internal static (Checkpoint Early, Checkpoint Late) CreateCheckpoints(int seed, Sample[] train)
    {
        var trajectory = Network.Create(seed);
        var batches = Batches(seed, WarmupDomain, LateCheckpoint);
        trajectory.Train(train, batches, BatchSize, EarlyCheckpoint, Rate);
        var early = new Checkpoint(EarlyCheckpoint, trajectory.Fork());
        trajectory.Train(train, batches.AsSpan(EarlyCheckpoint * BatchSize), BatchSize, LateCheckpoint - EarlyCheckpoint, Rate);
        return (early, new(LateCheckpoint, trajectory));
    }

    internal static TrainedArm TrainArm(string? point, long scoreCost, int seed, Network checkpoint, Sample[] train,
        Sample[] calibration, int[] taskBatches)
    {
        var handoff = point is null ? null : PrepareHandoff(point, seed, checkpoint, train, calibration);
        var model = handoff?.Deployment ?? checkpoint.Fork();
        long handoffCost = handoff?.Cost.Total ?? 0;
        long updateCost = UpdateCost(model.ParameterCount);
        int updates = Updates(Budget - scoreCost - handoffCost, model.ParameterCount);
        model.Train(train, taskBatches, BatchSize, updates, Rate);
        return new(point, handoff, model, new(Budget, model.ParameterCount, scoreCost, handoffCost, updates, updateCost));
    }

    private static Handoff PrepareHandoff(string point, int seed, Network checkpoint, Sample[] train, Sample[] calibration)
    {
        var leaf = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == point);
        var module = FivePointGraph.Template(point + "/");
        var expanded = checkpoint.Expand(point, seed, module);
        var local = expanded.ExtractChildren(module);
        var trainTrace = checkpoint.Trace(point, train);
        var calibrationTrace = checkpoint.Trace(point, calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates), BatchSize, LocalUpdates, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace, leaf.Outputs);
        var cost = new HandoffCost((train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount);
        bool passed = PassesGate(portRmse);
        if (passed) expanded.InstallChildren(local);
        return new(portRmse, passed, cost, passed ? expanded : checkpoint.Fork());
    }

    internal static bool PassesGate(double[] portRmse) => portRmse.All(rmse => rmse <= PortThreshold);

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

    private static CheckpointResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Checkpoint.WarmupUpdates, trial.Scores, Mse(trial.Checkpoint.Model, validation), Mse(trial.Checkpoint.Model, test),
            Evaluate(trial.PaidScore), Evaluate(trial.FixedE), Evaluate(trial.Random), Evaluate(trial.Continue),
            Evaluate(trial.FreeSamePointDiagnostic));

        ArmResult Evaluate(TrainedArm arm) => new(arm.Proposal, arm.Handoff?.PortRmse, arm.Handoff?.Passed,
            arm.Handoff is { Passed: false }, arm.Handoff?.Passed == true ? arm.Proposal + "Replacement" : "root",
            arm.Handoff?.Cost, arm.Cost, Mse(arm.Model, validation), Mse(arm.Model, test));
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
