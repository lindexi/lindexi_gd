using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MathGraph.InteractionIncrementalProbe;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is ["--self-test"])
        {
            SelfTests.Run();
            Console.WriteLine("Self-tests passed.");
            return 0;
        }
        if (args is not ["--export", var directory] || string.IsNullOrWhiteSpace(directory))
        {
            Console.Error.WriteLine("Usage: InteractionIncrementalProbe --self-test | --export <dir> (relative to the executable)");
            return 2;
        }

        var report = Experiment.Run();
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };
        directory = Path.GetFullPath(directory, AppContext.BaseDirectory);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "increment.json");
        using (var stream = File.Create(path))
            JsonSerializer.Serialize(stream, report, options);
        Console.WriteLine(path);
        foreach (var checkpoint in report.Checkpoints)
        {
            var r = checkpoint.Ranking;
            var a = checkpoint.Arms;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{checkpoint.WarmupUpdates} ({r.RankableCount}/{checkpoint.Seeds.Length}): rho(.,T) I={r.I.SpearmanT:F6} S={r.S.SpearmanT:F6} A={r.A.SpearmanT:F6} I-S={r.IMinusS.SpearmanT:F6}"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  mean test MSE continue={a.Continue.MeanTestMse:F6} quadratic={a.FixedQuadratic.MeanTestMse:F6} expand={a.FixedExpand.MeanTestMse:F6} singleS={a.SingleBranchS.MeanTestMse:F6} matchedS={a.MatchedCostS.MeanTestMse:F6} increment={a.Increment.MeanTestMse:F6}"));
            var pair = checkpoint.PairedTest.VersusMatchedCostS;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  increment - matchedS: mean={pair.MeanDifference:F6} median={pair.MedianDifference:F6} W/T/L={pair.Wins}/{pair.Ties}/{pair.Losses}"));
        }
        return 0;
    }
}
