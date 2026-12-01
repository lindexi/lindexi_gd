using System.Resources;
using System.Text.Json;
using MathGraph.InteractionIncrementSign;

try
{
    switch (args)
    {
        case ["--self-test"]:
            SelfTests.Run();
            Console.WriteLine(Cli.Text("SelfTestPassed"));
            return 0;
        case ["--analyze"]:
            Analyze(Path.Combine(AppContext.BaseDirectory, "increment.json"), AppContext.BaseDirectory);
            return 0;
        case ["--analyze", var input, var outputDirectory]:
            Analyze(input, outputDirectory);
            return 0;
        default:
            Console.Error.WriteLine(Cli.Text("Usage"));
            return 2;
    }
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException)
{
    Console.Error.WriteLine(Cli.Text("Error"), ex.Message);
    return 1;
}

static void Analyze(string input, string directory)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(input);
    ArgumentException.ThrowIfNullOrWhiteSpace(directory);
    string source = Path.GetFullPath(input);
    string outputDirectory = Path.GetFullPath(directory);
    string destination = Path.Combine(outputDirectory, "sign.json");
    if (string.Equals(source, destination, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        throw new ArgumentException(Cli.Text("InputIsOutput"));

    var report = Archive.Read(File.ReadAllBytes(source));
    string json = JsonSerializer.Serialize(report, SignReport.JsonOptions);
    Directory.CreateDirectory(outputDirectory);
    string staging = Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.tmp");
    try
    {
        File.WriteAllText(staging, json + "\n");
        File.Move(staging, destination, overwrite: true);
    }
    finally
    {
        if (File.Exists(staging)) File.Delete(staging);
    }
    Console.WriteLine(Cli.Text("ReportWritten"), destination);
    Console.WriteLine(Cli.Text("InputSha256"), report.InputSha256);
}

internal static class Cli
{
    private static readonly ResourceManager Resources = new("InteractionIncrementSign.CliStrings", typeof(Cli).Assembly);
    internal static string Text(string key) => Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
}
