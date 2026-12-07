using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Xml.Linq;

namespace FourierTokens;

internal readonly record struct SvgPoint(double X, double Y)
{
    internal static SvgPoint Lerp(SvgPoint a, SvgPoint b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    internal static double Distance(SvgPoint a, SvgPoint b) => double.Hypot(a.X - b.X, a.Y - b.Y);
}

internal readonly record struct SvgViewport(double Width, double Height, double OriginX, double OriginY,
    double ScaleX, double ScaleY, double OffsetX, double OffsetY)
{
    internal SvgPoint Map(SvgPoint p) => new((p.X - OriginX) * ScaleX + OffsetX, (p.Y - OriginY) * ScaleY + OffsetY);

    internal static bool TryRead(XElement element, out SvgViewport viewport)
    {
        viewport = default;
        string? widthText = (string?)element.Attribute("width");
        string? heightText = (string?)element.Attribute("height");
        string? box = (string?)element.Attribute("viewBox");
        string aspect = ((string?)element.Attribute("preserveAspectRatio") ?? "xMidYMid meet").Trim();
        double x = 0, y = 0, w = 300, h = 150;
        if (box is not null)
        {
            var numbers = new SvgNumbers(box);
            if (!numbers.TryNumber(out x) || !numbers.TryNumber(out y) || !numbers.TryNumber(out w)
                || !numbers.TryNumber(out h) || !numbers.AtEnd || w <= 0 || h <= 0)
                return false;
        }
        double width = w, height = h;
        if (widthText is not null && (!SvgNumbers.TryLength(widthText, out width) || width <= 0)) return false;
        if (heightText is not null && (!SvgNumbers.TryLength(heightText, out height) || height <= 0)) return false;
        if (box is null)
        {
            viewport = new(width, height, 0, 0, 1, 1, 0, 0);
            return true;
        }
        if (widthText is null && heightText is not null) width = height / h * w;
        if (heightText is null && widthText is not null) height = width / w * h;
        double sx = width / w, sy = height / h;
        if (!double.IsFinite(sx) || !double.IsFinite(sy) || sx <= 0 || sy <= 0 || !double.IsFinite(width) || !double.IsFinite(height)) return false;
        if (aspect == "none")
        {
            viewport = new(width, height, x, y, sx, sy, 0, 0);
            return true;
        }
        var alignment = aspect.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (alignment.Length is < 1 or > 2 || alignment.Length == 2 && alignment[1] != "meet") return false;
        string align = alignment[0];
        if (align.Length != 8) return false;
        double ax = align[..4] switch { "xMin" => 0, "xMid" => 0.5, "xMax" => 1, _ => -1 };
        double ay = align[4..] switch { "YMin" => 0, "YMid" => 0.5, "YMax" => 1, _ => -1 };
        if (ax < 0 || ay < 0) return false;
        double scale = Math.Min(sx, sy);
        viewport = new(width, height, x, y, scale, scale, (width - w * scale) * ax, (height - h * scale) * ay);
        return true;
    }
}

internal ref struct SvgNumbers(ReadOnlySpan<char> input)
{
    private readonly ReadOnlySpan<char> text = input;
    private int _position;
    private bool _afterNumber;

    internal bool AtEnd { get { SkipWhitespace(); return _position == text.Length; } }

    internal char ReadCommand()
    {
        if (AtEnd || !char.IsAsciiLetter(text[_position])) return '\0';
        _afterNumber = false;
        return text[_position++];
    }

    internal bool TryNumber(out double value)
    {
        value = 0;
        SkipWhitespace();
        if (_position < text.Length && text[_position] == ',' && _afterNumber)
        {
            _position++;
            SkipWhitespace();
        }
        int start = _position;
        if (_position < text.Length && text[_position] is '+' or '-') _position++;
        int digits = ReadDigits();
        if (_position < text.Length && text[_position] == '.')
        {
            _position++;
            digits += ReadDigits();
        }
        if (digits == 0) return false;
        if (_position < text.Length && text[_position] is 'e' or 'E')
        {
            _position++;
            if (_position < text.Length && text[_position] is '+' or '-') _position++;
            if (ReadDigits() == 0) return false;
        }
        _afterNumber = true;
        return double.TryParse(text[start.._position], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value) && Math.Abs(value) <= 1e9;
    }

    internal static bool TryLength(string text, out double value)
    {
        var span = text.AsSpan().Trim();
        if (span.EndsWith("px", StringComparison.Ordinal)) span = span[..^2];
        var numbers = new SvgNumbers(span);
        return numbers.TryNumber(out value) && numbers.AtEnd;
    }

    private void SkipWhitespace()
    {
        while (_position < text.Length && text[_position] is ' ' or '\t' or '\r' or '\n') _position++;
    }

    private int ReadDigits()
    {
        int start = _position;
        while (_position < text.Length && char.IsAsciiDigit(text[_position])) _position++;
        return _position - start;
    }
}

internal static class SvgOutline
{
    private const int MaxPoints = 4096;
    private const int ArcSteps = 128;

    internal static bool TryRead(XElement element, SvgViewport viewport, CancellationToken cancellationToken,
        out List<SvgPoint> points, out string reason)
    {
        points = [];
        reason = "invalidGeometry";
        switch (element.Name.LocalName)
        {
            case "circle":
            case "ellipse":
                if (!Length(element, "cx", 0, out double cx) || !Length(element, "cy", 0, out double cy)) return false;
                bool circle = element.Name.LocalName == "circle";
                if (!Length(element, circle ? "r" : "rx", 0, out double rx) || rx <= 0) return false;
                double ry = rx;
                if (!circle && (!Length(element, "ry", 0, out ry) || ry <= 0)) return false;
                AddArc(points, cx, cy, rx, ry, 0, ArcSteps * 4);
                return true;
            case "rect":
                if (!Length(element, "x", 0, out double x) || !Length(element, "y", 0, out double y)
                    || !Length(element, "width", 0, out double w) || !Length(element, "height", 0, out double h) || w <= 0 || h <= 0
                    || !Length(element, "rx", 0, out double cornerX) || !Length(element, "ry", 0, out double cornerY)
                    || cornerX < 0 || cornerY < 0) return false;
                if (element.Attribute("rx") is null) cornerX = cornerY;
                if (element.Attribute("ry") is null) cornerY = cornerX;
                cornerX = Math.Min(cornerX, w / 2);
                cornerY = Math.Min(cornerY, h / 2);
                if (cornerX == 0 || cornerY == 0)
                {
                    points.AddRange([new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h)]);
                }
                else
                {
                    AddArc(points, x + w - cornerX, y + h - cornerY, cornerX, cornerY, 0, ArcSteps + 1);
                    AddArc(points, x + cornerX, y + h - cornerY, cornerX, cornerY, 1, ArcSteps + 1);
                    AddArc(points, x + cornerX, y + cornerY, cornerX, cornerY, 2, ArcSteps + 1);
                    AddArc(points, x + w - cornerX, y + cornerY, cornerX, cornerY, 3, ArcSteps + 1);
                }
                return true;
            case "polygon":
                var numbers = new SvgNumbers((string?)element.Attribute("points"));
                while (!numbers.AtEnd)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (points.Count == MaxPoints || !TryPoint(ref numbers, default, out var point)) return false;
                    points.Add(point);
                }
                return points.Count >= 3;
            case "path":
                return TryPath((string?)element.Attribute("d"), viewport, points, cancellationToken, out reason);
            default:
                return false;
        }
    }

    private static bool TryPath(ReadOnlySpan<char> data, SvgViewport viewport, List<SvgPoint> points, CancellationToken cancellationToken, out string reason)
    {
        reason = "invalidPath";
        var numbers = new SvgNumbers(data);
        if (numbers.ReadCommand() is not ('M' or 'm') || !TryPoint(ref numbers, default, out var current)) return false;
        points.Add(current);
        char command = data.TrimStart()[0] == 'M' ? 'L' : 'l';
        char previous = '\0';
        SvgPoint control = default;
        while (!numbers.AtEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            char next = numbers.ReadCommand();
            if (next != '\0') command = next;
            char action = char.ToUpperInvariant(command);
            if (action == 'Z')
            {
                if (numbers.AtEnd) return true;
                reason = "multipleOrTrailingSubpaths";
                return false;
            }
            if (action == 'M')
            {
                reason = "multipleOrTrailingSubpaths";
                return false;
            }
            if (points.Count >= MaxPoints) break;
            var origin = char.IsAsciiLetterLower(command) ? current : default;
            SvgPoint end;
            switch (action)
            {
                case 'L':
                    if (!TryPoint(ref numbers, origin, out end)) return false;
                    points.Add(end);
                    break;
                case 'H':
                case 'V':
                    if (!numbers.TryNumber(out double coordinate)) return false;
                    end = action == 'H' ? new(origin.X + coordinate, current.Y) : new(current.X, origin.Y + coordinate);
                    points.Add(end);
                    break;
                case 'C':
                case 'S':
                    SvgPoint first = previous is 'C' or 'S' ? SvgPoint.Lerp(control, current, 2) : current;
                    if (action == 'C' && !TryPoint(ref numbers, origin, out first)) return false;
                    if (!TryPoint(ref numbers, origin, out control) || !TryPoint(ref numbers, origin, out end)) return false;
                    if (!AddCurve(points, viewport, current, first, control, end)) { reason = "curveTooComplex"; return false; }
                    break;
                case 'Q':
                case 'T':
                    control = previous is 'Q' or 'T' ? SvgPoint.Lerp(control, current, 2) : current;
                    if (action == 'Q' && !TryPoint(ref numbers, origin, out control)) return false;
                    if (!TryPoint(ref numbers, origin, out end)) return false;
                    if (!AddCurve(points, viewport, current, SvgPoint.Lerp(current, control, 2.0 / 3),
                        SvgPoint.Lerp(end, control, 2.0 / 3), end)) { reason = "curveTooComplex"; return false; }
                    break;
                default:
                    reason = "unsupportedPathCommand";
                    return false;
            }
            previous = action;
            current = end;
        }
        reason = numbers.AtEnd ? "openShape" : "curveTooComplex";
        return false;
    }

    private static bool TryPoint(ref SvgNumbers numbers, SvgPoint origin, out SvgPoint point)
    {
        point = default;
        if (!numbers.TryNumber(out double x) || !numbers.TryNumber(out double y)) return false;
        point = new(origin.X + x, origin.Y + y);
        return true;
    }

    private static bool Length(XElement element, string name, double fallback, out double value)
    {
        value = fallback;
        return element.Attribute(name) is not { } attribute || SvgNumbers.TryLength(attribute.Value, out value);
    }

    private static void AddArc(List<SvgPoint> points, double cx, double cy, double rx, double ry, int quadrant, int count)
    {
        for (int i = 0; i < count; i++)
        {
            int step = ArcSteps * quadrant + i;
            var (sin, cos) = (step % (ArcSteps * 4)) switch
            {
                0 => (0.0, 1.0), ArcSteps => (1.0, 0.0), 2 * ArcSteps => (0.0, -1.0), 3 * ArcSteps => (-1.0, 0.0),
                _ => Math.SinCos(step * Math.Tau / (4 * ArcSteps))
            };
            points.Add(new(cx + rx * cos, cy + ry * sin));
        }
    }

    private static bool AddCurve(List<SvgPoint> points, SvgViewport viewport, SvgPoint a, SvgPoint b, SvgPoint c, SvgPoint d)
    {
        // Split at coordinate extrema so viewport checks and the canonical start do not depend on tessellation phase.
        Span<double> extrema = stackalloc double[5];
        int count = 0;
        AddExtrema(a.X, b.X, c.X, d.X, extrema, ref count);
        AddExtrema(a.Y, b.Y, c.Y, d.Y, extrema, ref count);
        extrema[count++] = 1;
        extrema[..count].Sort();
        double previous = 0;
        double sx = viewport.Width > 0 ? viewport.ScaleX : 1, sy = viewport.Height > 0 ? viewport.ScaleY : 1;
        double tolerance = (Distance(a, b) + Distance(b, c) + Distance(c, d)) * 1e-5;
        for (int i = 0; i < count; i++)
        {
            double t = extrema[i];
            if (t - previous <= 1e-12) continue;
            Split(a, b, c, d, (t - previous) / (1 - previous), out var ab, out var abc, out var mid, out var bcd, out var cd);
            if (!Flatten(a, ab, abc, mid, 0)) return false;
            a = mid; b = bcd; c = cd; previous = t;
        }
        return true;

        double Distance(SvgPoint p, SvgPoint q) => double.Hypot((p.X - q.X) * sx, (p.Y - q.Y) * sy);

        bool Flatten(SvgPoint p, SvgPoint q, SvgPoint r, SvgPoint s, int depth)
        {
            if (points.Count >= MaxPoints || depth > 16 || !double.IsFinite(tolerance)) return false;
            if (Math.Max(Distance(q, SvgPoint.Lerp(p, s, 1.0 / 3)), Distance(r, SvgPoint.Lerp(p, s, 2.0 / 3))) <= tolerance)
            {
                points.Add(s);
                return true;
            }
            Split(p, q, r, s, 0.5, out var pq, out var pqr, out var m, out var qrs, out var rs);
            return Flatten(p, pq, pqr, m, depth + 1) && Flatten(m, qrs, rs, s, depth + 1);
        }
    }

    private static void AddExtrema(double a, double b, double c, double d, Span<double> roots, ref int count)
    {
        double u = b - a, v = c - b, w = d - c;
        double quadratic = u - 2 * v + w, linear = 2 * (v - u);
        if (quadratic == 0)
        {
            if (linear != 0) AddRoot(-u / linear, roots, ref count);
            return;
        }
        double discriminant = linear * linear - 4 * quadratic * u;
        if (discriminant < 0) return;
        double q = -0.5 * (linear + Math.CopySign(Math.Sqrt(discriminant), linear));
        AddRoot(q / quadratic, roots, ref count);
        if (q != 0) AddRoot(u / q, roots, ref count);
    }

    private static void AddRoot(double t, Span<double> roots, ref int count)
    {
        if (t > 1e-12 && t < 1 - 1e-12) roots[count++] = t;
    }

    private static void Split(SvgPoint a, SvgPoint b, SvgPoint c, SvgPoint d, double t,
        out SvgPoint ab, out SvgPoint abc, out SvgPoint mid, out SvgPoint bcd, out SvgPoint cd)
    {
        ab = SvgPoint.Lerp(a, b, t);
        var bc = SvgPoint.Lerp(b, c, t);
        cd = SvgPoint.Lerp(c, d, t);
        abc = SvgPoint.Lerp(ab, bc, t);
        bcd = SvgPoint.Lerp(bc, cd, t);
        mid = SvgPoint.Lerp(abc, bcd, t);
    }
}
