using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace FourierContour;

/// <summary>原图数量和系数均方误差。InitialLoss 是初始留出误差；最终误差对应保存的模型。</summary>
public sealed record TrainingReport(int TrainingImages, int ValidationImages, double InitialLoss, double TrainingLoss, double ValidationLoss)
{
    /// <summary>训练原图在平均轮廓初始化时的系数均方误差。</summary>
    public double InitialTrainingLoss { get; init; }
}

/// <summary>使用 CPU 小批量反向传播训练傅里叶轮廓回归模型。</summary>
public static class ContourTrainer
{
    private const int BatchSize = 8;
    private const int VariantsPerImage = 12;
    private const int DefaultEpochs = 160;
    private const float ResidualPenalty = 0.02f;

    /// <summary>按原图留出约五分之一用于验证，并保存训练轮次中验证误差最低的模型。</summary>
    public static TrainingReport Train(string assetsDirectory, string modelPath, int epochs = DefaultEpochs, int seed = 42,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(epochs);
        cancellationToken.ThrowIfCancellationRequested();
        modelPath = Path.GetFullPath(modelPath);

        var originals = ReadOriginals(assetsDirectory, modelPath, cancellationToken);
        var random = new Random(seed);
        random.Shuffle(originals.AsSpan());
        int validationCount = Math.Max(1, originals.Length / 5);
        int trainingCount = originals.Length - validationCount;
        var training = new List<Sample>(trainingCount);
        var validation = new List<Sample>(validationCount);
        var augmented = new List<Sample>();
        for (int i = 0; i < originals.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pixels = originals[i];
            var sample = CreateSample(pixels);
            if (i < validationCount)
            {
                validation.Add(sample);
            }
            else
            {
                training.Add(sample);
                augmented.Add(sample);
                AddVariants(pixels, augmented, random, cancellationToken);
            }
        }

        var meanLabel = MeanTrainingLabel(training, cancellationToken);
        var parameters = InitializeParameters(random, meanLabel);
        var current = new ContourModel(parameters);
        double initialTrainingLoss = Evaluate(current, training, cancellationToken);
        double initialLoss = Evaluate(current, validation, cancellationToken);
        double bestLoss = double.PositiveInfinity;
        var bestParameters = new float[ContourModel.ParameterCount];
        var optimizer = new Adam(parameters, meanLabel);
        var indices = Enumerable.Range(0, augmented.Count).ToArray();
        Span<float> hidden = stackalloc float[ContourModel.HiddenCount];
        Span<float> output = stackalloc float[ContourModel.OutputCount];
        Span<float> hiddenGradient = stackalloc float[ContourModel.HiddenCount];
        for (int epoch = 0; epoch < epochs; epoch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            random.Shuffle(indices.AsSpan());
            // 固定退火周期，让同一随机种子下的短训练复现完整训练的前几轮。
            float progress = Math.Min(1f, (float)epoch / (DefaultEpochs - 1));
            float learningRate = 0.0002f + 0.0013f * (0.5f + 0.5f * MathF.Cos(MathF.PI * progress));
            for (int start = 0; start < indices.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(BatchSize, indices.Length - start);
                for (int i = 0; i < count; i++)
                {
                    var sample = augmented[indices[start + i]];
                    current.Forward(sample.Input, hidden, output);
                    Backpropagate(sample, parameters, optimizer.Gradient, hidden, output, hiddenGradient);
                }

                optimizer.Step(learningRate, count);
                start += count;
            }

            double validationLoss = Evaluate(current, validation, cancellationToken);
            if (validationLoss < bestLoss)
            {
                bestLoss = validationLoss;
                parameters.CopyTo(bestParameters, 0);
            }
        }

        var best = new ContourModel(bestParameters);
        double trainingLoss = Evaluate(best, training, cancellationToken);
        best.Save(modelPath, cancellationToken);
        return new TrainingReport(trainingCount, validationCount, initialLoss, trainingLoss, bestLoss)
        {
            InitialTrainingLoss = initialTrainingLoss
        };
    }

    private static float[][] ReadOriginals(string assetsDirectory, string modelPath, CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        foreach (string file in Directory.EnumerateFiles(assetsDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetExtension(file).ToUpperInvariant() is ".PNG" or ".JPG" or ".JPEG" or ".BMP" or ".GIF" or ".TIF" or ".TIFF")
            {
                if (string.Equals(Path.GetFullPath(file), modelPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("模型路径不能覆盖输入图片。", nameof(modelPath));
                }

                paths.Add(file);
            }
        }

        paths.Sort(StringComparer.Ordinal);
        var originals = new List<float[]>(paths.Count);
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pixels = ContourData.ReadImage(path);
            // 按实际输入去重，避免相同图片的副本或不同编码出现在两个集合。
            string fingerprint = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(pixels.AsSpan())));
            if (fingerprints.Add(fingerprint))
            {
                originals.Add(pixels);
            }
        }

        if (originals.Count < 2)
        {
            throw new InvalidDataException("至少需要两张预处理后不同的图片，才能隔离训练集和验证集。");
        }

        return originals.ToArray();
    }

    private static Sample CreateSample(float[] pixels)
    {
        var input = new float[ContourModel.InputCount];
        ContourModel.PrepareInput(pixels, input);
        var label = ContourData.MakeLabel(pixels);
        if (label.Length != ContourModel.OutputCount || label.Any(value => !float.IsFinite(value)))
        {
            throw new InvalidDataException("训练数据包含无效的傅里叶系数。");
        }

        return new Sample(input, label);
    }

    private static void AddVariants(float[] pixels, List<Sample> samples, Random random, CancellationToken cancellationToken)
    {
        const int side = ContourData.Side;
        int left = side, right = 0, top = side, bottom = 0;
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                if (pixels[y * side + x] > 0)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        for (int variant = 0; variant < VariantsPerImage; variant++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 限制平移以保留完整笔画；部分样本只改亮度，保持原图位置。
            int dx = variant % 3 == 0 ? 0 : random.Next(-Math.Min(2, left), Math.Min(2, side - 1 - right) + 1);
            int dy = variant % 3 == 0 ? 0 : random.Next(-Math.Min(2, top), Math.Min(2, side - 1 - bottom) + 1);
            float gain = 0.85f + 0.30f * random.NextSingle();
            var transformed = new float[pixels.Length];
            for (int y = top; y <= bottom; y++)
            {
                for (int x = left; x <= right; x++)
                {
                    transformed[(y + dy) * side + x + dx] = Math.Min(1, gain * pixels[y * side + x]);
                }
            }

            samples.Add(CreateSample(transformed));
        }
    }

    private static float[] MeanTrainingLabel(List<Sample> training, CancellationToken cancellationToken)
    {
        var sums = new double[ContourModel.OutputCount];
        foreach (var sample in training)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int o = 0; o < sums.Length; o++)
            {
                sums[o] += sample.Label[o];
            }
        }

        var mean = new float[sums.Length];
        for (int o = 0; o < mean.Length; o++)
        {
            mean[o] = (float)(sums[o] / training.Count);
        }

        return mean;
    }

    private static float[] InitializeParameters(Random random, float[] meanLabel)
    {
        var parameters = new float[ContourModel.ParameterCount];
        float limit = MathF.Sqrt(6f / (ContourModel.InputCount + ContourModel.HiddenCount));
        for (int i = 0; i < ContourModel.HiddenBiasOffset; i++)
        {
            parameters[i] = limit * (2f * random.NextSingle() - 1f);
        }

        // 输出权重保持为零，初始预测与输入无关，恰好等于训练原图的平均轮廓。
        meanLabel.CopyTo(parameters, ContourModel.OutputBiasOffset);
        return parameters;
    }

    private static void Backpropagate(Sample sample, float[] parameters, float[] gradient, ReadOnlySpan<float> hidden,
        ReadOnlySpan<float> output, Span<float> hiddenGradient)
    {
        hiddenGradient.Clear();
        for (int o = 0; o < output.Length; o++)
        {
            float delta = (2f / ContourModel.OutputCount) * (output[o] - sample.Label[o]);
            int offset = ContourModel.OutputWeightOffset + o * hidden.Length;
            gradient[ContourModel.OutputBiasOffset + o] += delta;
            AccumulateScaled(gradient.AsSpan(offset, hidden.Length), hidden, delta);
            AccumulateScaled(hiddenGradient, parameters.AsSpan(offset, hidden.Length), delta);
        }

        for (int h = 0; h < hidden.Length; h++)
        {
            float delta = hiddenGradient[h] * (1f - hidden[h] * hidden[h]);
            gradient[ContourModel.HiddenBiasOffset + h] += delta;
            AccumulateScaled(gradient.AsSpan(h * sample.Input.Length, sample.Input.Length), sample.Input, delta);
        }
    }

    private static void AccumulateScaled(Span<float> destination, ReadOnlySpan<float> source, float scale)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            int width = Vector<float>.Count;
            var multiplier = new Vector<float>(scale);
            for (; i <= source.Length - width; i += width)
            {
                var target = destination.Slice(i, width);
                (new Vector<float>(target) + new Vector<float>(source.Slice(i, width)) * multiplier).CopyTo(target);
            }
        }

        for (; i < source.Length; i++)
        {
            destination[i] += scale * source[i];
        }
    }

    private static double Evaluate(ContourModel model, List<Sample> samples, CancellationToken cancellationToken)
    {
        Span<float> hidden = stackalloc float[ContourModel.HiddenCount];
        Span<float> output = stackalloc float[ContourModel.OutputCount];
        double squaredError = 0;
        foreach (var sample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            model.Forward(sample.Input, hidden, output);
            for (int o = 0; o < output.Length; o++)
            {
                double error = (double)output[o] - sample.Label[o];
                squaredError += error * error;
            }
        }

        if (!double.IsFinite(squaredError))
        {
            throw new InvalidOperationException("模型训练产生了非有限误差。");
        }

        return squaredError / ((double)samples.Count * ContourModel.OutputCount);
    }

    private sealed record Sample(float[] Input, float[] Label);

    private sealed class Adam(float[] parameters, float[] meanLabel)
    {
        private const float Beta1 = 0.9f;
        private const float Beta2 = 0.999f;
        private const float Epsilon = 1e-8f;
        private readonly float[] _firstMoment = new float[parameters.Length];
        private readonly float[] _secondMoment = new float[parameters.Length];
        private float _beta1Power = 1f;
        private float _beta2Power = 1f;

        internal float[] Gradient { get; } = new float[parameters.Length];

        internal void Step(float learningRate, int batchSize)
        {
            _beta1Power *= Beta1;
            _beta2Power *= Beta2;
            float inverseBias1 = 1f / (1f - _beta1Power);
            float inverseBias2 = 1f / (1f - _beta2Power);
            float inverseBatch = 1f / batchSize;
            for (int i = 0; i < parameters.Length; i++)
            {
                float gradient = Gradient[i] * inverseBatch;
                if (i >= ContourModel.OutputWeightOffset)
                {
                    // 对偏离平均轮廓的输出参数施加 L2 惩罚，不惩罚平均轮廓本身。
                    float baseline = i < ContourModel.OutputBiasOffset ? 0 : meanLabel[i - ContourModel.OutputBiasOffset];
                    gradient += (2f * ResidualPenalty / ContourModel.OutputCount) * (parameters[i] - baseline);
                }

                float first = _firstMoment[i] = Beta1 * _firstMoment[i] + (1f - Beta1) * gradient;
                float second = _secondMoment[i] = Beta2 * _secondMoment[i] + (1f - Beta2) * gradient * gradient;
                parameters[i] -= learningRate * (first * inverseBias1) / (MathF.Sqrt(second * inverseBias2) + Epsilon);
                Gradient[i] = 0;
            }
        }
    }
}
