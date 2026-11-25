using System.Text.Json;
using MathGraph.FixedECalibration;

if (args is ["--compare"])
    args = ["--compare", Path.Combine(AppContext.BaseDirectory, "actions.json"), Path.Combine(AppContext.BaseDirectory, "calibration.json")];

if (args is ["--compare", var actionsPath, var calibrationPath])
{
    try
    {
        int count = ReportComparison.CompareFiles(actionsPath, calibrationPath);
        Console.WriteLine($"Matched domain 4 results for {count} seeds.");
        return 0;
    }
    catch (InvalidDataException error)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
}

bool selfTest = args is ["--self-test"] or ["--self-test", "--export", _];
string? output = args switch
{
    ["--export", var directory] => directory,
    ["--self-test", "--export", var directory] => directory,
    _ => null
};

if (!(selfTest && args.Length == 1) && string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: FixedECalibration [--self-test] [--export <directory>] | --compare [<actions.json> <calibration.json>]");
    return 2;
}

if (selfTest)
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: threshold boundary, synthetic flips, calibration isolation, costs, bitwise same-decision parity, and offline report comparison.");
}

if (output is null) return 0;

var report = Experiment.Run();
string directoryPath = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directoryPath);
string path = Path.Combine(directoryPath, "calibration.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, CalibrationJsonContext.Default.CalibrationReport);

var summary = report.Summary;
var gates = summary.Gates;
Console.WriteLine($"Exported {report.Seeds.Length} paired seeds to {path}.");
Console.WriteLine($"both-pass={gates.BothPass}, both-fail={gates.BothFail}, 4-only={gates.Domain4Only}, 31-only={gates.Domain31Only}; same-decision bitwise checks={summary.SameDecisionBitwiseEqualCount}.");
Print("Domain 4 vs. change family", summary.Domain4VsChangeFamily);
Print("Domain 31 vs. change family", summary.Domain31VsChangeFamily);
Print("Domain 31 vs. domain 4", summary.Domain31VsDomain4);
Print("Change family vs. continue", summary.ChangeFamilyVsContinueRoot);
return 0;

static void Print(string label, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{label}: test MSE {comparison.MeanCandidateTestMse:G10} vs. {comparison.MeanReferenceTestMse:G10}, paired delta mean={comparison.MeanDifference:G10}, median={comparison.MedianDifference:G10}, W/T/L={comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
