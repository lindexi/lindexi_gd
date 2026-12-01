using System.Text.Json;
using MathGraph.InteractionBlindAction;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: blind fit and boundaries, read-only probing, zero-start operator and full gradient, ordered replacement, paid fallback, isolated reproducible streams, and report accounting.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: InteractionBlindAction --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "action.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, ActionJsonContext.Default.ActionReport);
using (var file = File.OpenRead(path))
    report = JsonSerializer.Deserialize(file, ActionJsonContext.Default.ActionReport)
        ?? throw new InvalidDataException("Export did not contain a report.");

Console.WriteLine($"Exported and read back {report.Checkpoints.Sum(c => c.Seeds.Length)} seed/checkpoint rows in {path}.");
foreach (var checkpoint in report.Checkpoints)
{
    var s = checkpoint.Selections;
    Console.WriteLine(FormattableString.Invariant($"{checkpoint.WarmupUpdates} updates: quadratic={s.RuleQuadratic}, expand={s.RuleExpand}, rule handoff failures={s.RuleHandoffFailed}, always-expand handoff failures={s.AlwaysExpandHandoffFailed}."));
    PrintArms("Validation mean", checkpoint.Validation.MeanMse);
    PrintArms("Validation worst-four mean", checkpoint.Validation.WorstFourMeanMse);
    PrintArms("Test mean", checkpoint.Test.MeanMse);
    PrintArms("Test worst-four mean", checkpoint.Test.WorstFourMeanMse);
    PrintPair("Rule minus fixed quadratic", checkpoint.PairedTest.RuleMinusFixedQuadratic);
    PrintPair("Rule minus always expand", checkpoint.PairedTest.RuleMinusAlwaysExpand);
    PrintPair("Rule minus continue", checkpoint.PairedTest.RuleMinusContinue);
}
return 0;

static void PrintArms(string name, ArmMetrics m) => Console.WriteLine(FormattableString.Invariant(
    $"{name} MSE: rule={m.Rule:G12}, fixed quadratic={m.FixedQuadratic:G12}, always expand={m.AlwaysExpand:G12}, continue={m.Continue:G12}."));

static void PrintPair(string name, Comparison c) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={c.MeanDifference:G12}, median={c.MedianDifference:G12}, W/T/L={c.Wins}/{c.Ties}/{c.Losses}."));
