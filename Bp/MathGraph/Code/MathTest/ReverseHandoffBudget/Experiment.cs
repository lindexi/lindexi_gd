namespace MathGraph.ReverseHandoffBudget;

internal enum Outcome { Pass, OnlyPort0Fails, OnlyPort1Fails, BothFail }

internal sealed record Observation(string Task, int Seed, string Leaf, int Updates, double[] PortRmse,
    Outcome Outcome, long HandoffCost);

internal sealed record BudgetArm(int Updates, long HandoffCost, long AddedCostVs128, bool ExceedsBudget,
    long BudgetRemaining, long WholeGraphUpdateCost, long PotentialWholeGraphUpdates, long UnspentAfterPotentialUpdates)
{
    internal static BudgetArm Calculate(int updates, int rootParameters, int subgraphParameters, int expandedParameters)
    {
        long cost = Experiment.HandoffCost(updates, rootParameters, subgraphParameters);
        long balance = Experiment.Budget - cost;
        long updateCost = Experiment.UpdateCost(expandedParameters);
        long possibleUpdates = Math.Max(0, balance) / updateCost;
        return new(updates, cost, cost - Experiment.HandoffCost(Experiment.BudgetBaseline, rootParameters, subgraphParameters),
            balance < 0, balance, updateCost, possibleUpdates, Math.Max(0, balance) - possibleUpdates * updateCost);
    }
}

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int Warmup = 128;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const double GradientClipNorm = 3;
    internal const double PortThreshold = 0.10;
    internal const int BudgetBaseline = 128;
    internal const long Budget = 270_000;
    internal const int TrainDomain = 1;
    internal const int CalibrationDomain = 4;
    internal const int WarmupBatchDomain = 5;
    internal const int LocalBatchDomain = 7;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>([131, 137, 139, 149, 151, 157, 163, 167, 173, 179, 181, 191, 193, 197, 199, 211]);
    internal static IReadOnlyList<string> Tasks { get; } = Array.AsReadOnly<string>(["affine", "interaction", "ridge"]);
    internal static IReadOnlyList<int> Checkpoints { get; } = Array.AsReadOnly<int>([0, BudgetBaseline, 256, 512]);

    internal static Observation[] Run(int seed, string task)
    {
        var train = Data(task, TrainSize, new(seed, TrainDomain));
        var calibration = Data(task, CalibrationSize, new(seed, CalibrationDomain));
        var checkpoint = CreateCheckpoint(seed, train);
        var localBatches = Batches(seed, LocalBatchDomain, Checkpoints[^1]);
        return checkpoint.Graph.Leaves.Where(leaf => leaf.Id is "A" or "B").SelectMany(leaf =>
        {
            var local = checkpoint.Expand(leaf.Id, seed).ExtractChildren(leaf);
            return Observe(task, seed, leaf.Id, checkpoint.ParameterCount, local, checkpoint.Trace(leaf.Id, train),
                checkpoint.Trace(leaf.Id, calibration), localBatches);
        }).ToArray();
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupBatchDomain, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static Observation[] Observe(string task, int seed, string leaf, int rootParameters, Network local,
        LeafTrace[] trainTrace, LeafTrace[] calibrationTrace, int[] batches)
    {
        var rows = new Observation[Checkpoints.Count];
        int previous = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            int updates = Checkpoints[i];
            // Each observation reads the same trajectory; calibration cannot change weights or the batch prefix.
            int segment = updates - previous;
            if (segment > 0)
                local.TrainLocal(trainTrace, batches.AsSpan(previous * BatchSize, segment * BatchSize), BatchSize, segment, Rate);
            double[] rmse = PortRmse(local, calibrationTrace);
            rows[i] = new(task, seed, leaf, updates, rmse, Classify(rmse[0], rmse[1]),
                HandoffCost(updates, rootParameters, local.ParameterCount));
            previous = updates;
        }
        return rows;
    }

    internal static Outcome Classify(double port0, double port1) => (port0 <= PortThreshold, port1 <= PortThreshold) switch
    {
        (true, true) => Outcome.Pass,
        (false, true) => Outcome.OnlyPort0Fails,
        (true, false) => Outcome.OnlyPort1Fails,
        (false, false) => Outcome.BothFail
    };

    internal static double[] PortRmse(Network local, LeafTrace[] calibration)
    {
        var sum = new double[2];
        foreach (var trace in calibration)
        {
            var predicted = local.PredictPorts(trace.Inputs);
            for (int o = 0; o < sum.Length; o++) sum[o] += Square(predicted[o] - trace.Outputs[o]);
        }
        return sum.Select(s => Math.Sqrt(s / calibration.Length)).ToArray();
    }

    internal static long HandoffCost(int updates, int rootParameters, int subgraphParameters) =>
        (TrainSize + CalibrationSize) * (long)rootParameters + updates * UpdateCost(subgraphParameters) +
        CalibrationSize * (long)subgraphParameters;

    internal static long DiagnosticCost(int finalUpdates, int calibrationPasses, int rootParameters, int subgraphParameters) =>
        HandoffCost(finalUpdates, rootParameters, subgraphParameters) + (calibrationPasses - 1L) * CalibrationSize * subgraphParameters;

    internal static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
    private static double Square(double value) => value * value;

    internal static int[] Batches(int seed, int domain, int updates)
    {
        var stream = new RandomStream(seed, domain);
        return Enumerable.Range(0, updates * BatchSize).Select(_ => stream.Index(TrainSize)).ToArray();
    }

    internal static Sample[] Data(string task, int count, RandomStream random) => Enumerable.Range(0, count).Select(_ =>
    {
        double x0 = 2 * random.Uniform() - 1;
        double x1 = 2 * random.Uniform() - 1;
        double linear = 0.25 + 0.65 * x0 - 0.35 * x1;
        double y = task switch
        {
            "affine" => linear,
            "interaction" => linear + 1.1 * x0 * x1 + 0.45 * (x0 * x0 - x1 * x1),
            "ridge" => linear + 0.65 * Math.Tanh(4 * x0 - 2 * x1) - 0.4 * Math.Tanh(3 * x1 + x0),
            _ => throw new ArgumentOutOfRangeException(nameof(task))
        };
        return new Sample(x0, x1, y);
    }).ToArray();
}
