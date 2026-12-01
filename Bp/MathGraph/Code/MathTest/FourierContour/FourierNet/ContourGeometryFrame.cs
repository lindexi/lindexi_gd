namespace FourierContour;

internal readonly record struct ContourGeometryFrame(
    double CenterX, double CenterY, double A, double B, double C, double D,
    double ShapeRatio, double Coverage)
{
    internal const int Size = 8;

    internal static ContourGeometryFrame Measure(float[] pixels, int width, int height, int side)
    {
        double mass = 0, mx = 0, my = 0, xx = 0, yy = 0, xy = 0;
        double peak = 0;
        for (int y = 0; y < height; y++)
        {
            double py = y + 0.5 - height * 0.5;
            for (int x = 0; x < width; x++)
            {
                float value = pixels[y * width + x];
                if (!float.IsFinite(value) || value < 0f || value > 1f)
                {
                    throw new ArgumentException("像素强度必须为 [0, 1] 内的有限数。", nameof(pixels));
                }

                double px = x + 0.5 - width * 0.5;
                double vx = value * px;
                double vy = value * py;
                mass += value;
                peak = Math.Max(peak, value);
                mx += vx;
                my += vy;
                xx += vx * px;
                yy += vy * py;
                xy += vx * py;
            }
        }

        if (mass == 0)
        {
            return new ContourGeometryFrame(0.5, 0.5, 0, 0, 0, 0, 0, 0);
        }

        mx /= mass;
        my /= mass;
        // 将像素看作单位面积而非点；单像素宽的笔画也保留可逆的次轴。
        const double pixelVariance = 1.0 / 12;
        xx = Math.Max(0, xx / mass - mx * mx) + pixelVariance;
        yy = Math.Max(0, yy / mass - my * my) + pixelVariance;
        xy = xy / mass - mx * my;
        double determinantRoot = Math.Sqrt(Math.Max(pixelVariance * pixelVariance, xx * yy - xy * xy));
        double trace = xx + yy;
        double rootTrace = Math.Sqrt(trace + 2 * determinantRoot);
        double sxx = (xx + determinantRoot) / rootTrace;
        double sxy = xy / rootTrace;
        double syy = (yy + determinantRoot) / rootTrace;
        // S 是正定平方根。选择椭圆最上方为 t=0、朝右为正向，不需要给特征向量定符号。
        double r = Math.Sqrt(yy);
        double u = -sxy / r;
        double v = -syy / r;
        double majorVariance = 0.5 * (trace + Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy));
        return new ContourGeometryFrame(0.5 + mx / width, 0.5 + my / height,
            (sxx * u + sxy * v) / side, determinantRoot / (r * side), -r / side, 0,
            determinantRoot / majorVariance, Math.Min(2, mass / (4 * Math.PI * determinantRoot * peak)) * 0.5);
    }

    internal static ContourGeometryFrame Read(ReadOnlySpan<float> values) =>
        new(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7]);

    internal void Write(Span<float> values)
    {
        values[0] = (float)CenterX;
        values[1] = (float)CenterY;
        values[2] = (float)A;
        values[3] = (float)B;
        values[4] = (float)C;
        values[5] = (float)D;
        values[6] = (float)ShapeRatio;
        values[7] = (float)Coverage;
    }

    internal ContourGeometryFrame ToImageCoordinates(int side, int width, int height) => this with
    {
        A = A * side / width,
        B = B * side / width,
        C = C * side / height,
        D = D * side / height
    };

    internal bool IsEmpty => B == 0;

    internal (double U, double V) Whiten(double x, double y)
    {
        double u = y / C;
        return (u, (x - A * u) / B);
    }

    internal void TransformCoefficients(ReadOnlySpan<float> source, Span<float> destination, bool whiten)
    {
        ConvertPair(source, destination, 0, 1, whiten, CenterX, CenterY);
        for (int i = 2; i < source.Length; i += 4)
        {
            ConvertPair(source, destination, i, i + 2, whiten, 0, 0);
            ConvertPair(source, destination, i + 1, i + 3, whiten, 0, 0);
        }
    }

    private void ConvertPair(ReadOnlySpan<float> source, Span<float> destination, int x, int y, bool whiten, double dx, double dy)
    {
        if (whiten)
        {
            var (u, v) = Whiten(source[x] - dx, source[y] - dy);
            destination[x] = (float)u;
            destination[y] = (float)v;
        }
        else
        {
            destination[x] = (float)(dx + A * source[x] + B * source[y]);
            destination[y] = (float)(dy + C * source[x] + D * source[y]);
        }
    }
}
