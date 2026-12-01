using System.Text.Json;
using MathGraph.FixedEActions;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: legacy ridge anchors, topology, quadratic gradients, branch independence, fallback, budgets, pairing and export schema.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: FixedEActions --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = Experiment.Run();
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "actions.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, ActionsJsonContext.Default.ActionsReport);

Console.WriteLine($"Exported {report.Seeds.Length} seed pairs to {path}.");
var summary = report.Summary;
var means = summary.MeanTestMse;
Console.WriteLine(FormattableString.Invariant($"Mean test MSE: continue={means.Continue:G12}, quadratic={means.Quadratic:G12}, expand={means.Expand:G12}."));
Print("Expand minus quadratic", summary.ExpandVsQuadratic);
Print("Expand minus continue", summary.ExpandVsContinue);
Print("Quadratic minus continue", summary.QuadraticVsContinue);
Console.WriteLine(FormattableString.Invariant($"Handoff: {summary.Handoff.Passed}/{summary.Handoff.Attempts} passed, {summary.Handoff.Fallbacks} fallbacks."));
foreach (var profile in summary.CostProfiles)
    Console.WriteLine(FormattableString.Invariant($"{profile.Arm}/{profile.Deployment} ({profile.Seeds} seeds): {profile.Cost.TaskUpdates} updates, cost {profile.Cost.ActualCost}, remainder {profile.Cost.Remainder}."));
return 0;

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: mean={comparison.MeanDifference:G12}, median={comparison.MedianDifference:G12}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
