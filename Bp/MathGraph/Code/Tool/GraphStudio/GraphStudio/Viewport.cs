using System.Windows;
using System.Windows.Media;

namespace GraphStudio;

internal sealed class Viewport
{
    internal double Scale { get; private set; } = 1;
    internal Vector Offset { get; private set; }
    internal Matrix Matrix => new(Scale, 0, 0, Scale, Offset.X, Offset.Y);
    internal Point ToWorld(Point screen) => new((screen.X - Offset.X) / Scale, (screen.Y - Offset.Y) / Scale);
    internal Point ToScreen(Point world) => Matrix.Transform(world);

    internal bool Zoom(Point anchor, double notches, Size surface)
    {
        double scale = Scale * Math.Pow(1.2, notches);
        if (scale == Scale || !double.IsFinite(scale) || scale <= 0) return false;
        var world = ToWorld(anchor);
        return Set(scale, new(
            Math.FusedMultiplyAdd(-world.X, scale, anchor.X),
            Math.FusedMultiplyAdd(-world.Y, scale, anchor.Y)), surface);
    }

    internal bool Pan(Vector delta, Size surface) => Set(Scale, Offset + delta, surface);

    private bool Set(double scale, Vector offset, Size surface)
    {
        // Rendering uses a single-precision composition matrix. Also require a
        // screen-pixel step to remain distinguishable in the inverse projection.
        if ((float)scale is <= 0 or float.PositiveInfinity || !float.IsFinite((float)offset.X) || !float.IsFinite((float)offset.Y) ||
            !UsableAxis(scale, offset.X, surface.Width) || !UsableAxis(scale, offset.Y, surface.Height)) return false;
        Scale = scale;
        Offset = offset;
        return true;
    }

    private static bool UsableAxis(double scale, double offset, double length)
    {
        double first = -offset / scale;
        double last = (length - offset) / scale;
        return double.IsFinite(first) && double.IsFinite(last) && (1 - offset) / scale > first && (length + 1 - offset) / scale > last;
    }
}
