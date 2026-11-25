using System.Text.Json;
using MathGraph.LeafHandoff;

if (args is ["--self-test"])
{
    SelfTests.Run();
    return 0;
}

if (args is not ([] or ["--export", _]) || (args.Length == 2 && string.IsNullOrWhiteSpace(args[1])))
{
    Console.Error.WriteLine("Usage: LeafHandoff [--self-test | --export <directory>]");
    return 2;
}

string directory = args.Length == 2 ? Path.GetFullPath(args[1]) : DefaultExportDirectory();
var rows = Experiment.Run();
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "handoff.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, rows, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true });

Console.WriteLine($"Exported {rows.Length} rows to {path}; eligible={rows.Count(row => row.Eligible)}, " +
    $"rejected={rows.Count(row => !row.Eligible)}, totalCost={rows.Sum(row => row.Cost)}");
foreach (var group in rows.GroupBy(row => (row.Task, Direction: row.Point is "A" or "B" ? "reverse" : "forward")))
{
    var eligible = group.Where(row => row.Eligible).ToArray();
    string summary = FormattableString.Invariant($"{group.Key.Task}/{group.Key.Direction}: eligible={eligible.Length}/{group.Count()}, maxPortRmse={group.Max(row => row.PortRmse.Max()):G8}, handoffCost={group.First().HandoffCost}, totalCost={group.Sum(row => row.Cost)}");
    if (eligible.Length > 0)
        summary += FormattableString.Invariant($", validationMse=[{eligible.Min(row => row.ValidationMse):G8},{eligible.Max(row => row.ValidationMse):G8}], testMse=[{eligible.Min(row => row.TestMse):G8},{eligible.Max(row => row.TestMse):G8}]");
    Console.WriteLine(summary);
}
return 0;

static string DefaultExportDirectory()
{
    for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "LeafHandoff.csproj")))
            return Path.Combine(directory.FullName, "results");
    }
    return Path.Combine(AppContext.BaseDirectory, "results");
}
