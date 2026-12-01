using System.Text.Json;
using MathGraph.RidgeSingleScore;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: ordered replacement, loss adjoints and directions, score edges and invariance, checkpoints, matched arms, and costs.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: RidgeSingleScore --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "score.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, ScoreJsonContext.Default.ScoreReport);

Console.WriteLine($"Exported {report.Seeds.Length} seeds at {report.Checkpoints.Length} checkpoints to {path}.");
foreach (var checkpoint in report.Checkpoints)
{
    Console.WriteLine($"Checkpoint {checkpoint.WarmupUpdates}:");
    PrintCounts("paid score", checkpoint.PaidScore);
    PrintCounts("fixed E", checkpoint.FixedE);
    PrintCounts("random", checkpoint.Random);
    PrintCounts("free same-point diagnostic", checkpoint.FreeSamePointDiagnostic);
    Print("fixed E", checkpoint.PrimaryVsFixedE);
    Print("random", checkpoint.PrimaryVsRandom);
    Print("continue", checkpoint.SecondaryVsContinue);
    Print("free same-point diagnostic", checkpoint.SecondaryVsFreeSamePointDiagnostic);
}
return 0;

static void PrintCounts(string name, ArmCounts counts) => Console.WriteLine(
    $"  {name}: C/D/E={counts.C}/{counts.D}/{counts.E}, pass/fallback={counts.GatePassed}/{counts.PaidFallback}");

static void Print(string name, Comparison result) => Console.WriteLine(FormattableString.Invariant(
    $"  paid score vs {name}: candidate={result.MeanCandidate:G12}, reference={result.MeanReference:G12}, mean diff={result.MeanDifference:G12}, median diff={result.MedianDifference:G12}, W/T/L={result.Win}/{result.Tie}/{result.Loss}"));
