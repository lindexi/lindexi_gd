using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MathGraph.InteractionUpstreamProbe;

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
            Console.Error.WriteLine("Usage: InteractionUpstreamProbe --self-test | --export <dir> (relative to the executable)");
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
        var path = Path.Combine(directory, "probe.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, options) + "\n");
        Console.WriteLine(path);
        foreach (var checkpoint in report.Checkpoints)
        {
            var r = checkpoint.Ranking;
            var a = checkpoint.Arms;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{checkpoint.WarmupUpdates}: rho(S,T) closed={r.Closed.SpearmanST:F6} cOnly={r.COnly.SpearmanST:F6} joint={r.Joint.SpearmanST:F6} delta={r.JointMinusCOnlySpearmanST:F6}"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  mean test MSE continue={a.Continue.MeanTestMse:F6} quadratic={a.FixedQuadratic.MeanTestMse:F6} expand={a.FixedExpand.MeanTestMse:F6} closed={a.PaidClosed.MeanTestMse:F6} cOnly={a.PaidCOnly.MeanTestMse:F6} joint={a.PaidJoint.MeanTestMse:F6}"));
        }
        return 0;
    }
}
