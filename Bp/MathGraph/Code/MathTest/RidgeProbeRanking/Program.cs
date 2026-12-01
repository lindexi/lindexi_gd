using System.Resources;
using System.Text.Json;
using MathGraph.RidgeProbeRanking;

var resources = new ResourceManager("RidgeProbeRanking.CliStrings", typeof(Ranking).Assembly);
try
{
    switch (args)
    {
        case ["--self-test"]:
            SelfTests.Run();
            Console.WriteLine(Text("SelfTestPassed"));
            return 0;
        case ["--analyze", var input, var output]:
            Analyze(input, output);
            return 0;
        case ["--analyze"]:
            Analyze(Path.Combine(AppContext.BaseDirectory, "action.json"), Path.Combine(AppContext.BaseDirectory, "results"));
            return 0;
        default:
            Console.Error.WriteLine(Text("Usage"));
            return 2;
    }
}
catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine(Text("Error"), ex.Message);
    return 1;
}

void Analyze(string input, string output)
{
    string source = Path.GetFullPath(input);
    string directory = Path.GetFullPath(output);
    string destination = Path.Combine(directory, "ranking.json");
    if (string.Equals(source, destination, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        throw new ArgumentException(Text("InputEqualsOutput"));

    var archive = ActionArchive.Parse(File.ReadAllBytes(source));
    var report = new
    {
        schema = "ridge-probe-ranking/v1",
        inputSha256 = archive.InputSha256,
        definitions = new
        {
            baselineMse = "B: original probe MSE on the decision samples.",
            fittedMse = "F: corrected probe MSE on the same decision samples.",
            s = "(B - F) / B; null when B <= epsilon. Such rows remain in the report and test-winner table, but not in rank statistics.",
            t = "fixedExpand.testMse - fixedQuadratic.testMse; positive means fixed quadratic wins.",
            v = "fixedExpand.validationMse - fixedQuadratic.validationMse; positive means fixed quadratic wins.",
            expansion = "Fixed expansion includes charged handoff failures with continuation of the original graph; no rows are removed based on handoff.",
            paidRuleOutcomes = "Paid-rule MSE is not used in T or V.",
            selection = "Archived choice: quadratic iff B > epsilon and F < mseRatio * B; otherwise expand. No threshold search.",
            epsilon = ActionArchive.Epsilon,
            mseRatio = ActionArchive.MseRatio,
            spearman = "Pearson correlation of average ranks, separately for each warmup; undefined for fewer than two rows or a constant axis.",
            testPairs = "All unordered pairs of ranked seeds; exact equality on either axis is a tie. Pairs are not independent. Non-tied agreement is C/(C+D), null if none.",
            leaveOneOutTest = "Recompute both ranks after each ranked-seed deletion. Range over defined results; not a confidence interval.",
            selectionByTestWinner = "All input seeds, grouped by archived selection and the sign of T; exact T = 0 is counted separately."
        },
        checkpoints = archive.Checkpoints.Select(Ranking.Analyze).ToArray()
    };

    var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    string json = JsonSerializer.Serialize(report, options);
    Directory.CreateDirectory(directory);
    File.WriteAllText(destination, json + "\n");
    Console.WriteLine(Text("Output"), destination);
}

string Text(string key) => resources.GetString(key) ?? throw new MissingManifestResourceException(key);
