namespace MathGraph.LeafHandoff;

internal sealed record HandoffRow(string Task, int Seed, string Point, string Arm, bool Eligible,
    double? ValidationMse, double? TestMse, long Cost, double CheckpointValidationMse, double[] PortRmse, long HandoffCost);

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int Warmup = 128;
    internal const int LocalUpdates = 128;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const long Budget = 270_000;
    private const int CalibrationSize = 96;
    private const double PortThreshold = 0.10;
    private static readonly int[] Seeds = [11, 23, 37, 53, 71, 89, 107, 127];
    private static readonly string[] Tasks = ["affine", "interaction", "ridge"];

    internal sealed record Snapshot(HandoffRow Row, Network? Model);

    internal static HandoffRow[] Run()
    {
        var decisions = new List<Snapshot>();
        foreach (string task in Tasks)
        foreach (int seed in Seeds)
            decisions.AddRange(Decide(task, seed));

        // Test data is only constructed after the entire candidate set and its validation metrics are frozen.
        return decisions.GroupBy(s => (s.Row.Task, s.Row.Seed)).SelectMany(group =>
        {
            var test = Data(group.Key.Task, TestSize, new(group.Key.Seed, 3));
            return group.Select(s => s.Model is { } model ? s.Row with { TestMse = Mse(model, test) } : s.Row);
        }).ToArray();
    }

    internal static Snapshot[] Decide(string task, int seed)
    {
        var train = Data(task, TrainSize, new(seed, 1));
        var validation = Data(task, ValidationSize, new(seed, 2));
        var calibration = Data(task, CalibrationSize, new(seed, 4));
        var checkpoint = CreateCheckpoint(seed, train);
        double checkpointMse = Mse(checkpoint, validation);
        var localBatches = Batches(seed, 7, LocalUpdates);
        var taskBatches = Batches(seed, 6, (int)(Budget / UpdateCost(44)));
        return checkpoint.Graph.Leaves.Select(leaf => TryLeaf(task, seed, leaf, checkpoint, train, validation,
            calibration, checkpointMse, localBatches, taskBatches)).ToArray();
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, 5, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static Snapshot TryLeaf(string task, int seed, Leaf leaf, Network checkpoint, Sample[] train,
        Sample[] validation, Sample[] calibration, double checkpointMse, int[] localBatches, int[] taskBatches)
    {
        var expanded = checkpoint.Expand(leaf.Id, seed);
        var local = expanded.ExtractChildren(leaf);
        var trainTrace = checkpoint.Trace(leaf.Id, train);
        var calibrationTrace = checkpoint.Trace(leaf.Id, calibration);
        local.TrainLocal(trainTrace, localBatches, BatchSize, LocalUpdates, Rate);
        double[] portRmse = PortRmse(local, calibrationTrace, leaf.Outputs);
        long handoffCost = HandoffCost(checkpoint.ParameterCount, local.ParameterCount);
        bool eligible = portRmse.All(rmse => rmse <= PortThreshold);
        var row = new HandoffRow(task, seed, leaf.Id, "expand", eligible, null, null, handoffCost, checkpointMse, portRmse, handoffCost);
        if (!eligible) return new(row, null);

        expanded.InstallChildren(local);
        long updateCost = UpdateCost(expanded.ParameterCount);
        int updates = (int)((Budget - handoffCost) / updateCost);
        expanded.Train(train, taskBatches, BatchSize, updates, Rate);
        return new(row with { ValidationMse = Mse(expanded, validation), Cost = handoffCost + updates * updateCost }, expanded);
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

    internal static long HandoffCost(int checkpointParameters, int localParameters) =>
        (TrainSize + CalibrationSize) * (long)checkpointParameters + LocalUpdates * UpdateCost(localParameters) +
        CalibrationSize * (long)localParameters;

    internal static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
    private static double Square(double value) => value * value;
    internal static double Mse(Network model, Sample[] samples) => samples.Select(s => Square(model.Predict(s) - s.Y)).Average();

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
