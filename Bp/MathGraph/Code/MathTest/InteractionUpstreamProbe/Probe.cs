namespace MathGraph.InteractionUpstreamProbe;

internal readonly record struct Observation(double Q, double R);
internal enum EAction { Quadratic, Expand }

internal sealed record Signal(double BaselineMse, double FittedMse, double? Slope = null)
{
    public double? S => BaselineMse > Probe.EnergyFloor ? (BaselineMse - FittedMse) / BaselineMse : null;
    public EAction Selection => BaselineMse > Probe.EnergyFloor && FittedMse < Probe.RequiredMseRatio * BaselineMse
        ? EAction.Quadratic : EAction.Expand;
}

internal static class Probe
{
    internal const int ClosedFitSamples = 32;
    internal const int ShortUpdates = 16;
    internal const double EnergyFloor = 1e-24;
    internal const double RequiredMseRatio = 0.95;

    internal static Signal ClosedForm(Network root, Sample[] train, Sample[] decision) =>
        Fit(root.ObserveE(train.AsSpan(0, ClosedFitSamples)), root.ObserveE(decision));

    internal static Signal Fit(ReadOnlySpan<Observation> fit, ReadOnlySpan<Observation> decision)
    {
        if (fit.Length != ClosedFitSamples) throw new ArgumentException("Expected 32 fit pairs.", nameof(fit));
        if (decision.Length != Experiment.DecisionSize) throw new ArgumentException("Expected 32 decision pairs.", nameof(decision));

        double cross = 0, energy = 0;
        foreach (var (q, r) in fit)
        {
            cross += q * r;
            energy += q * q;
        }

        double slope = energy <= EnergyFloor ? 0 : cross / energy;
        double baseline = 0, fitted = 0;
        foreach (var (q, r) in decision)
        {
            baseline += r * r;
            double error = r - slope * q;
            fitted += error * error;
        }

        return new(baseline / decision.Length, fitted / decision.Length, slope);
    }

    internal static (Signal COnly, Signal Joint) ShortTrain(Network root, Sample[] train, Sample[] decision, ReadOnlySpan<int> batches)
    {
        var cOnly = root.WithLocalInteraction();
        var joint = cOnly.Fork();
        cOnly.Train(train, batches, ShortUpdates, UpdateScope.COnly);
        joint.Train(train, batches, ShortUpdates, UpdateScope.Joint);
        return (new(Experiment.Mse(root, decision), Experiment.Mse(cOnly, decision)),
            new(Experiment.Mse(root, decision), Experiment.Mse(joint, decision)));
    }
}
