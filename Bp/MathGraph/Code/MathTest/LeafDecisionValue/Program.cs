using System.Text.Json;

namespace LeafDecisionValue;

internal static class Program
{
    internal static readonly JsonSerializerOptions OutputJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--self-test"])
            {
                SelfTests.Run();
                Console.WriteLine("Self-tests passed.");
                return 0;
            }

            if (args is not ["--analyze", var handoff, var controls, var outputDirectory])
            {
                Console.Error.WriteLine("Usage: --analyze <handoff.json> <controls.json> <outputDirectory> | --self-test");
                return 2;
            }

            var output = Path.GetFullPath(Path.Combine(outputDirectory, "decision.json"));
            var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(output, Path.GetFullPath(handoff), pathComparison) ||
                string.Equals(output, Path.GetFullPath(controls), pathComparison))
            {
                throw new ArgumentException("The report path must not overwrite an input.");
            }

            using var handoffStream = File.OpenRead(handoff);
            using var controlsStream = File.OpenRead(controls);
            var results = Analyzer.Analyze(handoffStream, controlsStream);
            Directory.CreateDirectory(outputDirectory);
            using var report = File.Create(output);
            JsonSerializer.Serialize(report, results, OutputJson);
            Console.WriteLine(output);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      ArgumentException or InvalidDataException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
