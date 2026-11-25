using System.Text.Json;
using MathGraph.FixedEDeepControl;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: ordered topology, finite differences, handoff, legacy anchors, shared batches and report.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: FixedEDeepControl --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "deep.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, DeepJsonContext.Default.DeepReport);

Console.WriteLine($"Exported {report.Seeds.Length} seed pairs to {path}.");
var summary = report.Summary;
var means = summary.MeanTestMse;
Console.WriteLine(FormattableString.Invariant($"Mean test MSE: continue={means.Continue:G12}, fivePoint={means.FivePoint:G12}, deepSix={means.DeepSix:G12}."));
Print("Five-point minus deep six", summary.FivePointVsDeepSix);
Print("Five-point minus continue", summary.FivePointVsContinue);
Print("Deep six minus continue", summary.DeepSixVsContinue);
var pairs = summary.HandoffPairs;
Console.WriteLine($"Handoff pairs (both pass / both fallback / only five / only deep): {pairs.BothPass}/{pairs.BothFallback}/{pairs.OnlyFivePoint}/{pairs.OnlyDeepSix}.");
return 0;

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G12}, median={comparison.MedianDifference:G12}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
