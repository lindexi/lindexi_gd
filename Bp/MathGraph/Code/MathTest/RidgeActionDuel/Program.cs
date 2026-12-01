using System.Text.Json;
using MathGraph.RidgeActionDuel;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: ordered topology, local product and gradients, ridge anchors, eligibility, all duel settlements, exact continuation, independent domains, and reproducible JSON.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: RidgeActionDuel --self-test | --export <directory> (relative to the executable)");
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

Console.WriteLine($"Exported and read back {report.Checkpoints.Sum(c => c.Seeds.Length)} seed/checkpoint rows in {path}.");
foreach (var checkpoint in report.Checkpoints)
{
    var selection = checkpoint.Selections;
    var agreement = checkpoint.PilotAgreementDescriptive;
    Console.WriteLine($"{checkpoint.WarmupUpdates} updates: expansion/operator strict/pilot tie/failed handoff={selection.ExpansionWins}/{selection.OperatorWinsAfterComparison}/{selection.PilotTiesSelectedOperator}/{selection.HandoffFailuresForcedOperator}.");
    Console.WriteLine($"Fixed test comparison (descriptive): compared/lower/higher/tied={agreement.Compared}/{agreement.SelectedLower}/{agreement.SelectedHigher}/{agreement.FixedTestTies}.");
    PrintArms("Test mean", checkpoint.Test.MeanMse);
    PrintArms("Test worst-four mean (per arm)", checkpoint.Test.WorstFourMeanMse);
    PrintComparison("Duel minus fixed operator", checkpoint.Test.Paired.DuelMinusFixedOperator);
    PrintComparison("Duel minus fixed expansion", checkpoint.Test.Paired.DuelMinusFixedExpansion);
    PrintComparison("Duel minus continue", checkpoint.Test.Paired.DuelMinusContinue);
}
return 0;

static void PrintArms(string name, ArmMeans m) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: continue={m.Continue:G10}, fixedOperator={m.FixedOperator:G10}, fixedExpansion={m.FixedExpansion:G10}, duel={m.Duel:G10}."));

static void PrintComparison(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G10}, median={comparison.MedianDifference:G10}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
