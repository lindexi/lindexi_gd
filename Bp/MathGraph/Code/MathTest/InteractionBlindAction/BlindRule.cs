namespace MathGraph.InteractionBlindAction;

internal readonly record struct Observation(double Q, double R);
internal enum EAction { Quadratic, Expand }
internal sealed record ProbeResult(double Slope, double BaselineMse, double FittedMse, EAction Selection);

internal static class BlindRule
{
    internal const int SamplesPerBatch = 32;
    internal const double EnergyFloor = 1e-24;
    internal const double RequiredMseRatio = 0.95;

    internal static ProbeResult Decide(ReadOnlySpan<Observation> fit, ReadOnlySpan<Observation> decision)
    {
        if (fit.Length != SamplesPerBatch) throw new ArgumentException("Expected 32 fit pairs.", nameof(fit));
        if (decision.Length != SamplesPerBatch) throw new ArgumentException("Expected 32 decision pairs.", nameof(decision));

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

        baseline /= decision.Length;
        fitted /= decision.Length;
        var action = baseline > EnergyFloor && fitted < RequiredMseRatio * baseline ? EAction.Quadratic : EAction.Expand;
        return new(slope, baseline, fitted, action);
    }
}
