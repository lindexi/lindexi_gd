using MathGraph.StructureSelection;

namespace MathGraph.OperatorVsExpansion;

/// <summary>A trained branch and its initial and held-out task diagnostics.</summary>
public sealed record Result(string Arm, string? ExpansionPoint, string? OperatorPoint, int Leaves, int Edges,
    int Parameters, int QuadraticCoefficients, int UpdatedChildren, int UpdatedCoefficients, int Updates,
    long TrainingCost, long SelectionCost, double InitialValidationMse, double InitialDriftRmse,
    double ValidationMse, double TestMse)
{
    public long TotalCost => TrainingCost + SelectionCost;
}

/// <summary>A candidate's training-only novelty score in stable point order.</summary>
public sealed record PointScore(string Point, double Score);

/// <summary>A same-task, seed and direction pair, with validation decisions made before the test pass.</summary>
public sealed record Trial(string Task, int Seed, string Direction, string RandomPoint, string ScoredPoint,
    IReadOnlyList<PointScore> Scores, double CheckpointValidationMse, long JacobianCost, long NoveltyCost,
    string FixedUpdateValidationWinner, string FactorialBudgetValidationWinner, string SearchValidationWinner,
    IReadOnlyList<Result> Results);

/// <summary>All measurements and the frozen comparison protocol.</summary>
public sealed record Study(int TrainSize, int ValidationSize, int TestSize, int WarmupUpdates, int BatchSize,
    int FixedUpdates, double LearningRate, long FactorialBudget, long SearchBudget, IReadOnlyList<Trial> Trials);

/// <summary>Deterministic paired comparison of graph expansion and one quadratic operator.</summary>
public static class Experiment
{
    private const int TrainSize = 96;
    private const int ValidationSize = 192;
    private const int TestSize = 512;
    private const int Warmup = 128;
    private const int BatchSize = 16;
    private const int FixedUpdates = 96;
    private const double Rate = 0.035;
    private const long FactorialBudget = 76_000;
    private const long SearchBudget = 270_000;
    private static readonly int[] Seeds = [11, 23, 37, 53, 71, 89, 107, 127];
    private static readonly string[] Tasks = ["affine", "interaction", "ridge"];

    private sealed record Snapshot(Result Metrics, Network Model);
    private sealed record Decision(string Task, int Seed, bool Forward, string RandomPoint, string ScoredPoint,
        PointScore[] Scores, double CheckpointMse, long Jacobian, long Novelty, string FixedWinner,
        string BudgetWinner, string SearchWinner, Snapshot[] Snapshots)
    {
        internal Trial Report(Sample[] test)
        {
            var results = Snapshots.Select(s => s.Metrics with { TestMse = Mse(s.Model, test) }).ToArray();
            return new(Task, Seed, Forward ? "forward" : "reverse", RandomPoint, ScoredPoint, Array.AsReadOnly(Scores),
                CheckpointMse, Jacobian, Novelty, FixedWinner, BudgetWinner, SearchWinner, Array.AsReadOnly(results));
        }
    }

    /// <summary>Runs every fixed task, seed and direction without reading external data.</summary>
    public static Study Run()
    {
        var decisions = new List<Decision>();
        foreach (string task in Tasks)
        foreach (int seed in Seeds)
        {
            var train = Data(task, TrainSize, new(seed, 1));
            var validation = Data(task, ValidationSize, new(seed, 2));
            var checkpoint = Network.Create(seed);
            checkpoint.Train(train, Batches(seed, 5, Warmup), BatchSize, Warmup, Rate);
            var candidates = checkpoint.Graph.Leaves;
            var linearization = checkpoint.Linearize(train, candidates);
            var batches = Batches(seed, 6, (int)(SearchBudget / UpdateCost(checkpoint)));
            decisions.Add(Compare(task, seed, true, checkpoint, linearization, train, validation, batches));
            decisions.Add(Compare(task, seed, false, checkpoint, linearization, train, validation, batches));
        }
        var trials = decisions.GroupBy(d => (d.Task, d.Seed)).SelectMany(group =>
        {
            var test = Data(group.Key.Task, TestSize, new(group.Key.Seed, 3));
            return group.Select(d => d.Report(test));
        }).ToArray();
        return new(TrainSize, ValidationSize, TestSize, Warmup, BatchSize, FixedUpdates, Rate,
            FactorialBudget, SearchBudget, Array.AsReadOnly(trials));
    }

    private static Decision Compare(string task, int seed, bool forward, Network checkpoint, Linearization linearization,
        Sample[] train, Sample[] validation, int[] batches)
    {
        var legal = checkpoint.Graph.Leaves.Where(l => (l.Inputs == 2) == forward).ToArray();
        var scores = legal.Select(l => new PointScore(l.Id, MathGraph.OperatorNovelty.NoveltyScore.Compute(linearization.Residual,
            linearization.Existing, linearization.Added[l.Id]))).ToArray();
        if (scores.Any(s => !double.IsFinite(s.Score)))
            throw new InvalidOperationException("Operator novelty scores must be finite.");
        string scoredPoint = scores.OrderByDescending(s => s.Score).ThenBy(s => s.Point, StringComparer.Ordinal).First().Point;
        string randomPoint = legal[new RandomStream(seed, forward ? 7 : 8).Index(legal.Length)].Id;
        var checkpointValidation = validation.Select(checkpoint.Predict).ToArray();
        double checkpointMse = validation.Select((s, i) => Square(s.Y - checkpointValidation[i])).Average();
        int p = checkpoint.ParameterCount;
        long jacobian = (long)train.Length * (p + checkpoint.Graph.Leaves.Sum(l => l.Outputs));
        long novelty = legal.Sum(l => (long)train.Length * (p + l.Outputs) * (p + l.Outputs));
        long selection = jacobian + novelty;

        var fixedUpdates = new List<Snapshot>();
        var factorialBudget = new List<Snapshot>();
        foreach (var (arm, initial) in new (string, Network)[]
        {
            ("root-base", checkpoint), ("root-operator", checkpoint.Fork(operatorPoint: randomPoint)),
            ("expanded-base", checkpoint.Fork(expansion: randomPoint, seed: seed)),
            ("expanded-operator", checkpoint.Fork(randomPoint, randomPoint + "/C", seed))
        })
        {
            fixedUpdates.Add(Fit("updates/" + arm, initial, FixedUpdates, 0));
            factorialBudget.Add(Fit("budget/" + arm, initial, Affordable(initial, FactorialBudget), 0));
        }

        var scored = checkpoint.Fork(operatorPoint: scoredPoint);
        var random = checkpoint.Fork(operatorPoint: randomPoint);
        int scoredUpdates = Affordable(scored, SearchBudget - selection);
        var search = new[]
        {
            Fit("search/base", checkpoint, Affordable(checkpoint, SearchBudget), 0),
            Fit("search/random", random, Affordable(random, SearchBudget), 0),
            Fit("search/scored", scored, scoredUpdates, selection)
        };
        var equalStepRandom = Fit("search/random-matched-updates", random, scoredUpdates, 0);
        string fixedWinner = Winner(fixedUpdates);
        string budgetWinner = Winner(factorialBudget);
        string searchWinner = Winner(search);
        return new(task, seed, forward, randomPoint, scoredPoint, scores, checkpointMse, jacobian, novelty,
            fixedWinner, budgetWinner, searchWinner, fixedUpdates.Concat(factorialBudget).Concat(search).Append(equalStepRandom).ToArray());

        Snapshot Fit(string arm, Network initial, int updates, long selectionCost)
        {
            string? expansion = initial.Graph.Leaves.Count == checkpoint.Graph.Leaves.Count ? null : randomPoint;
            var predictions = validation.Select(initial.Predict).ToArray();
            double initialMse = validation.Select((s, i) => Square(s.Y - predictions[i])).Average();
            double drift = Math.Sqrt(predictions.Select((prediction, i) => Square(prediction - checkpointValidation[i])).Average());
            var model = initial.Fork();
            model.Train(train, batches, BatchSize, updates, Rate);
            return new(new(arm, expansion, model.QuadraticPoint, model.Graph.Leaves.Count, model.Graph.Edges.Count,
                model.ParameterCount, model.QuadraticCount, model.ChangedChildren(initial, expansion),
                model.ChangedCoefficients(), updates, updates * UpdateCost(model), selectionCost, initialMse, drift,
                Mse(model, validation), double.NaN), model);
        }
    }

    private static string Winner(IEnumerable<Snapshot> candidates) => candidates.MinBy(c => c.Metrics.ValidationMse)?.Metrics.Arm
        ?? throw new InvalidOperationException("No candidates to compare.");
    private static int Affordable(Network model, long budget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        return checked((int)(budget / UpdateCost(model)));
    }
    private static long UpdateCost(Network model) => (BatchSize + 1L) * model.ParameterCount;
    private static double Square(double value) => value * value;
    private static double Mse(Network model, Sample[] samples) => samples.Select(s => Square(model.Predict(s) - s.Y)).Average();

    private static int[] Batches(int seed, int domain, int updates)
    {
        var stream = new RandomStream(seed, domain);
        return Enumerable.Range(0, updates * BatchSize).Select(_ => stream.Index(TrainSize)).ToArray();
    }

    private static Sample[] Data(string task, int count, RandomStream random) => Enumerable.Range(0, count).Select(_ =>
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
