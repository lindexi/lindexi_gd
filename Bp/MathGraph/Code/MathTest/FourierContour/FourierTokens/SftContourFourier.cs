using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using FourierContour;

namespace FourierTokens;

internal static class SftContourFourier
{
    private const int SampleCount = 1024;
    private const int GroupSamples = 128;
    private const int Order = ContourData.Order;
    private const double Epsilon = 1e-9;
    private static readonly (double Sin, double Cos)[] Basis = CreateBasis();

    internal static bool TryFit(List<SvgPoint> points, SvgViewport viewport, CancellationToken cancellationToken,
        out float[] coefficients, out string groupId, out string reason)
    {
        coefficients = [];
        groupId = "";
        reason = "degenerateContour";
        if (points.Count < 3) return false;

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        bool hasViewport = viewport.Width > 0;
        for (int i = 0; i < points.Count; i++)
        {
            var p = hasViewport ? viewport.Map(points[i]) : points[i];
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return false;
            if (hasViewport && (p.X / viewport.Width < -Epsilon || p.X / viewport.Width > 1 + Epsilon
                || p.Y / viewport.Height < -Epsilon || p.Y / viewport.Height > 1 + Epsilon))
            {
                reason = "clippedContour";
                return false;
            }
            points[i] = p;
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
        }

        double width = maxX - minX, height = maxY - minY, size = Math.Max(width, height);
        if (size <= 0 || !double.IsFinite(size) || width / size < Epsilon || height / size < Epsilon) return false;
        var outline = new List<SvgPoint>(points.Count);
        foreach (var p in points)
        {
            var normalized = new SvgPoint((p.X - minX) / size, (p.Y - minY) / size);
            if (outline.Count == 0 || SvgPoint.Distance(outline[^1], normalized) > Epsilon)
                outline.Add(normalized);
        }
        if (outline.Count > 1 && SvgPoint.Distance(outline[0], outline[^1]) <= Epsilon) outline.RemoveAt(outline.Count - 1);
        if (outline.Count < 3) return false;
        if (!IsSimple(outline, cancellationToken))
        {
            reason = "selfIntersectingContour";
            return false;
        }

        double area = 0;
        for (int i = 0; i < outline.Count; i++) area += Cross(outline[i], outline[(i + 1) % outline.Count]);
        if (Math.Abs(area) < Epsilon) return false;
        if (area < 0) outline.Reverse();

        // In SVG's Y-down coordinates positive area is clockwise. Start at the left end of the top extremum.
        int start = 0;
        while (start < outline.Count && outline[start].Y > Epsilon) start++;
        if (start == outline.Count) return false;
        for (int i = start + 1; i < outline.Count; i++)
            if (outline[i].Y <= Epsilon && outline[i].X < outline[start].X) start = i;

        var perimeter = new double[outline.Count + 1];
        for (int i = 0; i < outline.Count; i++)
            perimeter[i + 1] = perimeter[i] + SvgPoint.Distance(outline[(start + i) % outline.Count], outline[(start + i + 1) % outline.Count]);

        var sums = new double[2 + 4 * Order];
        // Group by quantized intrinsic geometry, not type, text, position, paint, or overall size.
        Span<byte> geometryKey = stackalloc byte[GroupSamples * 2 * sizeof(short)];
        int edge = 0;
        for (int i = 0; i < SampleCount; i++)
        {
            if ((i & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            double distance = perimeter[^1] * i / SampleCount;
            while (edge + 1 < outline.Count && perimeter[edge + 1] <= distance) edge++;
            var p = SvgPoint.Lerp(outline[(start + edge) % outline.Count], outline[(start + edge + 1) % outline.Count],
                (distance - perimeter[edge]) / (perimeter[edge + 1] - perimeter[edge]));
            if (i % (SampleCount / GroupSamples) == 0)
            {
                int byteIndex = i / (SampleCount / GroupSamples) * 4;
                BinaryPrimitives.WriteInt16LittleEndian(geometryKey[byteIndex..], (short)Math.Round(p.X * 512));
                BinaryPrimitives.WriteInt16LittleEndian(geometryKey[(byteIndex + 2)..], (short)Math.Round(p.Y * 512));
            }
            double x = hasViewport ? Math.Clamp((minX + p.X * size) / viewport.Width, 0, 1) : p.X;
            double y = hasViewport ? Math.Clamp((minY + p.Y * size) / viewport.Height, 0, 1) : p.Y;
            sums[0] += x;
            sums[1] += y;
            for (int k = 0; k < Order; k++)
            {
                var (sin, cos) = Basis[i * Order + k];
                int term = 2 + 4 * k;
                sums[term] += x * cos;
                sums[term + 1] += x * sin;
                sums[term + 2] += y * cos;
                sums[term + 3] += y * sin;
            }
        }
        coefficients = new float[sums.Length];
        for (int i = 0; i < coefficients.Length; i++)
            coefficients[i] = (float)(sums[i] * (i < 2 ? 1 : 2) / SampleCount);
        groupId = "svg-geometry-v1-" + Convert.ToHexStringLower(SHA256.HashData(geometryKey));
        reason = "";
        return true;
    }

    private static bool IsSimple(List<SvgPoint> outline, CancellationToken cancellationToken)
    {
        int n = outline.Count;
        for (int i = 0; i < n; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var a = outline[i];
            var b = outline[(i + 1) % n];
            var c = outline[(i + 2) % n];
            if (Math.Abs(Orient(a, b, c)) <= 1e-15 && (a.X - b.X) * (c.X - b.X) + (a.Y - b.Y) * (c.Y - b.Y) > 0)
                return false;
            for (int j = i + 2; j < n && (i != 0 || j != n - 1); j++)
            {
                var d = outline[j];
                var e = outline[(j + 1) % n];
                if (Math.Max(a.X, b.X) < Math.Min(d.X, e.X) || Math.Max(d.X, e.X) < Math.Min(a.X, b.X)
                    || Math.Max(a.Y, b.Y) < Math.Min(d.Y, e.Y) || Math.Max(d.Y, e.Y) < Math.Min(a.Y, b.Y)) continue;
                if (Orient(a, b, d) * Orient(a, b, e) <= 0 && Orient(d, e, a) * Orient(d, e, b) <= 0) return false;
            }
        }
        return true;
    }

    private static double Cross(SvgPoint a, SvgPoint b) => a.X * b.Y - a.Y * b.X;
    private static double Orient(SvgPoint a, SvgPoint b, SvgPoint c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static (double Sin, double Cos)[] CreateBasis()
    {
        var basis = new (double, double)[SampleCount * Order];
        for (int i = 0; i < SampleCount; i++)
            for (int k = 0; k < Order; k++)
                basis[i * Order + k] = Math.SinCos(Math.Tau * i * (k + 1) / SampleCount);
        return basis;
    }
}
