using System.Text.Json;
using MathGraph.InteractionActionDuel;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: legacy anchors, topology and gradient, independent data and candidates, paid branches and ties, exact continuations, and reproducible reports.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: InteractionActionDuel --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "duel.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, DuelJsonContext.Default.DuelReport);
using (var file = File.OpenRead(path))
    report = JsonSerializer.Deserialize(file, DuelJsonContext.Default.DuelReport)
        ?? throw new InvalidDataException("Export did not contain a report.");

Console.WriteLine($"Exported {report.Checkpoints.Sum(checkpoint => checkpoint.Seeds.Length)} seed/checkpoint rows to {path}.");
foreach (var checkpoint in report.Checkpoints)
{
    var selections = checkpoint.Selections;
    var agreement = checkpoint.PostHocTestAgreement;
    Console.WriteLine($"{checkpoint.WarmupUpdates} updates, forced operator/qualified expansion/qualified operator: {selections.HandoffFailedForcedOperator}/{selections.QualifiedSelectedExpansion}/{selections.QualifiedSelectedOperator} (pilot ties: {selections.PilotDecisionTies}).");
    Console.WriteLine($"Qualified-only agreement with fixed-action test winner: {agreement.Matches} match, {agreement.Mismatches} mismatch, {agreement.FullBudgetTestTies} fixed-action tie.");
    PrintMse("Test mean MSE", checkpoint.Test.MeanMse);
    PrintMse("Test worst-four mean MSE", checkpoint.Test.WorstFourMseMean);
    Print("Duel minus fixed operator", checkpoint.Test.Primary.DuelMinusFixedOperator);
    Print("Duel minus fixed expansion", checkpoint.Test.Primary.DuelMinusFixedExpansion);
    Print("Duel minus continue", checkpoint.Test.Secondary.DuelMinusContinue);
}
return 0;

static void PrintMse(string name, StrategyMse mse) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: continue={mse.Continue:G9}, fixedOperator={mse.FixedOperator:G9}, fixedExpansion={mse.FixedExpansion:G9}, duel={mse.Duel:G9}."));

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G9}, median={comparison.MedianDifference:G9}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
