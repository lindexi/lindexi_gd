using System.Windows.Media.Media3D;

namespace FourierProjections3D.Wpf;

/// <summary>计算空间傅里叶级数及其各轴的实投影。</summary>
public static class SpatialFourier
{
    internal const int AxisCount = 3;
    private const int CoefficientsPerOrder = 2 * AxisCount;

    /// <summary>
    /// 按 [x0, y0, z0, ax, bx, ay, by, az, bz, …] 求值；每对系数依次乘以该阶的余弦和正弦。
    /// 系数和弧度必须有限；超出 double 可表示范围的坐标返回对应符号的无穷大。
    /// </summary>
    public static Point3D Evaluate(double[] coefficients, double radians)
    {
        Span<FourierAxisBasis> axes = stackalloc FourierAxisBasis[AxisCount];
        return Evaluate(coefficients, radians, [], axes);
    }

    internal static int GetOrderCount(double[] coefficients)
    {
        ArgumentNullException.ThrowIfNull(coefficients);
        if (coefficients.Length < AxisCount || (coefficients.Length - AxisCount) % CoefficientsPerOrder != 0)
        {
            throw new ArgumentException(null, nameof(coefficients));
        }

        return (coefficients.Length - AxisCount) / CoefficientsPerOrder;
    }

    internal static Point3D Evaluate(double[] coefficients, double radians, Span<FourierAxisStep> steps,
        Span<FourierAxisBasis> axes)
    {
        int orderCount = GetOrderCount(coefficients);
        if (!double.IsFinite(radians))
        {
            throw new ArgumentOutOfRangeException(nameof(radians));
        }

        // Reduce before multiplying by the order so a complete turn is exactly phase zero.
        radians = Math.IEEERemainder(radians, Math.Tau);

        Span<double> sums = stackalloc double[AxisCount];
        Span<double> corrections = stackalloc double[AxisCount];
        corrections.Clear();
        for (int axis = 0; axis < AxisCount; axis++)
        {
            double magnitude = Math.Abs(coefficients[axis]);
            for (int i = AxisCount + 2 * axis; i < coefficients.Length; i += CoefficientsPerOrder)
            {
                magnitude = Math.Max(magnitude, Math.Max(Math.Abs(coefficients[i]), Math.Abs(coefficients[i + 1])));
            }

            if (!double.IsFinite(magnitude))
            {
                throw new ArgumentException(null, nameof(coefficients));
            }

            int exponent = magnitude == 0 ? 0 : Math.ILogB(magnitude);
            // Leave headroom for all intermediate sums without scaling ordinary coefficients.
            int shift = exponent - Math.Clamp(exponent, -970, 980);
            double factor = Math.ScaleB(1, -shift);
            double offset = coefficients[axis] * factor;
            axes[axis] = new FourierAxisBasis(offset, factor, shift, magnitude);
            sums[axis] = offset;
        }

        for (int order = 0; order < orderCount; order++)
        {
            var (sin, cos) = Math.SinCos((order + 1) * radians);
            int offset = AxisCount + CoefficientsPerOrder * order;
            for (int axis = 0; axis < AxisCount; axis++)
            {
                double a = coefficients[offset + 2 * axis] * axes[axis].Factor;
                double b = coefficients[offset + 2 * axis + 1] * axes[axis].Factor;
                double real = a * cos + b * sin;
                double sum = sums[axis];
                double correction = corrections[axis];
                double end = sum + real;
                // Preserve small contributions when larger terms later cancel.
                corrections[axis] = correction + (Math.Abs(sum) >= Math.Abs(real)
                    ? (sum - end) + real
                    : (real - end) + sum);
                sums[axis] = end;
                if (!steps.IsEmpty)
                {
                    steps[AxisCount * order + axis] = new FourierAxisStep(sum + correction, real,
                        a * sin - b * cos, double.Hypot(a, b), end + corrections[axis]);
                }
            }
        }

        return new Point3D(
            Math.ScaleB(sums[0] + corrections[0], axes[0].Shift),
            Math.ScaleB(sums[1] + corrections[1], axes[1].Shift),
            Math.ScaleB(sums[2] + corrections[2], axes[2].Shift));
    }
}

internal readonly record struct FourierAxisBasis(double Offset, double Factor, int Shift, double Magnitude);

internal readonly record struct FourierAxisStep(double Start, double Real, double Imaginary, double Radius, double End);
