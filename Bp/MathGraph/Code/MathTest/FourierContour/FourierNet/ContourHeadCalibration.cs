namespace FourierContour;

internal sealed class ContourHeadCalibration(int featureCount, int outputCount)
{
    private readonly double[,] _gram = new double[featureCount, featureCount];
    private readonly double[,] _right = new double[outputCount, featureCount];
    private int _count;

    internal static void AlignToEllipse(Span<float> coefficients)
    {
        double a = coefficients[2], b = coefficients[3], c = coefficients[4], d = coefficients[5];
        // 白化后初始化椭圆为 (2 cos(t), 2 sin(t))。先统一基频旋向，再最大化与该圆的相关性。
        double direction = a * d - b * c < 0 ? -1 : 1;
        double phase = Math.Atan2(b - direction * c, a + direction * d);
        for (int i = 2, harmonic = 1; i < coefficients.Length; i += 4, harmonic++)
        {
            var (sin, cos) = Math.SinCos(harmonic * phase);
            Rotate(ref coefficients[i], ref coefficients[i + 1], sin, cos, direction);
            Rotate(ref coefficients[i + 2], ref coefficients[i + 3], sin, cos, direction);
        }

        static void Rotate(ref float cosine, ref float sine, double sin, double cos, double direction)
        {
            double originalCosine = cosine;
            cosine = (float)(originalCosine * cos + sine * sin);
            sine = (float)(direction * (sine * cos - originalCosine * sin));
        }
    }

    internal void Add(ReadOnlySpan<float> features, ReadOnlySpan<float> residual)
    {
        // 只累加 Gram 和残差投影，内存不随训练原图数量增长。
        for (int i = 0; i < featureCount; i++)
        {
            double value = features[i];
            for (int j = 0; j <= i; j++)
            {
                _gram[i, j] += value * features[j];
            }
            for (int o = 0; o < outputCount; o++)
            {
                _right[o, i] += value * residual[o];
            }
        }
        _count++;
    }

    internal double[,]? Solve(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_count == 0)
        {
            return null;
        }

        // 用单个隐藏特征的平均中心化能量缩放岭惩罚，而不是用共享均值或整个隐层的总能量。
        int bias = featureCount - 1;
        double trace = 0;
        for (int i = 0; i < bias; i++)
        {
            trace += _gram[i, i] - _gram[bias, i] * _gram[bias, i] / _count;
        }
        double ridge = 0.001 + Math.Max(0, trace) / bias;
        for (int i = 0; i < featureCount; i++)
        {
            _gram[i, i] += i == bias ? 0.5 : ridge;
            for (int j = 0; j <= i; j++)
            {
                double value = _gram[i, j];
                for (int k = 0; k < j; k++)
                {
                    value -= _gram[i, k] * _gram[j, k];
                }
                _gram[i, j] = i == j ? Math.Sqrt(value) : value / _gram[j, j];
            }
        }

        for (int o = 0; o < outputCount; o++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < featureCount; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    _right[o, i] -= _gram[i, j] * _right[o, j];
                }
                _right[o, i] /= _gram[i, i];
            }
            for (int i = featureCount - 1; i >= 0; i--)
            {
                for (int j = i + 1; j < featureCount; j++)
                {
                    _right[o, i] -= _gram[j, i] * _right[o, j];
                }
                _right[o, i] /= _gram[i, i];
            }
        }
        return _right;
    }
}
