using System.Windows;

namespace FourierProjections.Wpf;

/// <summary>将 X 和 Y 的傅里叶分量分别投影到实轴并累加。</summary>
public static class ProjectionGeometry
{
    /// <summary>计算图像坐标（Y 向下为正）。系数按 [x0, y0, a1, b1, c1, d1, …] 排列。</summary>
    public static Point Evaluate(float[] coefficients, double radians) => Evaluate(coefficients, radians, []);

    internal static Point Evaluate(float[] coefficients, double radians, Span<ProjectionStep> steps)
    {
        ArgumentNullException.ThrowIfNull(coefficients);
        if (coefficients.Length < 2 || (coefficients.Length - 2) % 4 != 0)
        {
            throw new ArgumentException(null, nameof(coefficients));
        }

        if (!double.IsFinite(radians))
        {
            throw new ArgumentOutOfRangeException(nameof(radians));
        }

        // 右侧轨迹把闭合帧直接设为起点；中间帧保留共享库使用的相位。
        if (Math.Abs(radians) >= Math.Tau)
        {
            radians = Math.IEEERemainder(radians, Math.Tau);
        }

        double x = coefficients[0];
        double y = coefficients[1];
        for (int i = 0; i < (coefficients.Length - 2) / 4; i++)
        {
            int offset = 2 + 4 * i;
            var (sin, cos) = Math.SinCos((i + 1) * radians);
            var xStep = Project(x, coefficients[offset], coefficients[offset + 1], sin, cos);
            var yStep = Project(y, coefficients[offset + 2], coefficients[offset + 3], sin, cos);
            if (!steps.IsEmpty)
            {
                steps[2 * i] = xStep;
                steps[2 * i + 1] = yStep;
            }

            x = xStep.Sum;
            y = yStep.Sum;
        }

        return new Point(x, y);
    }

    private static ProjectionStep Project(double start, double cosine, double sine, double sin, double cos) =>
        new(start, cosine * cos + sine * sin, cosine * sin - sine * cos, cosine, sine);
}

internal readonly record struct ProjectionStep(double Start, double Real, double Imaginary, double Cosine, double Sine)
{
    internal double Sum => Start + Real;
    internal double Radius => Math.Sqrt(Cosine * Cosine + Sine * Sine);
}
