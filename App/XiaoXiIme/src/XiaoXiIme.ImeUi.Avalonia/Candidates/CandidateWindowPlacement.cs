using Avalonia;

namespace XiaoXiIme.ImeUi.Avalonia;

/// <summary>Places a logical-size candidate window in a physical-pixel working area.</summary>
public static class CandidateWindowPlacement
{
    /// <summary>Maps UI Automation screen geometry to a caret line inside the focused editor.</summary>
    public static PixelRect? ResolveCaret(PixelRect editor, double[]? rectangle, bool previousCharacter = false)
    {
        if (rectangle is not [var left, var top, var width, var height] || width < 0 || height <= 0 ||
            !double.IsFinite(width) || !double.IsFinite(height))
        {
            return null;
        }

        var x = previousCharacter ? left + width : left;
        var bottom = top + height;
        if (!(x >= editor.X && x <= editor.Right && top >= editor.Y && bottom <= editor.Bottom))
        {
            return null;
        }

        var y = (int)Math.Floor(top);
        return new PixelRect((int)Math.Round(x), y, 0, (int)Math.Ceiling(bottom) - y);
    }

    /// <summary>Flips above the exclusion top when needed, then clamps to the working area.</summary>
    public static PixelPoint Calculate
    (
        PixelPoint anchor, int excludeTop, Size logicalSize, double scaling, PixelRect workArea,
        PixelRect? exclusion = null, PixelPoint? previous = null
    )
    {
        if (!double.IsFinite(scaling) || scaling <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(scaling));
        }

        var width = (int)Math.Ceiling(Math.Max(0, logicalSize.Width) * scaling);
        var height = (int)Math.Ceiling(Math.Max(0, logicalSize.Height) * scaling);
        var y = (long)anchor.Y + height > workArea.Bottom ? (long)excludeTop - height : anchor.Y;

        PixelPoint Clamp(long x, long top) => new
        (
            (int)Math.Clamp(x, workArea.X, Math.Max((long)workArea.X, (long)workArea.Right - width)),
            (int)Math.Clamp(top, workArea.Y, Math.Max((long)workArea.Y, (long)workArea.Bottom - height))
        );

        var area = exclusion.GetValueOrDefault();
        bool Overlaps(PixelPoint p) => area.Width > 0 && area.Height > 0 &&
            p.X < area.Right && (long)p.X + width > area.X && p.Y < area.Bottom && (long)p.Y + height > area.Y;

        // Keep the same corner when content shrinks. Growth only moves the constrained axis.
        var x = previous?.X ?? anchor.X;
        if (previous is { } last && (last.Y == anchor.Y || (long)last.Y + height <= excludeTop))
        {
            var retained = Clamp(x, last.Y);
            if (retained.Y == last.Y && !Overlaps(retained)) return retained;
        }

        var position = Clamp(x, y);
        if (!Overlaps(position))
        {
            return position;
        }

        // Clamping can move a below/above placement back into the excluded region; try every free side.
        foreach (var candidate in new[]
                 {
                     Clamp(anchor.X, area.Bottom), Clamp(anchor.X, (long)area.Y - height),
                     Clamp(area.Right, anchor.Y), Clamp((long)area.X - width, anchor.Y)
                 })
        {
            if (!Overlaps(candidate))
            {
                return candidate;
            }
        }

        return position;
    }
}