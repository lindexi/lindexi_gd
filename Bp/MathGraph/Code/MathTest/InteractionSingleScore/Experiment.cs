namespace MathGraph.InteractionSingleScore;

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
    internal const int RandomPointDomain = 30;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [613, 617, 619, 631, 641, 643, 647, 653, 659, 661, 673, 677, 683, 691, 701, 709]);

    internal sealed record Checkpoint(int Step, Network Model);
    internal sealed record Handoff(double CalibrationRmse, bool Passed, HandoffCost Cost, Network Deployment);
    internal sealed record Arm(string? Point, bool? Passed, double? CalibrationRmse, HandoffCost? Handoff, TrainingCost Cost, Network Model);
    internal sealed record LockedTrial(int Seed, Checkpoint Checkpoint, LeafScores Scores,
        Arm Score, Arm FixedE, Arm Random, Arm Continue, Arm FreeSamePoint);

    internal static ScoreReport Run()
    {
        var locked = Seeds.SelectMany(TrainAndLock).ToArray();
        // The holdouts cannot affect any choice, handoff, or training length.
        return ScoreReport.Create(locked.GroupBy(trial => trial.Seed).SelectMany(group =>
        {
            var validation = Data(group.Key, ValidationDomain, ValidationSize);
            var test = Data(group.Key, TestDomain, TestSize);
            return group.Select(trial => Observe(trial, validation, test));
        }).ToArray());
    }

    internal static LockedTrial[] TrainAndLock(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var calibration = Data(seed, CalibrationDomain, CalibrationSize);
        var batches = Batches(seed, TaskDomain, Updates(Budget, RootParameters));
        string randomPoint = Scoring.Points[new RandomStream(seed, RandomPointDomain).Index(Scoring.Points.Count)];
        return CreateCheckpoints(seed, train).Select(checkpoint =>
        {
            var root = checkpoint.Model;
            var scores = Scoring.AtCheckpoint(root, train);
            string winner = scores.Winner();
            return new LockedTrial(seed, checkpoint, scores,
                TryReplace(winner, seed, root, train, calibration, batches, Scoring.Cost),
                TryReplace("E", seed, root, train, calibration, batches, 0),
                TryReplace(randomPoint, seed, root, train, calibration, batches, 0),
                Continue(root, train, batches),
                TryReplace(winner, seed, root, train, calibration, batches, 0));
        }).ToArray();
    }

    internal static Checkpoint[] CreateCheckpoints(int seed, Sample[] train)
    {
        var model = Network.Create(seed);
        var warmup = Batches(seed, WarmupDomain, LateCheckpoint);
        model.Train(train, warmup, EarlyCheckpoint);
        var early = model.Fork();
        model.Train(train, warmup.AsSpan(EarlyCheckpoint * BatchSize), LateCheckpoint - EarlyCheckpoint);
        return [new(EarlyCheckpoint, early), new(LateCheckpoint, model)];
    }

    private static Arm TryReplace(string point, int seed, Network checkpoint, Sample[] train, Sample[] calibration,
        int[] taskBatches, long selectionCost)
    {
        var handoff = PrepareHandoff(point, seed, checkpoint, train, calibration);
        var cost = TrainTask(handoff.Deployment, train, taskBatches, selectionCost, handoff.Cost.Total);
        return new(point, handoff.Passed, handoff.CalibrationRmse, handoff.Cost, cost, handoff.Deployment);
    }

    internal static Handoff PrepareHandoff(string point, int seed, Network checkpoint, Sample[] train, Sample[] calibration)
    {
        var module = FivePointGraph.Template(point + "/");
        var expanded = checkpoint.Expand(point, seed, module);
        var local = expanded.ExtractChildren(module);
        var trainTrace = checkpoint.Trace(point, train);
        var calibrationTrace = checkpoint.Trace(point, calibration);
        local.TrainLocal(trainTrace, Batches(seed, LocalDomain, LocalUpdates));
        double portRmse = PortRmse(local, calibrationTrace);
        var cost = new HandoffCost((train.Length + calibration.Length) * (long)checkpoint.ParameterCount,
            LocalUpdates, LocalUpdates * UpdateCost(local.ParameterCount), calibration.Length * (long)local.ParameterCount);
        bool passed = portRmse <= PortThreshold;
        if (passed) expanded.InstallChildren(local);
        return new(portRmse, passed, cost, passed ? expanded : checkpoint.Fork());
    }

    private static Arm Continue(Network checkpoint, Sample[] train, int[] batches)
    {
        var model = checkpoint.Fork();
        var cost = TrainTask(model, train, batches, 0, 0);
        return new(null, null, null, null, cost, model);
    }

    private static TrainingCost TrainTask(Network model, Sample[] train, int[] batches, long selectionCost, long handoffCost)
    {
        long updateCost = UpdateCost(model.ParameterCount);
        int updates = Updates(Budget - selectionCost - handoffCost, model.ParameterCount);
        model.Train(train, batches, updates);
        return new(Budget, model.ParameterCount, updates, updateCost, selectionCost, handoffCost);
    }

    internal static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        return new(trial.Seed, trial.Checkpoint.Step, trial.Scores, Mse(trial.Checkpoint.Model, validation),
            Evaluate(trial.Score), Evaluate(trial.FixedE), Evaluate(trial.Random), Evaluate(trial.Continue), Evaluate(trial.FreeSamePoint));

        ArmResult Evaluate(Arm arm) => new(arm.Point, arm.Passed, arm.CalibrationRmse,
            arm.Passed switch { true => "replacement", false => "rootFallback", null => "rootContinue" },
            arm.Handoff, arm.Cost, Mse(arm.Model, validation), Mse(arm.Model, test));
    }

    private static double PortRmse(Network local, LeafTrace[] calibration)
    {
        double sum = 0;
        foreach (var trace in calibration)
            sum += Square(local.PredictPorts(trace.Inputs)[0] - trace.Outputs[0]);
        return Math.Sqrt(sum / calibration.Length);
    }

    private static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
    internal static int Updates(long budget, int parameters) => checked((int)(budget / UpdateCost(parameters)));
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
            double y = linear + 1.1 * x0 * x1 + 0.45 * (x0 * x0 - x1 * x1);
            return new Sample(x0, x1, y);
        }).ToArray();
    }
}
