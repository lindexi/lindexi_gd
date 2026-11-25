using System.Text.Json;
using MathGraph.RidgePaidAbstention;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: topology and gradient, legacy ridge anchors, all paid branches and ties, exact batch continuation, independent domains, and JSON schema.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: RidgePaidAbstention --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "abstention.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, AbstentionJsonContext.Default.AbstentionReport);
using (var file = File.OpenRead(path))
    report = JsonSerializer.Deserialize(file, AbstentionJsonContext.Default.AbstentionReport)
        ?? throw new InvalidDataException("Export did not contain a report.");

Console.WriteLine($"Exported and verified {report.Checkpoints.Sum(checkpoint => checkpoint.Seeds.Length)} seed/checkpoint rows in {path}.");
foreach (var checkpoint in report.Checkpoints)
{
    var test = checkpoint.Test;
    var selection = checkpoint.Selections;
    Console.WriteLine(FormattableString.Invariant($"{checkpoint.WarmupUpdates} updates, keep/abstain/handoff failed: {selection.KeptExpansion}/{selection.Abstained}/{selection.HandoffFailed}."));
    Console.WriteLine(FormattableString.Invariant($"Mean test MSE: continue={test.MeanMse.Continue:G12}, alwaysAttempt={test.MeanMse.AlwaysAttempt:G12}, gate={test.MeanMse.Gate:G12}."));
    Print("Gate minus alwaysAttempt", test.Paired.GateMinusAlwaysAttempt);
    Print("Gate minus continue", test.Paired.GateMinusContinue);
    Print("AlwaysAttempt minus continue", test.Paired.AlwaysAttemptMinusContinue);
}
return 0;

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G12}, median={comparison.MedianDifference:G12}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
