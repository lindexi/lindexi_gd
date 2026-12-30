using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeHost;

/// <summary>Tracks the latest target observation independently of the position shown while composing.</summary>
internal sealed class CompositionAnchor(ImeCandidateAnchor initial)
{
    internal ImeCandidateAnchor Latest { get; private set; } = initial;
    private static long s_startSequence;
    private ImeCandidateAnchor? _start;
    internal ImeCandidateAnchor Displayed => _start ?? Latest;

    internal void Observe(ImeCandidateAnchor next)
    {
        if (next.ObservationSequence < Latest.ObservationSequence) return;
        Latest = next;
        if (_start is not { } start) return;

        if (next.Target != start.Target || next.Quality > start.Quality ||
            (next.Quality == start.Quality && next.Position?.Dpi != start.Position?.Dpi))
        {
            _start = next with { CompositionStartSequence = start.CompositionStartSequence };
        }
    }

    internal void SetComposing(bool composing, bool restart = false)
    {
        if (!composing || restart) _start = null;
        if (composing && _start is null)
        {
            // A new composition can begin without a new target observation.
            _start = Latest with { CompositionStartSequence = Interlocked.Increment(ref s_startSequence) };
        }
    }
}
