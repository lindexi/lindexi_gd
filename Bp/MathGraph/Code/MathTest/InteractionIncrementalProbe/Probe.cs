namespace MathGraph.InteractionIncrementalProbe;

internal sealed record ProbeScores(double B, double U, double J)
{
    private bool Rankable => B > Probe.EnergyFloor;
    public double? S => Rankable ? (B - J) / B : null;
    public double? A => Rankable ? (B - U) / B : null;
    public double? I => Rankable ? (U - J) / B : null;

    public ActionChoice TotalDecision => Rankable && J < Probe.RequiredMseRatio * B
        ? ActionChoice.Quadratic : ActionChoice.Expand;

    public ActionChoice IncrementDecision => Rankable && U - J > Probe.RequiredIncrement * B
        ? ActionChoice.Quadratic : ActionChoice.Expand;
}

internal static class Probe
{
    internal const int ShortUpdates = 16;
    internal const double EnergyFloor = 1e-24;
    internal const double RequiredMseRatio = 0.95;
    internal const double RequiredIncrement = 0.05;

    internal static ProbeScores Measure(Network checkpoint, Sample[] train, Sample[] decision, ReadOnlySpan<int> batches)
    {
        var upstream = checkpoint.WithLocalInteraction();
        var joint = checkpoint.WithLocalInteraction();
        upstream.Train(train, batches, ShortUpdates, UpdateScope.UpstreamOnly);
        joint.Train(train, batches, ShortUpdates, UpdateScope.Joint);
        return new(Experiment.Mse(checkpoint, decision), Experiment.Mse(upstream, decision), Experiment.Mse(joint, decision));
    }
}
