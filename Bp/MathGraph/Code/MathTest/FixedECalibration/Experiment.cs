namespace MathGraph.FixedECalibration;

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int Warmup = 128;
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
    internal const int HistoricalCalibrationDomain = 4;
    internal const int WarmupDomain = 5;
    internal const int TaskDomain = 6;
    internal const int LocalDomain = 7;
    internal const int ExpansionInitializationDomain = 24;
    internal const int NewCalibrationDomain = 31;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>(
        [311, 313, 317, 331, 337, 347, 349, 353, 359, 367, 373, 379, 383, 389, 397, 401]);

    internal sealed record Prepared(Network Checkpoint, Network FittedExpansion, Network FittedLocal, Sample[] Train, int[] TaskBatches);
    internal sealed record Calibration(int Domain, double[] PortRmse)
    {
        internal bool Passed => Passes(PortRmse);
    }
    internal sealed record Snapshot(Network Model, TrainingCost Cost);
    internal sealed record LockedView(Calibration Calibration, Snapshot Deployment);
    internal sealed record LockedTrial(int Seed, HandoffCost Handoff, LockedView Domain4, LockedView Domain31,
        Snapshot ChangeFamily, Snapshot ContinueRoot);

    internal static CalibrationReport Run()
    {
        var trials = Seeds.Select(TrainAndLock).ToArray();
        // Holdouts cannot influence the gate, the deployed model, or training length.
        return CalibrationReport.Create(trials.Select(trial => Observe(trial,
            Data(trial.Seed, ValidationDomain, ValidationSize), Data(trial.Seed, TestDomain, TestSize))).ToArray());
    }

    internal static LockedTrial TrainAndLock(int seed)
    {
        var prepared = Prepare(seed);
        var calibration4 = Calibrate(prepared, seed, HistoricalCalibrationDomain);
        var calibration31 = Calibrate(prepared, seed, NewCalibrationDomain);
        var handoff = HandoffFor(prepared);
        return new(seed, handoff, Deploy(prepared, calibration4, handoff), Deploy(prepared, calibration31, handoff),
            TrainTask(prepared.Checkpoint.Fork(quadraticE: true), prepared, upfront: 0),
            TrainTask(prepared.Checkpoint.Fork(), prepared, upfront: 0));
    }

    internal static Prepared Prepare(int seed)
    {
        var train = Data(seed, TrainDomain, TrainSize);
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupDomain, Warmup), BatchSize, Warmup, Rate);
        var expanded = checkpoint.ExpandE(seed);
        var local = expanded.ExtractEChildren();
        local.TrainLocal(checkpoint.TraceE(train.Select(sample => sample.Input)),
            Batches(seed, LocalDomain, LocalUpdates), BatchSize, LocalUpdates, Rate);
        expanded.InstallChildren(local);
        return new(checkpoint, expanded, local, train, Batches(seed, TaskDomain, Updates(Budget, checkpoint.ParameterCount)));
    }

    internal static Calibration Calibrate(Prepared prepared, int seed, int domain)
    {
        var trace = prepared.Checkpoint.TraceE(Inputs(seed, domain, CalibrationSize));
        return new(domain, PortRmse(prepared.FittedLocal, trace));
    }

    internal static double[] PortRmse(Network local, LeafTrace[] calibration)
    {
        var sum = new double[calibration[0].Outputs.Length];
        foreach (var trace in calibration)
        {
            var predicted = local.PredictPorts(trace.Inputs);
            for (int o = 0; o < sum.Length; o++) sum[o] += Square(predicted[o] - trace.Outputs[o]);
        }
        return sum.Select(s => Math.Sqrt(s / calibration.Length)).ToArray();
    }

    internal static bool Passes(double[] portRmse) => portRmse.All(rmse => rmse <= PortThreshold);

    internal static HandoffCost HandoffFor(Prepared prepared) => new(
        (prepared.Train.Length + CalibrationSize) * (long)prepared.Checkpoint.ParameterCount, LocalUpdates,
        LocalUpdates * UpdateCost(prepared.FittedLocal.ParameterCount), CalibrationSize * (long)prepared.FittedLocal.ParameterCount);

    internal static LockedView Deploy(Prepared prepared, Calibration calibration, HandoffCost handoff)
    {
        var model = calibration.Passed ? prepared.FittedExpansion.Fork() : prepared.Checkpoint.Fork();
        return new(calibration, TrainTask(model, prepared, handoff.Total));
    }

    internal static Snapshot TrainTask(Network model, Prepared prepared, long upfront)
    {
        long updateCost = UpdateCost(model.ParameterCount);
        int updates = Updates(Budget - upfront, model.ParameterCount);
        model.Train(prepared.Train, prepared.TaskBatches, BatchSize, updates, Rate);
        return new(model, new(Budget, model.ParameterCount, updates, updateCost, updates * updateCost, upfront));
    }

    internal static SeedResult Observe(LockedTrial trial, Sample[] validation, Sample[] test)
    {
        var view4 = Evaluate(trial.Domain4.Deployment);
        var view31 = Evaluate(trial.Domain31.Deployment);
        bool? sameDecisionBitwiseEqual = null;
        if (trial.Domain4.Calibration.Passed == trial.Domain31.Calibration.Passed)
        {
            sameDecisionBitwiseEqual = view4.Outcome.Cost == view31.Outcome.Cost &&
                SameBits(view4.Validation, view31.Validation) && SameBits(view4.Test, view31.Test) &&
                SameBits(view4.Outcome.ValidationMse, view31.Outcome.ValidationMse) &&
                SameBits(view4.Outcome.TestMse, view31.Outcome.TestMse);
            if (sameDecisionBitwiseEqual != true)
                throw new InvalidOperationException($"Calibration isolation failed for seed {trial.Seed}.");
        }

        return new(trial.Seed, MakeView(trial.Domain4.Calibration, view4.Outcome), MakeView(trial.Domain31.Calibration, view31.Outcome),
            trial.Handoff, Evaluate(trial.ChangeFamily).Outcome, Evaluate(trial.ContinueRoot).Outcome, sameDecisionBitwiseEqual);

        static ViewResult MakeView(Calibration calibration, Outcome outcome) =>
            new(calibration.Domain, calibration.PortRmse, calibration.Passed, calibration.Passed ? "expanded" : "rootFallback", outcome);

        (Outcome Outcome, double[] Validation, double[] Test) Evaluate(Snapshot snapshot)
        {
            var validationPredictions = validation.Select(sample => snapshot.Model.Predict(sample.Input)).ToArray();
            var testPredictions = test.Select(sample => snapshot.Model.Predict(sample.Input)).ToArray();
            return (new(snapshot.Cost, Mse(validationPredictions, validation), Mse(testPredictions, test)),
                validationPredictions, testPredictions);
        }
    }

    internal static bool SameBits(ReadOnlySpan<double> first, ReadOnlySpan<double> second)
    {
        if (first.Length != second.Length) return false;
        for (int i = 0; i < first.Length; i++)
            if (!SameBits(first[i], second[i])) return false;
        return true;
    }

    private static bool SameBits(double first, double second) =>
        BitConverter.DoubleToInt64Bits(first) == BitConverter.DoubleToInt64Bits(second);

    private static double Mse(double[] predictions, Sample[] samples) =>
        predictions.Select((prediction, i) => Square(prediction - samples[i].Y)).Average();

    private static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
    private static int Updates(long budget, int parameters) => checked((int)(budget / UpdateCost(parameters)));
    private static double Square(double value) => value * value;

    internal static int[] Batches(int seed, int domain, int updates)
    {
        var stream = new RandomStream(seed, domain);
        return Enumerable.Range(0, updates * BatchSize).Select(_ => stream.Index(TrainSize)).ToArray();
    }

    internal static Input[] Inputs(int seed, int domain, int count)
    {
        var random = new RandomStream(seed, domain);
        return Enumerable.Range(0, count).Select(_ => new Input(2 * random.Uniform() - 1, 2 * random.Uniform() - 1)).ToArray();
    }

    internal static Sample[] Data(int seed, int domain, int count) => Inputs(seed, domain, count).Select(input =>
    {
        double x0 = input.X0;
        double x1 = input.X1;
        double linear = 0.25 + 0.65 * x0 - 0.35 * x1;
        double y = linear + 0.65 * Math.Tanh(4 * x0 - 2 * x1) - 0.4 * Math.Tanh(3 * x1 + x0);
        return new Sample(input, y);
    }).ToArray();
}
