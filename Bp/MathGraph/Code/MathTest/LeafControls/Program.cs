using System.Text.Json;
using MathGraph.LeafControls;

if (args is ["--self-test"])
{
    SelfTests.Run();
    return 0;
}

if (args is not ([] or ["--export", _]) || (args.Length == 2 && string.IsNullOrWhiteSpace(args[1])))
{
    Console.Error.WriteLine("Usage: LeafControls [--self-test | --export <directory>]");
    return 2;
}

string directory = args.Length == 2 ? Path.GetFullPath(args[1]) : DefaultExportDirectory();
var rows = Experiment.Run();
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "controls.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, rows, ControlJsonContext.Default.ControlRowArray);

Console.WriteLine($"Exported {rows.Length} rows to {path}; eligible={rows.Count(row => row.Eligible)}.");
foreach (var group in rows.GroupBy(row => (row.Arm, row.Point)))
    Console.WriteLine($"{group.Key.Arm}/{group.Key.Point}: cost={group.First().Cost} per checkpoint.");
foreach (var group in rows.GroupBy(row => row.Task))
{
    double MeanTest(string arm, string point) => group.Where(row => row.Arm == arm && row.Point == point).Average(row => row.TestMse);
    Console.WriteLine(FormattableString.Invariant($"{group.Key}: mean test MSE: continue={MeanTest("continue", "root"):G8}; long/forward={MeanTest("long", "forward"):G8}; long/reverse={MeanTest("long", "reverse"):G8}."));
}
return 0;

static string DefaultExportDirectory()
{
    for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "LeafControls.csproj")))
            return Path.Combine(directory.FullName, "results");
    }
    return Path.Combine(AppContext.BaseDirectory, "results");
}
