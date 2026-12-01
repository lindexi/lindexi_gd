using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MathGraph.InteractionDuelGap;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<Decision>() }
    };

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--self-test"])
            {
                SelfTests.Run();
                Console.WriteLine("Self-test passed.");
                return 0;
            }

            if (args is ["--analyze"])
                return Analyze(Path.Combine(AppContext.BaseDirectory, "duel.json"), AppContext.BaseDirectory);
            if (args is ["--analyze", var input, var outputDirectory])
                return Analyze(input, outputDirectory);

            Console.Error.WriteLine("Usage: --self-test | --analyze [<input.json> <output-dir>]");
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Analyze(string input, string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        var destination = Path.GetFullPath(Path.Combine(outputDirectory, "gap.json"));
        if (string.Equals(Path.GetFullPath(input), destination,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Input and output must be different files.");

        var bytes = File.ReadAllBytes(input);
        var checkpoints = Archive.Read(bytes).Select(GapAnalysis.Analyze).ToArray();
        var report = new
        {
            task = "interaction",
            source = new { fileName = Path.GetFileName(input), sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
            fields = new Dictionary<string, string>
            {
                ["Q"] = "Fixed local-operator MSE.",
                ["X"] = "Fixed expansion-attempt MSE, including paid continuation on the original graph after a failed handoff.",
                ["D"] = "Dual-pilot policy MSE, including the forced operator when handoff fails.",
                ["P"] = "Q or X according to the recorded action; forced operator uses Q. Neither holdout determines this choice.",
                ["O"] = "min(Q, X), an after-the-fact lower bound among the two fixed arms, not a deployable policy; excludes continue.",
                ["K"] = "D - P, the signed same-action gap under different training budgets; not an isolated causal cost.",
                ["R"] = "P - O, nonnegative. A positive forced-operator R reflects the eligibility constraint, not a pilot comparison error.",
                ["G"] = "D - O = K + R. Medians are reported separately and are not additive.",
                ["contributionToCheckpointMean"] = "Group sum divided by 16, not the within-group mean. Empty groups have null mean and median, and zero sum and contribution.",
                ["selectedFixed / duel"] = "Deployment and cost for P and D. Deployed task updates exclude warmup, local handoff and losing pilot updates. Actual cost includes all charged work, in archive proxy units.",
                ["test"] = "Final test holdout; legacy paired test comparisons are reconciled from raw D-Q and D-X.",
                ["validation"] = "Separate diagnostic validation holdout; neither split is used for action selection.",
                ["checkpoints"] = "Reported separately; the same seeds share a warmup prefix and are not independent across checkpoints."
            },
            checks = new
            {
                seedAndCheckpointCoverage = true,
                decisionAndBudgetLedger = true,
                rowIdentities = true,
                groupMeanContributions = true,
                archiveTestPairs = true,
                numericTolerance = "Paired archive values use abs(a-b) <= 1e-12 * max(1, abs(a), abs(b)). Identity and group checks also scale by the largest term when cancellation is possible. Signs and ties use exact comparisons."
            },
            checkpoints
        };
        var json = JsonSerializer.Serialize(report, JsonOptions);
        Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? throw new InvalidOperationException("Missing output directory."));
        File.WriteAllText(destination, json + "\n");
        Console.WriteLine($"Verified {checkpoints.Length} checkpoints; wrote {destination}.");
        return 0;
    }
}
