using System.Windows;

namespace FourierEpicycles.Wpf;

/// <summary>一个转子在图像坐标中的位置；方向 +1 为顺时针，-1 为逆时针。</summary>
public readonly record struct RotorStep(int Order, int Direction, Point Center, Point Tip, double Radius);

/// <summary>将实数傅里叶系数分解为一对反向旋转的复数转子。</summary>
public static class EpicycleGeometry
{
    /// <summary>从 DC 出发，按阶依次求出正、负两个转子。每阶的系数顺序为 a、b、c、d。</summary>
    public static IReadOnlyList<RotorStep> Evaluate(float[] coefficients, double radians)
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

        int orderCount = (coefficients.Length - 2) / 4;
        var steps = new RotorStep[2 * orderCount];
        var center = new Point(coefficients[0], coefficients[1]);
        radians = Math.IEEERemainder(radians, Math.Tau);
        for (int i = 0; i < orderCount; i++)
        {
            int offset = 2 + 4 * i;
            double a = coefficients[offset];
            double b = coefficients[offset + 1];
            double c = coefficients[offset + 2];
            double d = coefficients[offset + 3];
            int order = i + 1;
            var (sin, cos) = Math.SinCos(order * radians);

            var positive = EvaluateRotor(order, +1, center, (a + d) / 2, (c - b) / 2, sin, cos);
            var negative = EvaluateRotor(order, -1, positive.Tip, (a - d) / 2, (c + b) / 2, -sin, cos);
            steps[2 * i] = positive;
            steps[2 * i + 1] = negative;
            center = negative.Tip;
        }

        return steps;
    }

    private static RotorStep EvaluateRotor(int order, int direction, Point center, double x, double y, double sin, double cos)
    {
        var tip = new Point(center.X + (x * cos - y * sin), center.Y + (x * sin + y * cos));
        return new RotorStep(order, direction, center, tip, Math.Sqrt(x * x + y * y));
    }
}
