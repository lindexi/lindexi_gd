namespace MathGraph.OperatorVsExpansion;

// Same SplitMix64 stream as StructureSelection, with separate domains for each use.
internal sealed class RandomStream(int seed, int domain)
{
    private ulong state = ((ulong)(uint)seed << 32) | (uint)domain;

    private ulong Next()
    {
        unchecked
        {
            ulong z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    internal double Uniform() => (Next() >> 11) * (1.0 / (1UL << 53));

    internal int Index(int count)
    {
        ulong bound = (ulong)count;
        ulong threshold = unchecked(0UL - bound) % bound;
        ulong n;
        do n = Next(); while (n < threshold);
        return (int)(n % bound);
    }
}
