using System.Text.Json;
using MathGraph.FixedEWideControl;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: ordered topology, finite differences, handoff, legacy anchors, shared batches and report.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: FixedEWideControl --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "wide.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, WideJsonContext.Default.WideReport);

Console.WriteLine($"Exported {report.Seeds.Length} seed pairs to {path}.");
var summary = report.Summary;
var means = summary.MeanTestMse;
Console.WriteLine(FormattableString.Invariant($"Mean test MSE: continue={means.Continue:G12}, fivePoint={means.FivePoint:G12}, wideSix={means.WideSix:G12}."));
Print("Five-point minus wide six", summary.FivePointVsWideSix);
Print("Five-point minus continue", summary.FivePointVsContinue);
Print("Wide six minus continue", summary.WideSixVsContinue);
var pairs = summary.HandoffPairs;
Console.WriteLine($"Handoff pairs (both pass / both fallback / only five / only wide): {pairs.BothPass}/{pairs.BothFallback}/{pairs.OnlyFivePoint}/{pairs.OnlyWideSix}.");
return 0;

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G12}, median={comparison.MedianDifference:G12}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
