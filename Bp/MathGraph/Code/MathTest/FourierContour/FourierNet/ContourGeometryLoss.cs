namespace FourierContour;

internal static class ContourGeometryLoss
{
    private const int SampleCount = 128;
    private const int EdgesPerGroup = 8;
    private const double SampleWeight = 0.5 / SampleCount;
    private const double OrderedWeight = 0.03;
    private const double TailWeight = 0.15;
    private const double PhaseStep = Math.Tau / SampleCount;
    private static readonly (double Sin, double Cos)[] Harmonics = CreateHarmonics();

    /// <summary>
    /// 128 点双向闭合折线距离的平方均值，加上少量六阶均值距离的平方与对齐后的有序均方误差。
    /// 单位为输入坐标的平方（图像归一化或训练白化坐标），不按轮廓粗细或周长缩放。
    /// </summary>
    /// <remarks>
    /// 系数布局为 [x0,y0,a1,b1,c1,d1,...]。非空 gradient 会被覆写为对 predicted 的梯度。
    /// 有序项允许连续相位和反向；折线项在非整步移相时仍有离散误差。
    /// 最近线段或最佳对齐切换处采用所选分支的梯度。
    /// </remarks>
    internal static double Compute(ReadOnlySpan<float> predicted, ReadOnlySpan<float> target, Span<float> gradient)
    {
        ValidateCoefficients(predicted, nameof(predicted));
        ValidateCoefficients(target, nameof(target));
        if (!gradient.IsEmpty && gradient.Length != predicted.Length)
        {
            throw new ArgumentException("梯度长度必须与预测系数一致。", nameof(gradient));
        }

        Span<(double X, double Y)> predictedPoints = stackalloc (double, double)[SampleCount];
        Span<(double X, double Y)> targetPoints = stackalloc (double, double)[SampleCount];
        Sample(predicted, predictedPoints);
        Sample(target, targetPoints);
        double centerX = (double)predicted[0] - target[0];
        double centerY = (double)predicted[1] - target[1];

        Span<(double X, double Y)> pointGradient = gradient.IsEmpty
            ? Span<(double, double)>.Empty
            : stackalloc (double, double)[SampleCount];
        pointGradient.Clear();

        double total = DirectedDistance(predictedPoints, targetPoints, centerX, centerY, pointGradient, default)
            + DirectedDistance(targetPoints, predictedPoints, -centerX, -centerY, default, pointGradient);
        Span<double> sums = gradient.IsEmpty ? Span<double>.Empty : stackalloc double[gradient.Length];
        if (!sums.IsEmpty)
        {
            sums.Clear();
            ProjectGradient(pointGradient, sums);
        }

        total = total * SampleWeight + OrderedDistance(predicted, target, centerX, centerY, sums);
        for (int i = 0; i < gradient.Length; i++)
        {
            gradient[i] = (float)sums[i];
        }

        return total;
    }

    private static double OrderedDistance(ReadOnlySpan<float> predicted, ReadOnlySpan<float> target,
        double centerX, double centerY, Span<double> gradient)
    {
        int sharedOrder = (Math.Min(predicted.Length, target.Length) - 2) / 4;
        Span<(double Cos, double Sin)> forward = stackalloc (double, double)[sharedOrder];
        Span<(double Cos, double Sin)> reverse = stackalloc (double, double)[sharedOrder];
        for (int k = 0; k < sharedOrder; k++)
        {
            int j = 2 + k * 4;
            double ac = (double)predicted[j] * target[j] + (double)predicted[j + 2] * target[j + 2];
            double bd = (double)predicted[j + 1] * target[j + 1] + (double)predicted[j + 3] * target[j + 3];
            double ad = (double)predicted[j] * target[j + 1] + (double)predicted[j + 2] * target[j + 3];
            double bc = (double)predicted[j + 1] * target[j] + (double)predicted[j + 3] * target[j + 2];
            double weight = HarmonicWeight(k + 1);
            forward[k] = (weight * (ac + bd), weight * (ad - bc));
            reverse[k] = (weight * (ac - bd), weight * (ad + bc));
        }

        var (phase, correlation) = Align(forward);
        var (reversePhase, reverseCorrelation) = Align(reverse);
        int direction = 1;
        if (reverseCorrelation > correlation)
        {
            phase = reversePhase;
            direction = -1;
        }

        // Parseval：每对正余弦的平方和乘 1/2 即等参数有序点的均方误差。
        // 高频仅放大对齐后的残差，不压低目标自身的尖角或薄边。
        double loss = OrderedWeight * (centerX * centerX + centerY * centerY);
        if (!gradient.IsEmpty)
        {
            gradient[0] += 2 * OrderedWeight * centerX;
            gradient[1] += 2 * OrderedWeight * centerY;
        }

        int order = (Math.Max(predicted.Length, target.Length) - 2) / 4;
        for (int k = 1; k <= order; k++)
        {
            int j = 2 + (k - 1) * 4;
            var (sin, cos) = Math.SinCos(k * phase);
            double weight = OrderedWeight * HarmonicWeight(k);
            for (int axis = j; axis < j + 4; axis += 2)
            {
                double a = axis < target.Length ? target[axis] : 0;
                double b = axis < target.Length ? target[axis + 1] : 0;
                double da = (axis < predicted.Length ? predicted[axis] : 0) - (a * cos + b * sin);
                double db = (axis < predicted.Length ? predicted[axis + 1] : 0) - direction * (b * cos - a * sin);
                loss += 0.5 * weight * (da * da + db * db);
                if (axis < gradient.Length)
                {
                    gradient[axis] += weight * da;
                    gradient[axis + 1] += weight * db;
                }
            }
        }

        return loss;
    }

    private static double HarmonicWeight(int harmonic)
    {
        double ratio = (double)harmonic / ContourData.Order;
        double squared = ratio * ratio;
        return 1 + 2 * squared * squared;
    }

    private static (double Phase, double Correlation) Align(ReadOnlySpan<(double Cos, double Sin)> products)
    {
        double scale = 0;
        foreach (var (cos, sin) in products)
        {
            scale += Math.Abs(cos) + Math.Abs(sin);
        }

        if (scale == 0)
        {
            return (0, 0);
        }

        double best = double.NegativeInfinity;
        int bestIndex = 0;
        for (int i = 0; i < SampleCount; i++)
        {
            double value = 0;
            var basis = Harmonics.AsSpan(i * ContourData.Order, products.Length);
            for (int k = 0; k < basis.Length; k++)
            {
                value += products[k].Cos * basis[k].Cos + products[k].Sin * basis[k].Sin;
            }

            if (value > best)
            {
                best = value;
                bestIndex = i;
            }
        }

        // 用解析导数细化最佳循环对齐；括区防止牛顿步越过邻近峰值。
        double phase = bestIndex * PhaseStep;
        double left = phase - PhaseStep, right = phase + PhaseStep;
        for (int i = 0; i < 20; i++)
        {
            double value = 0, slope = 0, curvature = 0;
            for (int k = 1; k <= products.Length; k++)
            {
                var (sin, cos) = Math.SinCos(k * phase);
                var product = products[k - 1];
                double term = product.Cos * cos + product.Sin * sin;
                value += term;
                slope += k * (product.Sin * cos - product.Cos * sin);
                curvature -= k * k * term;
            }

            best = value;
            if (Math.Abs(slope) <= 1e-13 * scale || i == 19)
            {
                break;
            }

            if (slope > 0)
            {
                left = phase;
            }
            else
            {
                right = phase;
            }

            double next = curvature < 0 ? phase - slope / curvature : double.NaN;
            phase = next > left && next < right ? next : (left + right) * 0.5;
        }

        return (phase, best);
    }

    private static void ValidateCoefficients(ReadOnlySpan<float> coefficients, string paramName)
    {
        if (coefficients.Length < 2 || coefficients.Length > 2 + 4 * ContourData.Order || (coefficients.Length - 2) % 4 != 0)
        {
            throw new ArgumentException("需要两个中心系数，后接每阶四个傅里叶系数。", paramName);
        }

        foreach (float coefficient in coefficients)
        {
            if (!float.IsFinite(coefficient))
            {
                throw new ArgumentException("傅里叶系数必须为有限数。", paramName);
            }
        }
    }

    private static void Sample(ReadOnlySpan<float> coefficients, Span<(double X, double Y)> points)
    {
        int order = (coefficients.Length - 2) / 4;
        for (int i = 0; i < points.Length; i++)
        {
            // 边向量只依赖谐波，先不加中心，以免很短的边在减法中丢失。
            double x = 0, y = 0;
            var basis = Harmonics.AsSpan(i * ContourData.Order, order);
            for (int k = 0; k < basis.Length; k++)
            {
                var (sin, cos) = basis[k];
                int j = 2 + 4 * k;
                x += coefficients[j] * cos + coefficients[j + 1] * sin;
                y += coefficients[j + 2] * cos + coefficients[j + 3] * sin;
            }

            points[i] = (x, y);
        }
    }

    private static double DirectedDistance(
        ReadOnlySpan<(double X, double Y)> points, ReadOnlySpan<(double X, double Y)> boundary,
        double centerX, double centerY, Span<(double X, double Y)> pointGradient,
        Span<(double X, double Y)> boundaryGradient)
    {
        Span<(double Dx, double Dy, double InverseLengthSquared)> edges = stackalloc (double, double, double)[SampleCount];
        for (int j = 0; j < SampleCount; j++)
        {
            var end = boundary[(j + 1) & (SampleCount - 1)];
            double dx = end.X - boundary[j].X;
            double dy = end.Y - boundary[j].Y;
            double lengthSquared = dx * dx + dy * dy;
            edges[j] = (dx, dy, lengthSquared == 0 ? 0 : 1 / lengthSquared);
        }

        const int groupCount = SampleCount / EdgesPerGroup;
        Span<(double MinX, double MinY, double MaxX, double MaxY)> bounds = stackalloc (double, double, double, double)[groupCount];
        for (int group = 0; group < groupCount; group++)
        {
            int first = group * EdgesPerGroup;
            var (minX, minY) = boundary[first];
            double maxX = minX, maxY = minY;
            for (int j = first + 1; j <= first + EdgesPerGroup; j++)
            {
                var (x, y) = boundary[j & (SampleCount - 1)];
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }

            bounds[group] = (minX, minY, maxX, maxY);
        }

        bool needsGradient = !pointGradient.IsEmpty || !boundaryGradient.IsEmpty;
        Span<(double X, double Y, double T, double Squared, int Edge)> matches = needsGradient
            ? stackalloc (double, double, double, double, int)[SampleCount] : default;
        double total = 0, tail = 0, maxSquared = 0;
        for (int i = 0; i < SampleCount; i++)
        {
            // 用同编号的边建立上界；完全坍缩时保留该边，把梯度分散到各预测点。
            var (px, py) = points[i];
            var (bestX, bestY, bestT, bestSquared) = MeasureEdge((px - boundary[i].X) + centerX,
                (py - boundary[i].Y) + centerY, edges[i]);
            int bestEdge = i;
            for (int offset = 0; offset < groupCount; offset++)
            {
                int group = (i / EdgesPerGroup + offset) & (groupCount - 1);
                var (minX, minY, maxX, maxY) = bounds[group];
                double lx = Math.Max(0, Math.Max((px - maxX) + centerX, -((px - minX) + centerX)));
                double ly = Math.Max(0, Math.Max((py - maxY) + centerY, -((py - minY) + centerY)));
                if (lx * lx + ly * ly >= bestSquared)
                {
                    continue;
                }

                int first = group * EdgesPerGroup;
                for (int j = first; j < first + EdgesPerGroup; j++)
                {
                    var (rx, ry, t, squared) = MeasureEdge((px - boundary[j].X) + centerX,
                        (py - boundary[j].Y) + centerY, edges[j]);
                    if (squared < bestSquared)
                    {
                        bestSquared = squared;
                        bestX = rx;
                        bestY = ry;
                        bestT = t;
                        bestEdge = j;
                    }
                }
            }

            total += bestSquared;
            if (bestSquared > maxSquared)
            {
                double ratio = maxSquared / bestSquared;
                tail = tail * ratio * ratio * ratio + 1;
                maxSquared = bestSquared;
            }
            else if (maxSquared > 0)
            {
                double ratio = bestSquared / maxSquared;
                tail += ratio * ratio * ratio;
            }
            if (needsGradient)
            {
                matches[i] = (bestX, bestY, bestT, bestSquared, bestEdge);
            }
        }

        // 六阶均值使少数过冲点仍有梯度，但比硬最大值稳定；开立方后仍是距离平方。
        double tailMean = Math.Cbrt(tail / SampleCount);
        double tailScale = tailMean > 0 ? TailWeight / (tailMean * tailMean) : 0;
        for (int i = 0; i < matches.Length; i++)
        {
            var (bestX, bestY, bestT, bestSquared, bestEdge) = matches[i];
            double ratio = maxSquared > 0 ? bestSquared / maxSquared : 0;
            double scale = 2 * SampleWeight * (1 + tailScale * ratio * ratio);
            double gx = scale * bestX;
            double gy = scale * bestY;
            if (!pointGradient.IsEmpty)
            {
                pointGradient[i].X += gx;
                pointGradient[i].Y += gy;
            }

            if (!boundaryGradient.IsEmpty)
            {
                // 投影在线段内部时残差垂直于边；在端点时 t 固定。两种情形都只需反传插值权重。
                int end = (bestEdge + 1) & (SampleCount - 1);
                boundaryGradient[bestEdge].X -= (1 - bestT) * gx;
                boundaryGradient[bestEdge].Y -= (1 - bestT) * gy;
                boundaryGradient[end].X -= bestT * gx;
                boundaryGradient[end].Y -= bestT * gy;
            }
        }

        return total + TailWeight * SampleCount * tailMean * maxSquared;
    }

    private static (double X, double Y, double T, double Squared) MeasureEdge(double x, double y,
        (double Dx, double Dy, double InverseLengthSquared) edge)
    {
        var (dx, dy, inverseLengthSquared) = edge;
        double t = inverseLengthSquared == 0 ? 0.5 : Math.Clamp((x * dx + y * dy) * inverseLengthSquared, 0, 1);
        x -= t * dx;
        y -= t * dy;
        return (x, y, t, x * x + y * y);
    }

    private static void ProjectGradient(ReadOnlySpan<(double X, double Y)> pointGradient, Span<double> sums)
    {
        int order = (sums.Length - 2) / 4;
        for (int i = 0; i < pointGradient.Length; i++)
        {
            var (x, y) = pointGradient[i];
            sums[0] += x;
            sums[1] += y;
            var basis = Harmonics.AsSpan(i * ContourData.Order, order);
            for (int k = 0; k < basis.Length; k++)
            {
                var (sin, cos) = basis[k];
                int j = 2 + 4 * k;
                sums[j] += x * cos;
                sums[j + 1] += x * sin;
                sums[j + 2] += y * cos;
                sums[j + 3] += y * sin;
            }
        }
    }

    private static (double Sin, double Cos)[] CreateHarmonics()
    {
        var table = new (double, double)[SampleCount * ContourData.Order];
        for (int i = 0; i < SampleCount; i++)
        {
            for (int k = 1; k <= ContourData.Order; k++)
            {
                table[i * ContourData.Order + k - 1] = Math.SinCos(Math.Tau * ((i * k) % SampleCount) / SampleCount);
            }
        }

        return table;
    }
}
