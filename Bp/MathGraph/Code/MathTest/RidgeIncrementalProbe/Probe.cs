namespace MathGraph.RidgeIncrementalProbe;

internal sealed record Signals(double B, double U, double J)
{
    internal const double Epsilon = 1e-24;
    internal const double Threshold = 0.05;
    internal const double TotalMseRatio = 0.95;

    public double? S => B > Epsilon ? (B - J) / B : null;
    public double? A => B > Epsilon ? (B - U) / B : null;
    public double? I => B > Epsilon ? (U - J) / B : null;
    public Choice TotalSelection => B > Epsilon && J < TotalMseRatio * B ? Choice.Quadratic : Choice.Expand;
    public Choice IncrementalSelection => B > Epsilon && U - J > Threshold * B ? Choice.Quadratic : Choice.Expand;
}

internal static class Probe
{
    internal const int SampleCount = 32;
    internal const int ShortUpdates = 16;
    internal const int BatchDomain = 33;
    internal const long TrainingCost = ShortUpdates * (Experiment.BatchSize + 1L) * Experiment.QuadraticParameters;
    internal const long SingleCost = TrainingCost + SampleCount * (Experiment.RootParameters + Experiment.QuadraticParameters);
    internal const long PairedCost = 2 * TrainingCost + SampleCount * (Experiment.RootParameters + 2 * Experiment.QuadraticParameters);

    internal static Signals Measure(Network checkpoint, Sample[] train, Sample[] decision, ReadOnlySpan<int> batches)
    {
        if (checkpoint.ParameterCount != Experiment.RootParameters || batches.Length != ShortUpdates * Experiment.BatchSize ||
            decision.Length != SampleCount)
            throw new ArgumentException("Paired probes require a root checkpoint, 16 full batches and 32 decision samples.");

        var upstream = checkpoint.Fork(quadraticE: true);
        var joint = checkpoint.Fork(quadraticE: true);
        upstream.Train(train, batches, Experiment.BatchSize, Experiment.Rate, TrainMask.UpstreamOnly);
        joint.Train(train, batches, Experiment.BatchSize, Experiment.Rate, TrainMask.UpstreamAndC);
        // Only scalar scores leave the probe; deployment still starts from the root checkpoint.
        return new(Experiment.Mse(checkpoint, decision), Experiment.Mse(upstream, decision), Experiment.Mse(joint, decision));
    }
}
