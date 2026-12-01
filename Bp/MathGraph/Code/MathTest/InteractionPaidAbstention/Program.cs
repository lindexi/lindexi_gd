using System.Text.Json;
using MathGraph.InteractionPaidAbstention;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: ordered replacement, full operator gradient, paid branches and tie, exact continuations and budget, independent domains, and JSON round trip.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: InteractionPaidAbstention --self-test | --export <directory> (relative to the executable)");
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
    var selection = checkpoint.Selections;
    Console.WriteLine(FormattableString.Invariant($"{checkpoint.WarmupUpdates} updates, keep/abstain/handoff failed/ties: {selection.KeptExpansion}/{selection.Abstained}/{selection.HandoffFailed}/{selection.DecisionTies}."));
    PrintMetric("Test", checkpoint.Test);
    PrintMetric("Diagnostic validation", checkpoint.DiagnosticValidation);
}
return 0;

static void PrintMetric(string name, MetricSummary metric)
{
    var means = metric.MeanMse;
    Console.WriteLine(FormattableString.Invariant($"{name} mean MSE: continue={means.Continue:G12}, operatorOnly={means.OperatorOnly:G12}, alwaysAttempt={means.AlwaysAttempt:G12}, gate={means.Gate:G12}."));
    Print("Gate minus alwaysAttempt", metric.Paired.GateMinusAlwaysAttempt);
    Print("Gate minus continue", metric.Paired.GateMinusContinue);
    Print("Gate minus operatorOnly", metric.Paired.GateMinusOperatorOnly);
}

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G12}, median={comparison.MedianDifference:G12}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
