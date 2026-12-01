namespace MathGraph.RidgeUpstreamProbe;

internal enum Choice { Quadratic, Expand }
internal readonly record struct ProbeSample(double Q, double R);

internal sealed record Signal(double B, double F, double? ClosedFormCoefficient = null)
{
    internal const double Epsilon = 1e-24;
    internal const double MseRatio = 0.95;

    public double? S => B > Epsilon ? (B - F) / B : null;
    public Choice Selection => B > Epsilon && F < MseRatio * B ? Choice.Quadratic : Choice.Expand;
}

internal sealed record Signals(Signal ClosedForm, Signal COnly, Signal Joint);

internal static class Probe
{
    internal const int SampleCount = 32;
    internal const int ShortUpdates = 16;
    internal const int ShortBatchDomain = 33;
    internal const int ClosedFormOverheadPerSample = 4;
    internal const long ClosedFormCost = 2L * SampleCount * (Experiment.RootParameters + ClosedFormOverheadPerSample);
    internal const long ShortTrainingCost = ShortUpdates * (Experiment.BatchSize + 1L) * Experiment.QuadraticParameters;
    internal const long ShortScoringCost = SampleCount * (Experiment.RootParameters + Experiment.QuadraticParameters);
    internal const long ShortCost = ShortTrainingCost + ShortScoringCost;

    internal static Signals Measure(Network checkpoint, Sample[] train, Sample[] decision, ReadOnlySpan<int> batches) =>
        new(ClosedForm(checkpoint, train, decision),
            ShortTrain(checkpoint, train, decision, batches, TrainMask.COnly),
            ShortTrain(checkpoint, train, decision, batches, TrainMask.UpstreamAndC));

    internal static Signal ClosedForm(Network checkpoint, Sample[] train, Sample[] decision)
    {
        var observer = checkpoint.Fork();
        Span<ProbeSample> fit = stackalloc ProbeSample[SampleCount];
        Span<ProbeSample> evaluation = stackalloc ProbeSample[SampleCount];
        for (int i = 0; i < fit.Length; i++) fit[i] = observer.ProbeAtE(train[i]);
        for (int i = 0; i < evaluation.Length; i++) evaluation[i] = observer.ProbeAtE(decision[i]);
        return Fit(fit, evaluation);
    }

    internal static Signal Fit(ReadOnlySpan<ProbeSample> fit, ReadOnlySpan<ProbeSample> decision)
    {
        if (fit.Length != SampleCount || decision.Length != SampleCount)
            throw new ArgumentException("Both probe sets must have exactly 32 samples.");

        double qr = 0, qq = 0;
        foreach (var (q, r) in fit)
        {
            qr += q * r;
            qq += q * q;
        }
        double coefficient = qq <= Signal.Epsilon ? 0 : qr / qq;
        double baseline = 0, fitted = 0;
        foreach (var (q, r) in decision)
        {
            double error = r - coefficient * q;
            baseline += r * r;
            fitted += error * error;
        }
        return new(baseline / SampleCount, fitted / SampleCount, coefficient);
    }

    private static Signal ShortTrain(Network checkpoint, Sample[] train, Sample[] decision,
        ReadOnlySpan<int> batches, TrainMask mask)
    {
        if (batches.Length != ShortUpdates * Experiment.BatchSize || decision.Length != SampleCount)
            throw new ArgumentException("Short probes require 16 full batches and 32 decision samples.");

        var candidate = checkpoint.Fork(quadraticE: true);
        candidate.Train(train, batches, Experiment.BatchSize, Experiment.Rate, mask);
        double baseline = Experiment.Mse(checkpoint, decision);
        double fitted = Experiment.Mse(candidate, decision);
        return new(baseline, fitted);
    }
}
