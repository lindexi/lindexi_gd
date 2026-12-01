using System.Text.Json;
using System.Text.Json.Serialization;
using MathGraph.ReverseHandoffBudget;

if (args is ["--self-test"])
{
    SelfTests.Run();
    return 0;
}

if (args is not ["--export", var directory] || string.IsNullOrWhiteSpace(directory))
{
    Console.Error.WriteLine("Usage: ReverseHandoffBudget --self-test | --export <directory>");
    return 2;
}

var report = Report.Run();
// The executable's directory is stable even when a runner supplies an unrelated working directory.
string outputDirectory = Path.GetFullPath(directory, AppContext.BaseDirectory);
Directory.CreateDirectory(outputDirectory);
string path = Path.Combine(outputDirectory, "reverse.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<Outcome>(JsonNamingPolicy.CamelCase) },
        WriteIndented = true
    });

Console.WriteLine($"Exported {report.Observations.Length} observations and {report.Pairs.Length} A/B pairs to {Path.GetFullPath(path)}");
Console.WriteLine("scope/updates: pass, only-port-0, only-port-1, both-fail; both-pass pairs; port RMSE medians");
foreach (var group in report.Summaries)
{
    foreach (var step in group.Checkpoints)
    {
        Console.WriteLine(FormattableString.Invariant($"{group.Scope}/{step.Updates}: {step.Pass}, {step.OnlyPort0Fails}, {step.OnlyPort1Fails}, {step.BothFail}; {step.BothLeavesPass}/{step.Pairs}; {step.PortRmseMedian[0]:F6}, {step.PortRmseMedian[1]:F6}"));
    }
    var t = group.Transitions128To512;
    Console.WriteLine($"{group.Scope} 128->512 (pass->pass, pass->fail, fail->pass, fail->fail): {t.PassToPass}, {t.PassToFail}, {t.FailToPass}, {t.FailToFail}");
}

foreach (var arm in report.SingleCandidateBudgets)
    Console.WriteLine($"Budget {arm.Updates}: cost={arm.HandoffCost}, addedVs128={arm.AddedCostVs128}, exceedsBudget={arm.ExceedsBudget}, remaining={arm.BudgetRemaining}, potentialWholeGraphUpdates={arm.PotentialWholeGraphUpdates}");
Console.WriteLine($"Diagnostic: {report.Diagnostic.CalibrationPassesPerLeaf} calibrations per leaf; cost per trajectory={report.Diagnostic.ProxyCostPerTrajectory}, total={report.Diagnostic.TotalProxyCostForAllTrajectories}");
return 0;
