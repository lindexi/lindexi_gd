using System.Windows;

namespace GraphStudio;

internal static class VertexAlignment
{
    private const double Tolerance = 6;

    internal readonly record struct Result(Point Anchor, Vector Shift, Vertex? XReference, Vertex? YReference);

    internal static Result Resolve(Vertex anchor, Vector freeShift, IReadOnlyDictionary<Guid, Vertex> moving,
        GraphDocument document, Viewport view, Size surface, bool bypass, GraphProjection? projection = null)
    {
        var free = anchor.Position + freeShift;
        var area = new Rect(surface);
        if (bypass || !area.Contains(view.ToScreen(free))) return new(free, freeShift, null, null);

        Vertex? xReference = null;
        Vertex? yReference = null;
        double bestX = Tolerance, bestY = Tolerance;
        foreach (var candidate in (projection ?? new GraphProjection(document)).Visible)
        {
            if (moving.ContainsKey(candidate.Id) || !area.Contains(view.ToScreen(candidate.Position))) continue;

            // The viewport translation cancels when measuring a screen-space distance.
            double dx = Math.Abs(candidate.X - free.X) * view.Scale;
            double dy = Math.Abs(candidate.Y - free.Y) * view.Scale;
            if (IsCloser(dx, bestX, candidate, xReference)) (bestX, xReference) = (dx, candidate);
            if (IsCloser(dy, bestY, candidate, yReference)) (bestY, yReference) = (dy, candidate);
        }

        return new(new Point(xReference?.X ?? free.X, yReference?.Y ?? free.Y),
            new Vector(xReference is null ? freeShift.X : xReference.X - anchor.X,
                yReference is null ? freeShift.Y : yReference.Y - anchor.Y), xReference, yReference);
    }

    private static bool IsCloser(double distance, double best, Vertex candidate, Vertex? reference) =>
        distance < best || (distance == best && (reference is null || candidate.Id.CompareTo(reference.Id) < 0));
}
