using System.Text.Json;
using System.Text.Json.Serialization;

namespace MathGraph.InteractionIncrementSign;

internal enum IncrementBucket { Undefined, Negative, Zero, PositiveBelowOrEqualGate, AboveGate }

internal sealed record Increment(double? I, IncrementBucket Bucket)
{
    internal const double BaselineMseFloor = 1e-24;
    internal const double GateFraction = 0.05;

    internal static Increment From(double b, double delta)
    {
        if (b <= BaselineMseFloor) return new(null, IncrementBucket.Undefined);

        // Division can round I across the gate even when the archived comparison is equal.
        var bucket = delta switch
        {
            < 0 => IncrementBucket.Negative,
            0 => IncrementBucket.Zero,
            _ when delta <= GateFraction * b => IncrementBucket.PositiveBelowOrEqualGate,
            _ => IncrementBucket.AboveGate
        };
        return new(delta / b, bucket);
    }
}

internal sealed record ArchivedAction(string Selected, string Deployment, double? PortRmse, bool? HandoffPassed,
    bool PaidFallback, int ProbeCost, int HandoffCost);

internal sealed record FixedOutcome(ArchivedAction Action, double TestMse, double ValidationMse);

internal sealed record SeedRow(int Seed, double B, double U, double J, double Delta, double? I, double T, double V,
    IncrementBucket Bucket, bool OldGateHit, ArchivedAction OriginalSelection, FixedOutcome FixedExpand, FixedOutcome FixedQuadratic);

internal sealed record Distribution(int ValidCount, double? Min, double? Median, double? Max)
{
    internal static Distribution Of(IEnumerable<SeedRow> rows)
    {
        var values = rows.Select(row => row.I).OfType<double>().Order().ToArray();
        if (values.Length == 0) return new(0, null, null, null);
        int middle = values.Length / 2;
        double median = values.Length % 2 == 0 ? Midpoint(values[middle - 1], values[middle]) : values[middle];
        return new(values.Length, values[0], median, values[^1]);
    }

    private static double Midpoint(double left, double right)
    {
        double sum = left + right;
        return double.IsFinite(sum) ? sum / 2 : left / 2 + right / 2;
    }
}

internal sealed record WinnerCounts(IncrementBucket Bucket, int FixedQuadraticWins, int FixedExpandWins, int Ties);
internal sealed record BucketSeeds(IncrementBucket Bucket, int[] Seeds);
internal sealed record WinningSubset(int SeedCount, Distribution I, BucketSeeds[] SeedsByBucket);

internal sealed record Checkpoint(int WarmupUpdates, int SeedCount, int OldGateHits, int OldGateMisses,
    int OriginalPaidFallbacks, int FixedExpandPaidFallbacks, Distribution I, WinnerCounts[] TestWinners,
    WinnerCounts[] ValidationWinners, WinningSubset TestFixedQuadraticWins, SeedRow[] Seeds)
{
    internal static Checkpoint Summarize(int warmup, SeedRow[] sortedRows)
    {
        var buckets = Enum.GetValues<IncrementBucket>();
        var testWins = sortedRows.Where(row => row.T > 0).ToArray();
        int hits = sortedRows.Count(row => row.OldGateHit);
        return new(warmup, sortedRows.Length, hits, sortedRows.Length - hits,
            sortedRows.Count(row => row.OriginalSelection.PaidFallback), sortedRows.Count(row => row.FixedExpand.Action.PaidFallback),
            Distribution.Of(sortedRows), Table(row => row.T), Table(row => row.V),
            new(testWins.Length, Distribution.Of(testWins), buckets.Select(bucket => new BucketSeeds(bucket,
                testWins.Where(row => row.Bucket == bucket).Select(row => row.Seed).ToArray())).ToArray()), sortedRows);

        WinnerCounts[] Table(Func<SeedRow, double> metric) => buckets.Select(bucket =>
        {
            var signs = sortedRows.Where(row => row.Bucket == bucket).Select(row => Math.Sign(metric(row))).ToArray();
            return new WinnerCounts(bucket, signs.Count(sign => sign > 0), signs.Count(sign => sign < 0), signs.Count(sign => sign == 0));
        }).ToArray();
    }
}

internal sealed record SignReport(string InputSha256, Checkpoint[] Checkpoints)
{
    public string Schema => "interaction-increment-sign/v1";
    public string Task => "interaction";
    public string FixedPoint => "E";
    public object OldGate => new { baselineMseFloor = Increment.BaselineMseFloor, thresholdFraction = Increment.GateFraction,
        test = "B > baselineMseFloor && delta > thresholdFraction * B" };
    public string IncrementDefinition => "delta = U - J in MSE units; I = delta / B is a fraction, null at or below the baseline floor.";
    public string WinnerDefinition => "T and V are fixed expansion minus fixed quadratic test and validation MSE, respectively, including paid fallbacks. Positive favors fixed quadratic; negative favors fixed expansion; zero is a tie.";
    public string ArchiveValidation => "passed";

    internal static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<IncrementBucket>(JsonNamingPolicy.CamelCase) }
    };
}
