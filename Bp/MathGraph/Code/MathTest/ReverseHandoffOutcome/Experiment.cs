namespace MathGraph.ReverseHandoffOutcome;

internal enum TaskAction { Expanded, ChargedFallback, FullBudgetContinue }
internal enum ValidationChoice { Candidate, Continue }

internal readonly record struct PortErrors(double Port0, double Port1)
{
    internal bool Pass => Port0 <= Experiment.PortThreshold && Port1 <= Experiment.PortThreshold;
}

internal sealed record TrainingCost(long HandoffCost, int TaskParameters, long TaskUpdateCost, int TaskUpdates,
    long TaskCost, long TotalCost, long Unspent)
{
    internal static TrainingCost WithinBudget(long handoffCost, int parameters)
    {
        long updateCost = Experiment.UpdateCost(parameters);
        int updates = (int)((Experiment.Budget - handoffCost) / updateCost);
        long taskCost = updates * updateCost;
        return new(handoffCost, parameters, updateCost, updates, taskCost, handoffCost + taskCost,
            Experiment.Budget - handoffCost - taskCost);
    }
}

internal sealed record TrialPlan(TaskAction Action, double ValidationMse, TrainingCost Cost);
internal sealed record ValidationPlan(ValidationChoice Choice, TaskAction Action, double ValidationMse, long TotalCost, long Unspent);
internal sealed record ArmPlan(int LocalUpdates, double Port0Rmse, double Port1Rmse, bool HandoffPassed,
    TrialPlan Candidate, ValidationPlan Validation);
internal sealed record LeafPlan(string Leaf, ArmPlan Short, ArmPlan Long);
internal sealed record PairPlan(string Task, int Seed, double CheckpointValidationMse, TrialPlan FullBudgetContinue, LeafPlan A, LeafPlan B);

internal sealed record ArmOutcome(ArmPlan Plan, double TestMse, double ValidationSelectedTestMse);
internal sealed record LeafOutcome(string Leaf, ArmOutcome Short, ArmOutcome Long);
internal sealed record SeedMetrics(double Mse256, double Mse512, double FullBudgetContinueMse,
    double LongMinusShort, double ShortMinusContinue, double LongMinusContinue,
    double ValidationSelected256Mse, double ValidationSelected512Mse);
internal sealed record PairOutcome(string Task, int Seed, double CheckpointValidationMse, TrialPlan FullBudgetContinue,
    LeafOutcome A, LeafOutcome B, SeedMetrics EqualWeight);

internal static class Experiment
{
    internal const int TrainSize = 96;
    internal const int CalibrationSize = 96;
    internal const int ValidationSize = 192;
    internal const int TestSize = 512;
    internal const int Warmup = 128;
    internal const int ShortUpdates = 256;
    internal const int LongUpdates = 512;
    internal const int BatchSize = 16;
    internal const double Rate = 0.035;
    internal const double GradientClipNorm = 3;
    internal const double PortThreshold = 0.10;
    internal const long Budget = 270_000;
    internal const int TrainDomain = 1;
    internal const int ValidationDomain = 2;
    internal const int TestDomain = 3;
    internal const int CalibrationDomain = 4;
    internal const int WarmupBatchDomain = 5;
    internal const int TaskBatchDomain = 6;
    internal const int LocalBatchDomain = 7;
    internal static IReadOnlyList<int> Seeds { get; } = Array.AsReadOnly<int>([223, 227, 229, 233, 239, 241, 251, 257, 263, 269, 271, 277, 281, 283, 293, 307]);
    internal static IReadOnlyList<string> Tasks { get; } = Array.AsReadOnly<string>(["affine", "interaction", "ridge"]);

    internal sealed record FrozenArm(ArmPlan Plan, Network Model)
    {
        internal ArmOutcome Evaluate(Sample[] test, double continueMse)
        {
            double candidateMse = Mse(Model, test);
            return new(Plan, candidateMse, Plan.Validation.Choice == ValidationChoice.Candidate ? candidateMse : continueMse);
        }
    }

    internal sealed record FrozenLeaf(string Leaf, FrozenArm Short, FrozenArm Long)
    {
        internal LeafPlan Plan => new(Leaf, Short.Plan, Long.Plan);
        internal LeafOutcome Evaluate(Sample[] test, double continueMse) =>
            new(Leaf, Short.Evaluate(test, continueMse), Long.Evaluate(test, continueMse));
    }

    internal sealed record FrozenPair(string Task, int Seed, double CheckpointValidationMse,
        TrialPlan FullBudgetContinue, Network ContinueModel, FrozenLeaf A, FrozenLeaf B)
    {
        internal PairPlan Plan => new(Task, Seed, CheckpointValidationMse, FullBudgetContinue, A.Plan, B.Plan);

        internal PairOutcome Evaluate(Sample[] test)
        {
            double continueMse = Mse(ContinueModel, test);
            var a = A.Evaluate(test, continueMse);
            var b = B.Evaluate(test, continueMse);
            return new(Task, Seed, CheckpointValidationMse, FullBudgetContinue, a, b, EqualWeight(a, b, continueMse));
        }
    }

    internal sealed class FrozenRun(FrozenPair[] pairs)
    {
        internal IReadOnlyList<PairPlan> Plans { get; } = Array.AsReadOnly(pairs.Select(pair => pair.Plan).ToArray());

        internal PairOutcome[] Evaluate(Func<string, int, Sample[]> createTest) =>
            pairs.Select(pair => pair.Evaluate(createTest(pair.Task, pair.Seed))).ToArray();
    }

    internal static FrozenRun Freeze(IEnumerable<string> tasks, IEnumerable<int> seeds) =>
        new((from task in tasks from seed in seeds select Decide(task, seed)).ToArray());

    internal static Sample[] TestData(string task, int seed) => Data(task, TestSize, new(seed, TestDomain));

    internal static FrozenPair Decide(string task, int seed)
    {
        var train = Data(task, TrainSize, new(seed, TrainDomain));
        var calibration = Data(task, CalibrationSize, new(seed, CalibrationDomain));
        var validation = Data(task, ValidationSize, new(seed, ValidationDomain));
        var checkpoint = CreateCheckpoint(seed, train);
        double checkpointMse = Mse(checkpoint, validation);

        var continueCost = TrainingCost.WithinBudget(0, checkpoint.ParameterCount);
        var taskBatches = Batches(seed, TaskBatchDomain, continueCost.TaskUpdates);
        var localBatches = Batches(seed, LocalBatchDomain, LongUpdates);
        var continuation = checkpoint.Copy();
        continuation.Train(train, taskBatches, BatchSize, continueCost.TaskUpdates, Rate);
        var control = new TrialPlan(TaskAction.FullBudgetContinue, Mse(continuation, validation), continueCost);

        return new(task, seed, checkpointMse, control, continuation, FitLeaf("A"), FitLeaf("B"));

        FrozenLeaf FitLeaf(string id)
        {
            var leaf = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == id);
            return new(id, TryArm(ShortUpdates), TryArm(LongUpdates));

            FrozenArm TryArm(int localUpdates)
            {
                // Each arm starts from the same checkpoint and pays its own handoff, not just the extra steps.
                var expanded = checkpoint.Expand(id, seed);
                var local = expanded.ExtractChildren(leaf);
                local.TrainLocal(checkpoint.Trace(id, train), localBatches, BatchSize, localUpdates, Rate);
                var ports = PortRmse(local, checkpoint.Trace(id, calibration));
                long handoffCost = HandoffCost(localUpdates, checkpoint.ParameterCount, local.ParameterCount);
                var model = ports.Pass ? expanded : checkpoint.Copy();
                if (ports.Pass) model.InstallChildren(local);
                var cost = TrainingCost.WithinBudget(handoffCost, model.ParameterCount);
                model.Train(train, taskBatches, BatchSize, cost.TaskUpdates, Rate);
                var candidate = new TrialPlan(ports.Pass ? TaskAction.Expanded : TaskAction.ChargedFallback,
                    Mse(model, validation), cost);
                return new(new(localUpdates, ports.Port0, ports.Port1, ports.Pass, candidate,
                    ChooseOnValidation(candidate, control)), model);
            }
        }
    }

    internal static ValidationPlan ChooseOnValidation(TrialPlan candidate, TrialPlan continuation)
    {
        bool chooseCandidate = candidate.ValidationMse < continuation.ValidationMse;
        var selected = chooseCandidate ? candidate : continuation;
        return new(chooseCandidate ? ValidationChoice.Candidate : ValidationChoice.Continue,
            selected.Action, selected.ValidationMse, candidate.Cost.TotalCost + continuation.Cost.TotalCost,
            candidate.Cost.Unspent + continuation.Cost.Unspent);
    }

    internal static SeedMetrics EqualWeight(LeafOutcome a, LeafOutcome b, double continueMse)
    {
        double shortMse = (a.Short.TestMse + b.Short.TestMse) / 2;
        double longMse = (a.Long.TestMse + b.Long.TestMse) / 2;
        return new(shortMse, longMse, continueMse, longMse - shortMse, shortMse - continueMse, longMse - continueMse,
            (a.Short.ValidationSelectedTestMse + b.Short.ValidationSelectedTestMse) / 2,
            (a.Long.ValidationSelectedTestMse + b.Long.ValidationSelectedTestMse) / 2);
    }

    internal static Network CreateCheckpoint(int seed, Sample[] train)
    {
        var checkpoint = Network.Create(seed);
        checkpoint.Train(train, Batches(seed, WarmupBatchDomain, Warmup), BatchSize, Warmup, Rate);
        return checkpoint;
    }

    internal static PortErrors PortRmse(Network local, LeafTrace[] calibration)
    {
        var sum = new double[2];
        foreach (var trace in calibration)
        {
            var predicted = local.PredictPorts(trace.Inputs);
            for (int o = 0; o < sum.Length; o++) sum[o] += Square(predicted[o] - trace.Outputs[o]);
        }
        return new(Math.Sqrt(sum[0] / calibration.Length), Math.Sqrt(sum[1] / calibration.Length));
    }

    internal static long HandoffCost(int updates, int rootParameters, int subgraphParameters) =>
        (TrainSize + CalibrationSize) * (long)rootParameters + updates * UpdateCost(subgraphParameters) +
        CalibrationSize * (long)subgraphParameters;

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
