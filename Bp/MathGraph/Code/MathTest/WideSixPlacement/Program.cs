using System.Text.Json;
using MathGraph.WideSixPlacement;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: topology, ordered initialization, full gradients, paid fallback, legacy E anchors and reproducibility.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: WideSixPlacement --self-test | --export <directory> (relative to the executable)");
    return 2;
}

string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
var report = Experiment.Run();
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "placement.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, PlacementJsonContext.Default.PlacementReport);

Console.WriteLine($"Exported {report.Seeds.Length} seed pairs to {path}.");
var summary = report.Summary;
var means = summary.MeanTestMse;
Console.WriteLine(FormattableString.Invariant($"Mean test MSE: continue={means.Continue:G12}, C={means.C:G12}, E={means.E:G12}."));
Print("C minus E", summary.CMinusE);
Print("C minus continue", summary.CMinusContinue);
Print("E minus continue", summary.EMinusContinue);
var pairs = summary.HandoffPairs;
Console.WriteLine($"Handoff pairs (both pass / only C / only E / both fallback): {pairs.BothPass}/{pairs.OnlyC}/{pairs.OnlyE}/{pairs.BothFallback}.");
return 0;

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G12}, median={comparison.MedianDifference:G12}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
