using System.Globalization;
using System.Text;

namespace FourierContour;

public static partial class ContourData
{
    private const int CoefficientCount = 2 + 4 * Order;
    private const int ArcSamples = 4096;
    private static readonly int[] StepX = [1, 0, -1, 0];
    private static readonly int[] StepY = [0, 1, 0, -1];

    private static float[] MakeHighResolutionLabel(float[] pixels, int columns, int rows, string path)
    {
        // 在面积平均后的强度上最大化类间方差，避免用极低阈值把抗锯齿边缘当成实心前景。
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        double sum = 0;
        foreach (float pixel in pixels)
        {
            int level = (int)Math.Round(pixel * 255);
            histogram[level]++;
            sum += level;
        }

        int lowerCount = 0;
        double lowerSum = 0;
        double bestVariance = 0;
        float threshold = 1;
        for (int level = 0; level < histogram.Length - 1; level++)
        {
            lowerCount += histogram[level];
            lowerSum += level * (double)histogram[level];
            int upperCount = pixels.Length - lowerCount;
            if (lowerCount == 0 || upperCount == 0)
            {
                continue;
            }

            double lowerMean = lowerSum / lowerCount;
            double upperMean = (sum - lowerSum) / upperCount;
            double difference = upperMean - lowerMean;
            double variance = lowerCount * (double)upperCount * difference * difference;
            if (variance > bestVariance)
            {
                bestVariance = variance;
                threshold = (float)((lowerMean + upperMean) / (2 * 255));
            }
        }

        if (bestVariance == 0)
        {
            throw new ArgumentException("No foreground was found.", nameof(path));
        }

        return FitBoundary(pixels, columns, rows, threshold);
    }

    private static float[] FitBoundary(float[] pixels, int columns, int rows, float threshold)
    {
        var component = FindLargestComponent(pixels, columns, rows, threshold);
        var boundary = TraceOuterBoundary(component, columns, rows);
        var coefficients = new double[CoefficientCount];

        // 在保持原图纵横比的采样网格上计算弧长，拟合时再分别归一化坐标。
        int count = ArcSamples;
        for (int i = 0; i < count; i++)
        {
            double position = (double)i * boundary.Count / count;
            int edge = (int)position;
            double fraction = position - edge;
            var start = boundary[edge];
            var end = boundary[(edge + 1) % boundary.Count];
            double x = (start.X + fraction * (end.X - start.X)) / columns;
            double y = (start.Y + fraction * (end.Y - start.Y)) / rows;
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
        if (coefficients.Length != CoefficientCount ||
            Array.Exists(coefficients, static value => !float.IsFinite(value)))
        {
            throw new ArgumentException($"Expected {CoefficientCount} finite Fourier coefficients.", nameof(coefficients));
        }
    }

    private static bool[] FindLargestComponent(float[] pixels, int columns, int rows, float threshold)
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
                int x = queue[head] % columns;
                int y = queue[head] / columns;
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(rows - 1, y + 1); ny++)
                {
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(columns - 1, x + 1); nx++)
                    {
                        int next = ny * columns + nx;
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

    private static List<(int X, int Y)> TraceOuterBoundary(bool[] component, int columns, int rows)
    {
        int vertexColumns = columns + 1;
        var sides = new bool[vertexColumns * (rows + 1) * 4];
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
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
                int x = (edge / 4) % vertexColumns;
                int y = (edge / 4) / vertexColumns;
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

        bool Contains(int x, int y) => (uint)x < (uint)columns && (uint)y < (uint)rows && component[y * columns + x];
        int Edge(int x, int y, int direction) => 4 * (y * vertexColumns + x) + direction;
    }
}
