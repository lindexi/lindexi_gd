using System.Text.Json;
using MathGraph.RidgeMatchedCost;

if (args is ["--self-test"])
{
    SelfTests.Run();
    return 0;
}

if (args is not ([] or ["--export", _]) || (args.Length == 2 && string.IsNullOrWhiteSpace(args[1])))
{
    Console.Error.WriteLine("Usage: RidgeMatchedCost [--self-test | --export <directory>]");
    return 2;
}

string directory = args.Length == 2 ? Path.GetFullPath(args[1]) : DefaultExportDirectory();
var pairs = Experiment.Run();
var summary = Summary.Create(pairs);
var report = new RidgeReport(Protocol.Create(), summary, pairs);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "ridge.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, RidgeJsonContext.Default.RidgeReport);

var primary = summary.DeploymentVsMatched;
var costs = summary.PairedCosts;
Console.WriteLine($"Exported {primary.Pairs} pairs to {path}.");
Console.WriteLine(FormattableString.Invariant($"Mean test MSE: deployment={primary.MeanCandidate:G10}, matched={primary.MeanReference:G10}. Paired differences: mean={primary.MeanDifference:G10}, median={primary.MedianDifference:G10}; W/T/L={primary.Wins}/{primary.Ties}/{primary.Losses}."));
Console.WriteLine($"Enumeration={costs.EnumerationActual.Min}..{costs.EnumerationActual.Max}; matched={costs.MatchedActual.Min}..{costs.MatchedActual.Max}; remainder={costs.Remainder.Min}..{costs.Remainder.Max}; matched updates={costs.MatchedUpdates.Min}..{costs.MatchedUpdates.Max}.");
Console.WriteLine($"Eligible expansions={summary.EligibleExpansions}/{summary.ExpansionAttempts}; fallbacks={summary.ExpansionFallbacks}.");
Console.WriteLine(string.Join(", ", summary.DeploymentActionFrequency.Select(row => $"{row.Label.Arm}/{row.Label.Point}={row.Count}")));
return 0;

static string DefaultExportDirectory()
{
    for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "RidgeMatchedCost.csproj")))
            return Path.Combine(directory.FullName, "results");
    }
    return Path.Combine(AppContext.BaseDirectory, "results");
}
