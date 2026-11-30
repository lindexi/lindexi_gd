using System.Numerics;

namespace FourierContour;

internal static class ConvEncoder
{
    internal const int CoarseSide = 6;
    internal const int GridSide = 2 * CoarseSide;
    internal const int KernelSide = 3;
    internal const int ChannelCount = 8;
    private const int PlaneCount = 3;
    private const int KernelSize = KernelSide * KernelSide * PlaneCount;
    private const int CellCount = GridSide * GridSide + CoarseSide * CoarseSide;
    private const int SpatialFeatureCount = 2 * CoarseSide * CoarseSide * ChannelCount;
    private const int FeatureCount = SpatialFeatureCount + 2;
    private const int HiddenCount = 48;
    private const int OutputCount = ContourModel.OutputCount;
    private const int KernelBiasOffset = ChannelCount * KernelSize;
    private const int HiddenWeightOffset = KernelBiasOffset + ChannelCount;
    private const int HiddenBiasOffset = HiddenWeightOffset + HiddenCount * FeatureCount;
    private const int OutputWeightOffset = HiddenBiasOffset + HiddenCount;
    private const int OutputBiasOffset = OutputWeightOffset + OutputCount * HiddenCount;
    internal const int ParameterCount = OutputBiasOffset + OutputCount;

    internal static float[] Prepare(float[] pixels, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if ((long)width * height != pixels.Length)
        {
            throw new ArgumentException("像素数量必须与图像宽高一致。", nameof(pixels));
        }

        int side = Math.Max(width, height);
        var frame = ContourGeometryFrame.Measure(pixels, width, height, side);
        var input = new float[ContourGeometryFrame.Size + CellCount * PlaneCount];
        frame.ToImageCoordinates(side, width, height).Write(input);
        if (frame.IsEmpty)
        {
            return input;
        }

        var fine = input.AsSpan(ContourGeometryFrame.Size, GridSide * GridSide * PlaneCount);
        var coarse = input.AsSpan(ContourGeometryFrame.Size + fine.Length);
        double centerX = frame.CenterX * width;
        double centerY = frame.CenterY * height;
        // 像素间亮度差对应一段边；按白化空间中的切向长度计量，再对总边长归一化。
        var (verticalU, verticalV) = frame.Whiten(0, 1.0 / side);
        float verticalEdgeScale = (float)Math.Sqrt(verticalU * verticalU + verticalV * verticalV);
        float horizontalEdgeScale = (float)frame.Whiten(1.0 / side, 0).V;
        double massTotal = 0, edgeTotal = 0;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            double py = (y + 0.5 - centerY) / side;
            for (int x = 0; x < width; x++)
            {
                float mass = pixels[row + x];
                float verticalEdge = MathF.Abs(mass - (x == 0 ? 0 : pixels[row + x - 1])) +
                    MathF.Abs(mass - (x + 1 == width ? 0 : pixels[row + x + 1]));
                float horizontalEdge = MathF.Abs(mass - (y == 0 ? 0 : pixels[row + x - width])) +
                    MathF.Abs(mass - (y + 1 == height ? 0 : pixels[row + x + width]));
                float edge = verticalEdgeScale * verticalEdge + horizontalEdgeScale * horizontalEdge;
                if (mass == 0 && edge == 0)
                {
                    continue;
                }

                var (u, v) = frame.Whiten((x + 0.5 - centerX) / side, py);
                double r2 = u * u + v * v;
                float moment = mass * (float)(r2 / (4 + r2));
                Splat(fine, GridSide, u, v, mass, edge, moment);
                Splat(coarse, CoarseSide, u, v, mass, edge, moment);
                massTotal += mass;
                edgeTotal += edge;
            }
        }

        Normalize(fine, GridSide, massTotal, edgeTotal);
        Normalize(coarse, CoarseSide, massTotal, edgeTotal);
        return input;
    }

    private static void Splat(Span<float> grid, int side, double u, double v, float mass, float edge, float moment)
    {
        // 对每个像素做双线性质量分配；超出格网的贡献归入边格，不裁掉远端或弱前景。
        double x = Math.Clamp((v / 8 + 0.5) * side - 0.5, 0, side - 1);
        double y = Math.Clamp((0.5 - u / 8) * side - 0.5, 0, side - 1);
        int ix = (int)x;
        int iy = (int)y;
        int jx = Math.Min(ix + 1, side - 1);
        int jy = Math.Min(iy + 1, side - 1);
        float fx = (float)(x - ix);
        float fy = (float)(y - iy);
        AddCell(grid, side * iy + ix, (1 - fx) * (1 - fy), mass, edge, moment);
        AddCell(grid, side * iy + jx, fx * (1 - fy), mass, edge, moment);
        AddCell(grid, side * jy + ix, (1 - fx) * fy, mass, edge, moment);
        AddCell(grid, side * jy + jx, fx * fy, mass, edge, moment);
    }

    private static void AddCell(Span<float> grid, int cell, float weight, float mass, float edge, float moment)
    {
        int offset = cell * PlaneCount;
        grid[offset] += weight * mass;
        grid[offset + 1] += weight * edge;
        grid[offset + 2] += weight * moment;
    }

    private static void Normalize(Span<float> grid, int side, double mass, double edge)
    {
        double areaScale = side * side / mass;
        double edgeScale = edge > 0 ? side * side / edge : 0;
        for (int i = 0; i < grid.Length; i += PlaneCount)
        {
            grid[i] = Compress(grid[i] * areaScale);
            grid[i + 1] = Compress(grid[i + 1] * edgeScale);
            grid[i + 2] = Compress(grid[i + 2] * areaScale);
        }

        static float Compress(double value) => (float)(value / (1 + value));
    }

    internal static float[] Initialize(Random random, float[] meanLabel)
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(meanLabel);
        if (meanLabel.Length != OutputCount)
        {
            throw new ArgumentException("平均轮廓系数数量与模型输出不一致。", nameof(meanLabel));
        }

        var parameters = new float[ParameterCount];
        // 参数只依赖种子：小但非零的输出层使第一步即可训练共享核，零 bias 保留几何参考。
        Fill(parameters.AsSpan(0, KernelBiasOffset), MathF.Sqrt(3f / KernelSize));
        Fill(parameters.AsSpan(HiddenWeightOffset, HiddenCount * FeatureCount), MathF.Sqrt(6f / (FeatureCount + HiddenCount)));
        Fill(parameters.AsSpan(OutputWeightOffset, OutputCount * HiddenCount), 0.05f / MathF.Sqrt(HiddenCount));
        return parameters;

        void Fill(Span<float> weights, float limit)
        {
            for (int i = 0; i < weights.Length; i++)
            {
                weights[i] = limit * (2f * random.NextSingle() - 1f);
            }
        }
    }

    internal static void Forward(float[] parameters, float[] input, Span<float> output)
    {
        var frame = ContourGeometryFrame.Read(input);
        if (frame.IsEmpty)
        {
            output.Clear();
            output[0] = (float)frame.CenterX;
            output[1] = (float)frame.CenterY;
            return;
        }

        Span<float> features = stackalloc float[FeatureCount];
        Span<float> hidden = stackalloc float[HiddenCount];
        Span<float> whitened = stackalloc float[OutputCount];
        Encode(parameters, input, features, hidden, whitened, Span<float>.Empty);
        frame.TransformCoefficients(whitened, output, whiten: false);
    }

    internal static double AccumulateGradient(float[] parameters, float[] input, float[] target, float[] gradient)
    {
        var frame = ContourGeometryFrame.Read(input);
        Span<float> output = stackalloc float[OutputCount];
        Span<float> outputGradient = stackalloc float[OutputCount];
        outputGradient.Clear();
        if (frame.IsEmpty)
        {
            Forward(parameters, input, output);
            return ContourGeometryLoss.Compute(output, target, outputGradient);
        }

        Span<float> features = stackalloc float[FeatureCount];
        Span<float> activations = stackalloc float[CellCount * ChannelCount];
        Span<float> hidden = stackalloc float[HiddenCount];
        Span<float> whitenedTarget = stackalloc float[OutputCount];
        Encode(parameters, input, features, hidden, output, activations);
        // 对目标应用同一固定仿射逆变换。损失梯度已在神经输出坐标，不再乘图像空间的线性变换。
        frame.TransformCoefficients(target, whitenedTarget, whiten: true);
        double loss = ContourGeometryLoss.Compute(output, whitenedTarget, outputGradient);

        Span<float> hiddenGradient = stackalloc float[HiddenCount];
        hiddenGradient.Clear();
        for (int o = 0; o < OutputCount; o++)
        {
            float delta = outputGradient[o] * ResidualScale(o);
            int offset = OutputWeightOffset + o * HiddenCount;
            gradient[OutputBiasOffset + o] += delta;
            AccumulateScaled(gradient.AsSpan(offset, HiddenCount), hidden, delta);
            AccumulateScaled(hiddenGradient, parameters.AsSpan(offset, HiddenCount), delta);
        }

        Span<float> featureGradient = stackalloc float[FeatureCount];
        featureGradient.Clear();
        for (int h = 0; h < HiddenCount; h++)
        {
            float delta = hiddenGradient[h] * (1 - hidden[h] * hidden[h]);
            int offset = HiddenWeightOffset + h * FeatureCount;
            gradient[HiddenBiasOffset + h] += delta;
            AccumulateScaled(gradient.AsSpan(offset, FeatureCount), features, delta);
            AccumulateScaled(featureGradient, parameters.AsSpan(offset, FeatureCount), delta);
        }

        var cells = input.AsSpan(ContourGeometryFrame.Size);
        int fineLength = GridSide * GridSide * PlaneCount;
        int fineActivationLength = GridSide * GridSide * ChannelCount;
        int coarseFeatures = SpatialFeatureCount / 2;
        BackpropagateGrid(cells[..fineLength], GridSide, activations[..fineActivationLength], featureGradient[..coarseFeatures], gradient);
        BackpropagateGrid(cells[fineLength..], CoarseSide, activations[fineActivationLength..],
            featureGradient.Slice(coarseFeatures, coarseFeatures), gradient);
        return loss;
    }

    internal static void CalibrateOutputHead(float[] parameters, IEnumerable<(float[] Input, float[] Label)> training,
        CancellationToken cancellationToken)
    {
        var calibration = new ContourHeadCalibration(HiddenCount + 1, OutputCount);
        Span<float> features = stackalloc float[FeatureCount];
        Span<float> hidden = stackalloc float[HiddenCount + 1];
        Span<float> output = stackalloc float[OutputCount];
        Span<float> target = stackalloc float[OutputCount];
        hidden[HiddenCount] = 1;
        foreach (var (input, label) in training)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = ContourGeometryFrame.Read(input);
            if (frame.IsEmpty)
            {
                continue;
            }

            frame.TransformCoefficients(label, target, whiten: true);
            ContourHeadCalibration.AlignToEllipse(target);
            Encode(parameters, input, features, hidden[..HiddenCount], output, Span<float>.Empty);
            // 拟合现有输出的残差，而不是用标签替换椭圆先验；目标换算到输出头参数的单位。
            for (int o = 0; o < OutputCount; o++)
            {
                target[o] = (target[o] - output[o]) / ResidualScale(o);
            }
            calibration.Add(hidden, target);
        }

        var update = calibration.Solve(cancellationToken);
        if (update is null)
        {
            return;
        }

        for (int o = 0; o < OutputCount; o++)
        {
            int harmonic = o < 2 ? 0 : (o - 2) / 4 + 1;
            // 直流与基频保留大部分椭圆先验；较高频率逐步收缩，避免初始轮廓产生过多振荡。
            float step = harmonic <= 1 ? 0.25f : 1f / (1f + (harmonic - 2) * (harmonic - 2) / 16f);
            for (int h = 0; h < HiddenCount; h++)
            {
                parameters[OutputWeightOffset + o * HiddenCount + h] += step * (float)update[o, h];
            }
            parameters[OutputBiasOffset + o] += step * (float)update[o, HiddenCount];
        }
    }

    private static float ResidualScale(int index) => index < 2 ? 0.75f : 1f / MathF.Sqrt((index - 2) / 4 + 1);

    private static void Encode(float[] parameters, float[] input, Span<float> features, Span<float> hidden, Span<float> output,
        Span<float> activations)
    {
        features.Clear();
        int fineLength = GridSide * GridSide * PlaneCount;
        int fineActivationLength = activations.IsEmpty ? 0 : GridSide * GridSide * ChannelCount;
        int coarseFeatures = SpatialFeatureCount / 2;
        var cells = input.AsSpan(ContourGeometryFrame.Size);
        EncodeGrid(parameters, cells[..fineLength], GridSide, features[..coarseFeatures], activations[..fineActivationLength]);
        EncodeGrid(parameters, cells[fineLength..], CoarseSide, features.Slice(coarseFeatures, coarseFeatures), activations[fineActivationLength..]);
        features[SpatialFeatureCount] = 2 * input[6] - 1;
        features[SpatialFeatureCount + 1] = 2 * input[7] - 1;
        for (int h = 0; h < HiddenCount; h++)
        {
            hidden[h] = MathF.Tanh(parameters[HiddenBiasOffset + h] +
                Dot(features, parameters.AsSpan(HiddenWeightOffset + h * FeatureCount, FeatureCount)));
        }

        for (int o = 0; o < OutputCount; o++)
        {
            float residual = parameters[OutputBiasOffset + o] + Dot(hidden, parameters.AsSpan(OutputWeightOffset + o * HiddenCount, HiddenCount));
            // 均匀实心椭圆的标准差为半轴长的一半；高阶形变完全由网络预测。
            output[o] = (o is 2 or 5 ? 2f : 0f) + ResidualScale(o) * residual;
        }
    }

    private static void EncodeGrid(float[] parameters, ReadOnlySpan<float> grid, int side, Span<float> features, Span<float> activations)
    {
        int stride = side / CoarseSide;
        float poolWeight = 1f / (stride * stride);
        Span<float> patch = stackalloc float[KernelSize];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                ReadPatch(grid, side, x, y, patch);
                int pooled = ((y / stride) * CoarseSide + x / stride) * ChannelCount;
                int position = (y * side + x) * ChannelCount;
                for (int c = 0; c < ChannelCount; c++)
                {
                    float value = MathF.Tanh(parameters[KernelBiasOffset + c] + Dot(patch, parameters.AsSpan(c * KernelSize, KernelSize)));
                    features[pooled + c] += poolWeight * value;
                    if (!activations.IsEmpty)
                    {
                        activations[position + c] = value;
                    }
                }
            }
        }
    }

    private static void BackpropagateGrid(ReadOnlySpan<float> grid, int side, ReadOnlySpan<float> activations,
        ReadOnlySpan<float> featureGradient, Span<float> gradient)
    {
        int stride = side / CoarseSide;
        float poolWeight = 1f / (stride * stride);
        Span<float> patch = stackalloc float[KernelSize];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                ReadPatch(grid, side, x, y, patch);
                int pooled = ((y / stride) * CoarseSide + x / stride) * ChannelCount;
                int position = (y * side + x) * ChannelCount;
                for (int c = 0; c < ChannelCount; c++)
                {
                    float value = activations[position + c];
                    float delta = poolWeight * featureGradient[pooled + c] * (1 - value * value);
                    gradient[KernelBiasOffset + c] += delta;
                    AccumulateScaled(gradient.Slice(c * KernelSize, KernelSize), patch, delta);
                }
            }
        }
    }

    private static void ReadPatch(ReadOnlySpan<float> grid, int side, int x, int y, Span<float> patch)
    {
        int offset = 0;
        for (int dy = -1; dy <= 1; dy++)
        {
            int row = Math.Clamp(y + dy, 0, side - 1) * side;
            for (int dx = -1; dx <= 1; dx++, offset += PlaneCount)
            {
                int cell = row + Math.Clamp(x + dx, 0, side - 1);
                grid.Slice(cell * PlaneCount, PlaneCount).CopyTo(patch[offset..]);
            }
        }
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int i = 0;
        float sum = 0;
        if (Vector.IsHardwareAccelerated)
        {
            int width = Vector<float>.Count;
            var accumulator = Vector<float>.Zero;
            for (; i <= a.Length - width; i += width)
            {
                accumulator += new Vector<float>(a.Slice(i, width)) * new Vector<float>(b.Slice(i, width));
            }
            sum = Vector.Sum(accumulator);
        }

        for (; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }
        return sum;
    }

    private static void AccumulateScaled(Span<float> destination, ReadOnlySpan<float> values, float scale)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            int width = Vector<float>.Count;
            var multiplier = new Vector<float>(scale);
            for (; i <= values.Length - width; i += width)
            {
                var target = destination.Slice(i, width);
                (new Vector<float>(target) + multiplier * new Vector<float>(values.Slice(i, width))).CopyTo(target);
            }
        }

        for (; i < values.Length; i++)
        {
            destination[i] += scale * values[i];
        }
    }
}
