namespace MathGraph.LayerPlanner;

internal sealed class DegreeProfile : IEquatable<DegreeProfile>
{
    private readonly Run[] runs;
    private readonly int hashCode;

    private DegreeProfile(Run[] runs)
    {
        this.runs = runs;
        var hash = new HashCode();
        foreach (var run in runs)
        {
            Width += run.Count;
            Edges += (long)run.Degree * run.Count;
            hash.Add(run);
        }
        hashCode = hash.ToHashCode();
    }

    internal int Width { get; }
    internal long Edges { get; }
    internal int MaxDegree => runs[0].Degree;

    internal static DegreeProfile Boundary(int count) => new([new(1, count)]);

    internal static DegreeProfile Create(IReadOnlyList<LayerDegreeCount> counts, bool input)
    {
        Dictionary<int, int> histogram = [];
        foreach (var (degree, count) in counts)
        {
            int value = input ? degree.InputDegree : degree.OutputDegree;
            histogram[value] = histogram.GetValueOrDefault(value) + count;
        }
        return new(histogram.OrderByDescending(pair => pair.Key).Select(pair => new Run(pair.Key, pair.Value)).ToArray());
    }

    internal bool CanConnectTo(DegreeProfile right)
    {
        if (Edges != right.Edges || MaxDegree > right.Width || right.MaxDegree > Width)
            return false;
        if (MaxDegree == 1 || right.MaxDegree == 1)
            return true;

        // The Gale–Ryser gap is concave on each constant-degree run, so only the run ends need testing.
        int k = 0;
        long prefix = 0;
        int rightIndex = right.runs.Length - 1;
        int rightAbove = right.Width;
        long rightAtMost = 0;
        foreach (var run in runs)
        {
            k += run.Count;
            prefix += (long)run.Degree * run.Count;
            while (rightIndex >= 0 && right.runs[rightIndex].Degree <= k)
            {
                var term = right.runs[rightIndex--];
                rightAbove -= term.Count;
                rightAtMost += (long)term.Degree * term.Count;
            }

            if (prefix > rightAtMost + (long)k * rightAbove)
                return false;
        }
        return true;
    }

    public bool Equals(DegreeProfile? other) => ReferenceEquals(this, other)
        || (other is not null && hashCode == other.hashCode && runs.AsSpan().SequenceEqual(other.runs));

    public override bool Equals(object? obj) => obj is DegreeProfile other && Equals(other);

    public override int GetHashCode() => hashCode;

    private readonly record struct Run(int Degree, int Count);
}

internal sealed record LayerShape(IReadOnlyList<LayerDegreeCount> Counts, DegreeProfile Outputs);
