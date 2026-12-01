namespace MathGraph.RidgeSingleScore;

internal readonly record struct LeafObservation(double U, double V, double Y, double G);
internal sealed record LeafScores(double C, double D, double E)
{
    // Strict comparisons retain the first maximum in ordinal C, D, E order.
    internal string Winner => D > C ? (E > D ? "E" : "D") : (E > C ? "E" : "C");
}

internal static class SingleScore
{
    internal const int Count = 16;
    internal const double MinimumEnergy = 1e-24;
    internal const long Cost = Count * (2 * Experiment.RootParameters + 3 * 8);
    internal static IReadOnlyList<string> Points { get; } = Array.AsReadOnly<string>(["C", "D", "E"]);

    internal static LeafScores Evaluate(Network checkpoint, Sample[] train)
    {
        var traces = checkpoint.ObserveLoss(train.AsSpan(0, Count));
        return new(Measure(traces[0]), Measure(traces[1]), Measure(traces[2]));
    }

    internal static double Measure(LeafObservation[] trace)
    {
        Span<double> direction = stackalloc double[Count];
        CenteredProducts(trace, direction);
        double energy = 0;
        double projection = 0;
        for (int i = 0; i < Count; i++)
        {
            energy += direction[i] * direction[i];
            projection += trace[i].G * direction[i];
        }
        return energy <= MinimumEnergy ? 0 : projection * projection / (Count * energy);
    }

    internal static void CenteredProducts(LeafObservation[] trace, Span<double> direction)
    {
        double meanU = trace.Average(row => row.U);
        double meanV = trace.Average(row => row.V);
        for (int i = 0; i < Count; i++)
            direction[i] = (trace[i].U - meanU) * (trace[i].V - meanV);
    }
}
