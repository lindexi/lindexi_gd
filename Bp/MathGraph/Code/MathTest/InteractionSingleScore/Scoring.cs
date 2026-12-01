namespace MathGraph.InteractionSingleScore;

internal sealed record LeafScores(double C, double D, double E)
{
    internal string Winner()
    {
        if (D > C && D >= E) return "D";
        return E > C && E > D ? "E" : "C";
    }
}

internal static class Scoring
{
    internal static IReadOnlyList<string> Points { get; } = Array.AsReadOnly<string>(["C", "D", "E"]);
    internal const int SampleCount = 16;
    internal const double NormFloor = 1e-24;
    internal const long Cost = SampleCount * (2 * Experiment.RootParameters + 3 * 8L);

    internal static LeafScores AtCheckpoint(Network checkpoint, Sample[] train)
    {
        var signals = checkpoint.TraceLossPorts(train.AsSpan(0, SampleCount), Points);
        return new(Measure(signals[0]), Measure(signals[1]), Measure(signals[2]));
    }

    internal static double Measure(ReadOnlySpan<PortSignal> signals)
    {
        double meanU = 0;
        double meanV = 0;
        foreach (var signal in signals)
        {
            meanU += signal.U;
            meanV += signal.V;
        }
        meanU /= SampleCount;
        meanV /= SampleCount;

        double dot = 0;
        double norm = 0;
        foreach (var (u, v, g) in signals)
        {
            double q = (u - meanU) * (v - meanV);
            dot += g * q;
            norm += q * q;
        }
        return norm <= NormFloor ? 0 : dot * dot / (SampleCount * norm);
    }
}
