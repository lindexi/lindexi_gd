using System.Text.Json;

namespace MathGraph.InteractionProbeRanking;

internal static class Program
{
    private const string ResultName = "ranking.json";

    internal static int Main(string[] args)
    {
        if (args is ["--self-test"])
        {
            try
            {
                SelfTests.Run();
                Console.WriteLine("InteractionProbeRanking self-tests passed.");
                return 0;
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        try
        {
            if (args is ["--analyze", var input, var output])
            {
                return Analyze(input, output);
            }

            if (args is ["--analyze"])
            {
                return Analyze(Path.Combine(AppContext.BaseDirectory, "action.json"),
                    Path.Combine(AppContext.BaseDirectory, "results"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        Console.Error.WriteLine("Usage: InteractionProbeRanking --self-test | --analyze <action.json> <output-dir>");
        return 2;
    }

    private static int Analyze(string input, string output)
    {
        var inputPath = Path.GetFullPath(input);
        var outputDirectory = Path.GetFullPath(output);
        var resultPath = Path.Combine(outputDirectory, ResultName);
        if (string.Equals(inputPath, resultPath, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new ArgumentException("The output must not overwrite the input archive.");
        }

        var report = Archive.Analyze(File.ReadAllBytes(inputPath), Path.GetFileName(inputPath));
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        });
        Directory.CreateDirectory(outputDirectory);
        File.WriteAllText(resultPath, json + "\n");
        Console.WriteLine($"Input: {inputPath}");
        Console.WriteLine($"SHA256: {report.Input.Sha256}");
        Console.WriteLine($"Output: {resultPath}");
        return 0;
    }
}
