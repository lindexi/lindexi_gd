using System.Text.Json;
using MathGraph.InteractionSingleScore;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: post-activation adjoints, score invariants, frozen weights, ordered rewiring, matched initialization, paid fallback, paired budgets, checkpoint prefixes, and reproducibility.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: InteractionSingleScore --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "score.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, ScoreJsonContext.Default.ScoreReport);

Console.WriteLine($"Exported {report.Trials.Length} seed/checkpoint trials to {path}.");
foreach (var checkpoint in report.Checkpoints)
{
    var means = checkpoint.MeanTestMse;
    Console.WriteLine(FormattableString.Invariant($"Step {checkpoint.CheckpointStep} mean test MSE: score={means.Score:G12}, fixedE={means.FixedE:G12}, random={means.Random:G12}, continue={means.Continue:G12}, freeSamePoint={means.FreeSamePoint:G12}."));
    PrintComparison("score minus fixedE", checkpoint.Primary.ScoreMinusFixedE);
    PrintComparison("score minus random", checkpoint.Primary.ScoreMinusRandom);
    PrintComparison("score minus continue", checkpoint.Secondary.ScoreMinusContinue);
    PrintComparison("score minus freeSamePoint", checkpoint.Secondary.ScoreMinusFreeSamePoint);
    var selections = checkpoint.Selections;
    PrintSelection("score", selections.Score);
    PrintSelection("fixedE", selections.FixedE);
    PrintSelection("random", selections.Random);
    PrintSelection("freeSamePoint", selections.FreeSamePoint);
}
return 0;

static void PrintComparison(string label, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{label}: mean={comparison.MeanDifference:G12}, median={comparison.MedianDifference:G12}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));

static void PrintSelection(string label, Selections selections) => Console.WriteLine(
    $"{label}: C/D/E={selections.C}/{selections.D}/{selections.E}, pass/fallback={selections.Passes}/{selections.Fallbacks}.");
