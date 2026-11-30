using System.Globalization;
using System.Text;

namespace FourierContour;

public static partial class ContourData
{
    private const int CoefficientCount = 2 + 4 * Order;
    private const int Vertices = Side + 1;
    private static readonly int[] StepX = [1, 0, -1, 0];
    private static readonly int[] StepY = [0, 1, 0, -1];

    /// <summary>从最大连通域的外边界计算 [x0,y0,a1,b1,c1,d1,...]。</summary>
    /// <remarks>外边界顺时针，从最上方再最左侧的网格顶点开始；按整张图的宽高归一化。</remarks>
    public static float[] MakeLabel(float[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != Side * Side)
        {
            throw new ArgumentException("Expected 32 × 32 pixels.", nameof(pixels));
        }

        float peak = 0;
        foreach (float pixel in pixels)
        {
            if (!float.IsFinite(pixel) || pixel < 0 || pixel > 1)
            {
                throw new ArgumentException("Pixel intensities must be finite and in [0, 1].", nameof(pixels));
            }

            peak = Math.Max(peak, pixel);
        }

        if (peak == 0)
        {
            throw new ArgumentException("No foreground was found.", nameof(pixels));
        }

        // 上限为满量程的 8%，低对比图放宽至峰值的 20%。
        var component = FindLargestComponent(pixels, Math.Min(0.08f, 0.20f * peak));
        var boundary = TraceOuterBoundary(component);
        var coefficients = new double[CoefficientCount];

        // 每条网格边长度均为 1；每条边取相同数量的样本，保留顶点相位。
        int count = boundary.Count * 8;
        for (int i = 0; i < count; i++)
        {
            int edge = i / 8;
            double fraction = (i % 8) / 8.0;
            var start = boundary[edge];
            var end = boundary[(edge + 1) % boundary.Count];
            double x = (start.X + fraction * (end.X - start.X)) / Side;
            double y = (start.Y + fraction * (end.Y - start.Y)) / Side;
            coefficients[0] += x;
            coefficients[1] += y;
            double t = Math.Tau * i / count;
            for (int k = 1; k <= Order; k++)
            {
                var (sin, cos) = Math.SinCos(k * t);
                int offset = 2 + 4 * (k - 1);
                coefficients[offset] += x * cos;
                coefficients[offset + 1] += x * sin;
                coefficients[offset + 2] += y * cos;
                coefficients[offset + 3] += y * sin;
            }
        }

        var label = new float[CoefficientCount];
        for (int i = 0; i < label.Length; i++)
        {
            label[i] = (float)(coefficients[i] * (i < 2 ? 1 : 2) / count);
        }

        return label;
    }

    /// <summary>在 [0, 2π) 上均匀重建轮廓，不重复首点。</summary>
    public static (double X, double Y)[] Decode(float[] coefficients, int count)
    {
        ValidateCoefficients(coefficients);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var points = new (double X, double Y)[count];
        for (int i = 0; i < count; i++)
        {
            double x = coefficients[0];
            double y = coefficients[1];
            double t = Math.Tau * i / count;
            for (int k = 1; k <= Order; k++)
            {
                var (sin, cos) = Math.SinCos(k * t);
                int offset = 2 + 4 * (k - 1);
                x += coefficients[offset] * cos + coefficients[offset + 1] * sin;
                y += coefficients[offset + 2] * cos + coefficients[offset + 3] * sin;
            }

            points[i] = (x, y);
        }

        return points;
    }

    /// <summary>返回以弧度 t 为参数的两条数值公式。</summary>
    public static string FormatFormula(float[] coefficients)
    {
        ValidateCoefficients(coefficients);
        return FormatAxis('x', 0) + Environment.NewLine + FormatAxis('y', 1);

        string FormatAxis(char axis, int coordinate)
        {
            var formula = new StringBuilder().Append(axis).Append("(t) = ")
                .Append((coefficients[coordinate] == 0 ? 0f : coefficients[coordinate]).ToString("G6", CultureInfo.InvariantCulture));
            for (int k = 1; k <= Order; k++)
            {
                int offset = 2 + 4 * (k - 1) + 2 * coordinate;
                AppendTerm(coefficients[offset], "cos", k);
                AppendTerm(coefficients[offset + 1], "sin", k);
            }

            return formula.ToString();

            void AppendTerm(float coefficient, string function, int k)
            {
                if (coefficient == 0)
                {
                    return;
                }

                formula.Append(coefficient < 0 ? " - " : " + ")
                    .Append(Math.Abs(coefficient).ToString("G6", CultureInfo.InvariantCulture))
                    .Append(" * ").Append(function).Append('(');
                if (k != 1)
                {
                    formula.Append(k.ToString(CultureInfo.InvariantCulture)).Append(" * ");
                }

                formula.Append("t)");
            }
        }
    }

    private static void ValidateCoefficients(float[] coefficients)
    {
        ArgumentNullException.ThrowIfNull(coefficients);
        if (coefficients.Length != CoefficientCount || Array.Exists(coefficients, static value => !float.IsFinite(value)))
        {
            throw new ArgumentException($"Expected {CoefficientCount} finite Fourier coefficients.", nameof(coefficients));
        }
    }

    private static bool[] FindLargestComponent(float[] pixels, float threshold)
    {
        var visited = new bool[pixels.Length];
        var queue = new int[pixels.Length];
        var largest = new bool[pixels.Length];
        int largestCount = 0;
        for (int start = 0; start < pixels.Length; start++)
        {
            if (visited[start] || pixels[start] < threshold || pixels[start] == 0)
            {
                continue;
            }

            int count = 1;
            queue[0] = start;
            visited[start] = true;
            for (int head = 0; head < count; head++)
            {
                int x = queue[head] % Side;
                int y = queue[head] / Side;
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(Side - 1, y + 1); ny++)
                {
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(Side - 1, x + 1); nx++)
                    {
                        int next = ny * Side + nx;
                        if (!visited[next] && pixels[next] >= threshold && pixels[next] > 0)
                        {
                            visited[next] = true;
                            queue[count++] = next;
                        }
                    }
                }
            }

            if (count > largestCount)
            {
                largestCount = count;
                Array.Clear(largest);
                for (int i = 0; i < count; i++)
                {
                    largest[queue[i]] = true;
                }
            }
        }

        return largest;
    }

    private static List<(int X, int Y)> TraceOuterBoundary(bool[] component)
    {
        var sides = new bool[Vertices * Vertices * 4];
        for (int y = 0; y < Side; y++)
        {
            for (int x = 0; x < Side; x++)
            {
                if (!Contains(x, y))
                {
                    continue;
                }

                if (!Contains(x, y - 1)) sides[Edge(x, y, 0)] = true;
                if (!Contains(x + 1, y)) sides[Edge(x + 1, y, 1)] = true;
                if (!Contains(x, y + 1)) sides[Edge(x + 1, y + 1, 2)] = true;
                if (!Contains(x - 1, y)) sides[Edge(x, y + 1, 3)] = true;
            }
        }

        var visited = new bool[sides.Length];
        List<(int X, int Y)> outer = [];
        int outerArea = 0;
        for (int start = 0; start < sides.Length; start++)
        {
            if (!sides[start] || visited[start])
            {
                continue;
            }

            var contour = new List<(int X, int Y)>();
            int area = 0;
            int edge = start;
            do
            {
                visited[edge] = true;
                int x = (edge / 4) % Vertices;
                int y = (edge / 4) / Vertices;
                int direction = edge % 4;
                int nx = x + StepX[direction];
                int ny = y + StepY[direction];
                contour.Add((x, y));
                area += x * ny - nx * y;

                // 在对角接触点左转，让八连通前景共享一条外边界。
                edge = Edge(nx, ny, (direction + 3) % 4);
                if (!sides[edge]) edge = Edge(nx, ny, direction);
                if (!sides[edge]) edge = Edge(nx, ny, (direction + 1) % 4);
            } while (edge != start);

            // 图像 Y 轴向下，外轮廓为正面积，孔洞为负面积。
            if (area > outerArea)
            {
                outer = contour;
                outerArea = area;
            }
        }

        return outer;

        bool Contains(int x, int y) => (uint)x < Side && (uint)y < Side && component[y * Side + x];
        static int Edge(int x, int y, int direction) => 4 * (y * Vertices + x) + direction;
    }
}
