namespace MathGraph.RidgeBlindAction;

internal enum BlindAction { Quadratic, Expand }
internal readonly record struct ProbeSample(double Q, double R);
internal readonly record struct ProbeResult(double B, double BaselineMse, double FittedMse, BlindAction Selection);

internal static class BlindRule
{
    internal const int SampleCount = 32;
    internal const double Epsilon = 1e-24;
    internal const double MseRatio = 0.95;

    internal static ProbeResult Decide(ReadOnlySpan<ProbeSample> fit, ReadOnlySpan<ProbeSample> decision)
    {
        if (fit.Length != SampleCount || decision.Length != SampleCount)
            throw new ArgumentException("Both probe sets must have exactly 32 samples.");

        double qr = 0, qq = 0;
        foreach (var (q, r) in fit)
        {
            qr += q * r;
            qq += q * q;
        }
        double b = qq <= Epsilon ? 0 : qr / qq;
        double baseline = 0, fitted = 0;
        foreach (var (q, r) in decision)
        {
            double error = r - b * q;
            baseline += r * r;
            fitted += error * error;
        }
        baseline /= SampleCount;
        fitted /= SampleCount;
        return new(b, baseline, fitted,
            baseline > Epsilon && fitted < MseRatio * baseline ? BlindAction.Quadratic : BlindAction.Expand);
    }
}
