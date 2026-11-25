using System.Text.Json;
using MathGraph.RidgeBlindAction;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: blind rule, checkpoint, topology, gradients, deployment, budgets, streams and reproducibility.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: RidgeBlindAction --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "action.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, ActionJsonContext.Default.ActionReport);

Console.WriteLine($"Exported {report.Checkpoints.Sum(c => c.Seeds.Length)} seed/checkpoint rows to {path}.");
foreach (var checkpoint in report.Checkpoints)
{
    Console.WriteLine($"Checkpoint {checkpoint.WarmupUpdates}:");
    PrintArms("Mean test MSE", checkpoint.Test.MeanMse);
    PrintArms("Worst 4 test MSE mean", checkpoint.Worst4TestMseMean);
    var pairs = checkpoint.Test.Paired;
    Print("Paid minus fixed quadratic", pairs.PaidMinusQuadratic);
    Print("Paid minus fixed expand", pairs.PaidMinusExpand);
    Print("Paid minus continue", pairs.PaidMinusContinue);
    var counts = checkpoint.Selections;
    Console.WriteLine($"Selected quadratic={counts.Quadratic}, expand={counts.Expand}; handoff pass/fallback: paid={counts.PaidRuleHandoffPassed}/{counts.PaidRulePaidFallbacks}, fixed expand={counts.FixedExpandHandoffPassed}/{counts.FixedExpandPaidFallbacks}.");
}
return 0;

static void PrintArms(string label, Arms arms) => Console.WriteLine(FormattableString.Invariant(
    $"{label}: paid={arms.PaidRule:G12}, quadratic={arms.FixedQuadratic:G12}, expand={arms.FixedExpand:G12}, continue={arms.Continue:G12}."));

static void Print(string label, Comparison pair) => Console.WriteLine(FormattableString.Invariant(
    $"{label}: mean={pair.MeanDifference:G12}, median={pair.MedianDifference:G12}, W/T/L={pair.Wins}/{pair.Ties}/{pair.Losses}."));
