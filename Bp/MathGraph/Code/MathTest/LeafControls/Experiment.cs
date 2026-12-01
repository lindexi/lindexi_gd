namespace MathGraph.LeafControls;

internal sealed record ControlRow(string Task, int Seed, string Point, string Arm, bool Eligible,
    double ValidationMse, double TestMse, long Cost, double CheckpointValidationMse);

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int Warmup = 128;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const long Budget = 270_000;
    private static readonly int[] Seeds = [11, 23, 37, 53, 71, 89, 107, 127];
    private static readonly string[] Tasks = ["affine", "interaction", "ridge"];

    internal readonly record struct Arm(string Kind, string Point, long Budget);
    private sealed record Snapshot(Arm Arm, Network Model, double ValidationMse, long Cost);
    private sealed record Checkpoint(string Task, int Seed, double ValidationMse, Snapshot[] Branches);

    internal static ControlRow[] Run()
    {
        var checkpoints = new List<Checkpoint>();
        foreach (string task in Tasks)
        foreach (int seed in Seeds)
            checkpoints.Add(TrainAndValidate(task, seed));

        // No test samples exist until all training and validation measurements are finalized.
        return checkpoints.SelectMany(checkpoint =>
        {
            var test = Data(checkpoint.Task, TestSize, new(checkpoint.Seed, 3));
            return checkpoint.Branches.Select(branch => new ControlRow(checkpoint.Task, checkpoint.Seed,
                branch.Arm.Point, branch.Arm.Kind, true, branch.ValidationMse, Mse(branch.Model, test),
                branch.Cost, checkpoint.ValidationMse));
        }).ToArray();
    }

    private static Checkpoint TrainAndValidate(string task, int seed)
    {
        var train = Data(task, TrainSize, new(seed, 1));
        var validation = Data(task, ValidationSize, new(seed, 2));
        var checkpoint = CreateCheckpoint(seed, train);
        double checkpointMse = Mse(checkpoint, validation);
        var arms = Arms(checkpoint.Graph).ToArray();
        var batches = Batches(seed, 6, Updates(arms.Max(arm => arm.Budget), checkpoint.ParameterCount));
        var branches = arms.Select(arm =>
        {
            var model = TrainArm(arm, checkpoint, train, batches, out long cost);
            return new Snapshot(arm, model, Mse(model, validation), cost);
        }).ToArray();
        return new(task, seed, checkpointMse, branches);
    }

    internal static IEnumerable<Arm> Arms(FivePointGraph graph)
    {
        yield return new("continue", "root", Budget);
        foreach (var leaf in graph.Leaves)
            yield return new("quadratic", leaf.Id, Budget);
        yield return new("long", "forward", (1 + 2 * 3) * Budget);
        yield return new("long", "reverse", (1 + 2 * 2) * Budget);
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, 5, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static Network TrainArm(Arm arm, Network checkpoint, Sample[] train, int[] batches, out long cost)
    {
        var model = checkpoint.Fork(arm.Kind == "quadratic" ? arm.Point : null);
        int updates = Updates(arm.Budget, model.ParameterCount);
        model.Train(train, batches, BatchSize, updates, Rate);
        cost = updates * UpdateCost(model.ParameterCount);
        return model;
    }

    internal static int Updates(long budget, int parameters) => checked((int)(budget / UpdateCost(parameters)));
    private static long UpdateCost(int parameters) => (BatchSize + 1L) * parameters;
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
