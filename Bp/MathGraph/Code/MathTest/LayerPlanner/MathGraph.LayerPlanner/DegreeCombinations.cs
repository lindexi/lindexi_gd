namespace MathGraph.LayerPlanner;

internal static class DegreeCombinations
{
    internal static readonly IComparer<LayerDegree> Order = Comparer<LayerDegree>.Create((left, right) =>
    {
        int ratio = ((long)left.OutputDegree * right.InputDegree).CompareTo((long)right.OutputDegree * left.InputDegree);
        return ratio != 0 ? ratio : right.InputDegree.CompareTo(left.InputDegree);
    });

    internal static IEnumerable<LayerShape> Enumerate(LayerDegree[] degrees, DegreeProfile previous,
        (long Min, long Max) bounds, int width, Action chargeCandidate, CancellationToken cancellationToken)
    {
        if (bounds.Min > bounds.Max || previous.MaxDegree > bounds.Max
            || (width != 0 && (width < previous.MaxDegree || width > previous.Edges || width > bounds.Max)))
            yield break;

        var types = degrees.Where(degree =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return degree.InputDegree <= previous.Width && degree.OutputDegree <= bounds.Max;
        }).ToArray();
        if (types.Length == 0)
            yield break;

        var suffixes = new Suffix[types.Length];
        for (int i = types.Length - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int input = types[i].InputDegree;
            suffixes[i] = i == types.Length - 1 ? new(input, input, input) : new(
                Gcd(input, suffixes[i + 1].Divisor), Math.Min(input, suffixes[i + 1].MinInput), Math.Max(input, suffixes[i + 1].MaxInput));
        }

        int minimumWidth = width == 0 ? previous.MaxDegree : width;
        var frames = new Frame[types.Length];
        int depth = 0;
        if (!Prepare(depth, (int)previous.Edges, 0, 0))
            yield break;

        // An explicit stack lets large allowed sets use the same search without growing the call stack per type.
        while (depth >= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[depth];
            if (frame.Next < 0)
            {
                depth--;
                continue;
            }

            int count = frame.Next;
            frames[depth].Next = depth == types.Length - 1 ? -1 : count - 1;
            frames[depth].Count = count;
            chargeCandidate();
            var degree = types[depth];
            int incoming = frame.Incoming - count * degree.InputDegree;
            long outgoing = frame.Outgoing + (long)count * degree.OutputDegree;
            int totalWidth = frame.Width + count;

            if (incoming != 0)
            {
                if (depth + 1 < types.Length && Prepare(depth + 1, incoming, outgoing, totalWidth))
                    depth++;
                continue;
            }
            if (outgoing < bounds.Min || outgoing > bounds.Max || totalWidth < minimumWidth || (width != 0 && totalWidth != width))
                continue;

            List<LayerDegreeCount> counts = [];
            for (int i = 0; i <= depth; i++)
            {
                if (frames[i].Count != 0)
                    counts.Add(new(types[i], frames[i].Count));
            }
            if (previous.CanConnectTo(DegreeProfile.Create(counts, input: true)))
                yield return new(counts.AsReadOnly(), DegreeProfile.Create(counts, input: false));
        }

        bool Prepare(int index, int incoming, long outgoing, int usedWidth)
        {
            var suffix = suffixes[index];
            if (outgoing > bounds.Max || incoming % suffix.Divisor != 0
                || usedWidth + incoming / suffix.MinInput < minimumWidth
                || (width != 0 && (long)incoming > (long)(width - usedWidth) * suffix.MaxInput))
                return false;

            var slowest = types[index];
            var fastest = types[^1];
            if ((long)incoming * slowest.OutputDegree / slowest.InputDegree > bounds.Max - outgoing
                || (long)incoming * fastest.OutputDegree / fastest.InputDegree < bounds.Min - outgoing)
                return false;

            int max = (int)Math.Min(incoming / slowest.InputDegree, (bounds.Max - outgoing) / slowest.OutputDegree);
            if (width != 0)
                max = Math.Min(max, width - usedWidth);
            if (index == types.Length - 1 && max != incoming / slowest.InputDegree)
                return false;
            frames[index] = new(incoming, outgoing, usedWidth, max);
            return true;
        }
    }

    internal static int Gcd(int x, int y)
    {
        while (y != 0)
            (x, y) = (y, x % y);
        return x;
    }

    private readonly record struct Suffix(int Divisor, int MinInput, int MaxInput);

    private struct Frame(int incoming, long outgoing, int width, int next)
    {
        internal readonly int Incoming = incoming;
        internal readonly long Outgoing = outgoing;
        internal readonly int Width = width;
        internal int Next = next;
        internal int Count;
    }
}
