using System.Text.Json;
using System.Text.Json.Serialization;
using MathGraph.ReverseHandoffOutcome;

if (args is ["--self-test"])
{
    SelfTests.Run();
    return 0;
}

if (args is not ["--export", var directory] || string.IsNullOrWhiteSpace(directory))
{
    Console.Error.WriteLine("Usage: ReverseHandoffOutcome --self-test | --export <directory>");
    return 2;
}

var frozen = Experiment.Freeze(Experiment.Tasks, Experiment.Seeds);
var report = Report.Create(frozen.Evaluate(Experiment.TestData));
string outputDirectory = Path.GetFullPath(directory, AppContext.BaseDirectory);
Directory.CreateDirectory(outputDirectory);
string path = Path.Combine(outputDirectory, "outcome.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = true
    });

Console.WriteLine($"Exported {report.Pairs.Length} task/seed pairs to {path}");
foreach (var task in report.Tasks)
{
    var d = task.LongMinusShort;
    Console.WriteLine(FormattableString.Invariant($"{task.Task} (n={task.SeedCount}): MSE 256/512/continue={task.Short.MeanTestMse:F9}/{task.Long.MeanTestMse:F9}/{task.FullBudgetContinueMeanTestMse:F9}; 512-256 mean={d.MeanDifference:F9} median={d.MedianDifference:F9} W/T/L={d.Wins}/{d.Ties}/{d.Losses}"));
    foreach (var arm in new[] { task.Short, task.Long })
    {
        var c = arm.VsFullBudgetContinue;
        Console.WriteLine(FormattableString.Invariant($"  {arm.LocalUpdates}: pass={arm.HandoffPassed}/{arm.LeafCount}, both leaves={arm.BothLeavesPassed}; vs continue mean={c.MeanDifference:F9} W/T/L={c.Wins}/{c.Ties}/{c.Losses}; validation keep expanded/fallback/continue={arm.ValidationKeptExpanded}/{arm.ValidationKeptChargedFallback}/{arm.ValidationChoseContinue}, selected MSE={arm.ValidationSelectedMeanTestMse:F9}; diagnostic cost {arm.ValidationDiagnosticTotalCost.Min}-{arm.ValidationDiagnosticTotalCost.Max}, remainder {arm.ValidationDiagnosticUnspent.Min}-{arm.ValidationDiagnosticUnspent.Max}"));
    }
    Console.WriteLine("  Handoff strata (leaves/seeds): " + string.Join(", ", task.HandoffStrata.Select(s => $"{s.HandoffPattern}={s.LeafCount}/{s.SeedCount}")));
}
return 0;
