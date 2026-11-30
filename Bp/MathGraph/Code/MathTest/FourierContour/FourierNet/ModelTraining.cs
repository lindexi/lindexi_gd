using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace FourierContour;

/// <summary>去重后的原图数量与白化坐标下的几何损失；最终损失对应保存的模型。</summary>
public sealed record TrainingReport(int TrainingImages, int ValidationImages, double InitialLoss, double TrainingLoss, double ValidationLoss)
{
    /// <summary>训练原图在模型初始化时的损失。InitialLoss 则是同一模型在验证原图上的损失。</summary>
    public double InitialTrainingLoss { get; init; }

    /// <summary>验证图是否来自单独指定的目录，而非从训练目录自动留出。</summary>
    public bool UsesIndependentValidation { get; init; }
}

/// <summary>训练开始前固定的设置；学习率可在训练中覆盖。ValidationDirectory 为 null 时自动留出验证图。</summary>
public sealed record TrainingSettings(int Epochs = 160, int Seed = 42, float LearningRate = 0.0015f, int BatchSize = 8,
    int MaxInputSide = 256, string? ValidationDirectory = null);

/// <summary>当前模型在原图上的误差及指定图片的预测。第 0 轮记录初始化，后续记录该轮最后一次更新的学习率；总轮次是本段结束时的累计目标。</summary>
public sealed record TrainingFrame(int Epoch, int TotalEpochs, double TrainingLoss, double ValidationLoss,
    float LearningRate, float[] PreviewCoefficients, string PreviewImage)
{
    /// <summary>该轮实际执行的优化器更新次数；第 0 帧为零。</summary>
    public int Batches { get; init; }

    /// <summary>该轮包含至少两张不同训练原图（或其增强版本）的批次数。</summary>
    public int MixedBatches { get; init; }

    /// <summary>报告该帧时的独立模型，可用于预测其他图片。</summary>
    public ContourModel? Snapshot { get; init; }
}

/// <summary>使用 CPU 小批量反向传播训练傅里叶轮廓回归模型。</summary>
public static class ContourTrainer
{
    /// <summary>训练并保存验证误差最低的已训练检查点；可在每次参数更新前读取实时学习率，并按轮次报告预览。</summary>
    public static TrainingReport Train(string assetsDirectory, string modelPath, TrainingSettings settings,
        Action<TrainingFrame>? onFrame = null, string? previewImage = null, Func<float>? readLearningRate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        var session = TrainingSession.CreateCore(assetsDirectory, settings, cancellationToken, modelPath);
        return session.TrainMore(modelPath, settings.Epochs, settings.BatchSize, settings.LearningRate,
            onFrame, previewImage, readLearningRate, cancellationToken);
    }
}

public sealed partial class TrainingSession
{
    private const int VariantsPerImage = 12;

    internal static TrainingSession CreateCore(string assetsDirectory, TrainingSettings settings,
        CancellationToken cancellationToken, string? modelPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetsDirectory);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.Epochs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.BatchSize);
        ValidateLearningRate(settings.LearningRate, nameof(settings.LearningRate));
        int maxInputSide = settings.MaxInputSide;
        ArgumentOutOfRangeException.ThrowIfLessThan(maxInputSide, ContourModel.MinNetworkSide, nameof(settings.MaxInputSide));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxInputSide, ContourModel.MaxNetworkSide, nameof(settings.MaxInputSide));
        cancellationToken.ThrowIfCancellationRequested();
        var random = new TrainingRandom(settings.Seed);
        var (training, validation, imagePaths, defaultPreview) = ReadDataset(assetsDirectory, settings.ValidationDirectory,
            modelPath, maxInputSide, random, cancellationToken);

        // 初始化只依赖种子；输出头在第 0 帧后用训练样本校准。
        var parameters = ConvEncoder.Initialize(new Random(settings.Seed), new float[ContourModel.OutputCount]);
        double initialTrainingLoss = Evaluate(parameters, training, maxInputSide, cancellationToken);
        double initialLoss = Evaluate(parameters, validation, maxInputSide, cancellationToken);
        var optimizer = new Adam(parameters);
        var indices = Enumerable.Range(0, training.Count).ToArray();
        var state = new TrainingState(parameters, optimizer, random, indices, 0, null, double.PositiveInfinity, null);
        cancellationToken.ThrowIfCancellationRequested();
        return new TrainingSession(training, validation, imagePaths, defaultPreview,
            maxInputSide, settings.ValidationDirectory is not null, initialTrainingLoss, initialLoss, state);
    }

    private TrainingReport TrainSegment(string modelPath, int epochs, int batchSize, float learningRate,
        Action<TrainingFrame>? onFrame, string? previewImage, Func<float>? readLearningRate,
        CancellationToken cancellationToken)
    {
        var committed = _state;
        int firstEpoch = committed.Epochs;
        int totalEpochs = checked(firstEpoch + epochs);
        var preview = _defaultPreview;
        if (onFrame is not null && previewImage is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(previewImage);
            string previewPath = Path.GetFullPath(previewImage);
            EnsureDistinctModelPath(modelPath, ResolveParentPath(previewPath));
            EnsureDistinctModelPath(ResolveImagePath(modelPath), ResolveImagePath(ResolveParentPath(previewPath)));
            cancellationToken.ThrowIfCancellationRequested();
            preview = new Original(previewPath, ContourData.ReadNetworkImage(previewPath, _maxInputSide));
        }

        // 仅复制会被更新的状态；整段失败时原状态及其最佳检查点仍然可用。
        var parameters = (float[])committed.Parameters.Clone();
        var optimizer = committed.Optimizer.Fork(parameters);
        var random = committed.Random.Fork();
        var indices = (int[])committed.Indices.Clone();
        var current = ContourModel.CreateConvolutional(parameters, _maxInputSide);
        double bestLoss = committed.BestLoss;
        double? bestTrainingLoss = committed.BestTrainingLoss;
        float[]? improvedParameters = null;
        int frameSlots = Math.Min(epochs, MaxFrames - (firstEpoch == 0 ? 1 : 0));
        if (onFrame is not null && firstEpoch == 0)
        {
            ReportFrame(0, _initialTrainingLoss, _initialLoss, GetLearningRate());
        }
        // 在第 0 帧之后只校准本段的参数副本；取消时仍可从未校准的初始状态重试。
        if (firstEpoch == 0)
        {
            ConvEncoder.CalibrateOutputHead(parameters, ReadCalibrationSamples(), cancellationToken);
        }

        // 块内轮流取样；只保留当前块的原图，不预建增强特征。
        const int blockCapacity = 8;
        int blockCount = (indices.Length - 1) / blockCapacity + 1;
        int variants = Math.Clamp(512 / indices.Length, 1, VariantsPerImage);
        var images = new NetworkImage[Math.Min(blockCapacity, indices.Length)];
        var augmentations = new Augmentation[images.Length];
        for (int i = 0; i < augmentations.Length; i++)
        {
            augmentations[i] = new Augmentation();
        }
        Span<int> offsets = stackalloc int[images.Length];
        for (int epoch = firstEpoch; epoch < totalEpochs; epoch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            random.Shuffle(indices.AsSpan());
            float batchLearningRate = learningRate;
            int count = 0, batches = 0, mixedBatches = 0, firstIndex = -1;
            bool mixed = false;
            for (int block = 0, start = 0; block < blockCount; block++)
            {
                // 均分余数，避免数据量为 8k+1 时出现仅含一张原图的尾块。
                int length = indices.Length / blockCount + (block < indices.Length % blockCount ? 1 : 0);
                for (int offset = 0; offset < length; offset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var image = LoadPixels(_training[indices[start + offset]], _maxInputSide);
                    images[offset] = image;
                    augmentations[offset].Reset(image, cancellationToken);
                    offsets[offset] = offset;
                }

                random.Shuffle(offsets[..length]);
                for (int pass = 0; pass <= variants; pass++)
                {
                    foreach (int offset in offsets[..length])
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var augmentation = augmentations[offset];
                        int variant = (pass + offset) % (variants + 1) - 1;
                        if (variant >= 0 && !augmentation.HasForeground)
                        {
                            continue;
                        }

                        int index = indices[start + offset];
                        var original = _training[index];
                        var image = images[offset];
                        var sample = variant < 0 ? GetPrepared(original, image)
                            : augmentation.CreateVariant(image, original.Label, variant, random);
                        ConvEncoder.AccumulateGradient(parameters, sample.Input, sample.Label, optimizer.Gradient);

                        if (count == 0)
                        {
                            firstIndex = index;
                        }
                        mixed |= firstIndex != index;
                        if (++count == batchSize)
                        {
                            Step();
                        }
                    }
                }

                Array.Clear(images, 0, length);
                start += length;
            }

            if (count > 0)
            {
                Step();
            }

            void Step()
            {
                batchLearningRate = GetLearningRate();
                cancellationToken.ThrowIfCancellationRequested();
                optimizer.Step(batchLearningRate, count);
                batches++;
                mixedBatches += mixed ? 1 : 0;
                count = 0;
                mixed = false;
            }

            double validationLoss = Evaluate(parameters, _validation, _maxInputSide, cancellationToken);
            bool improved = validationLoss < bestLoss;
            if (improved)
            {
                bestLoss = validationLoss;
                bestTrainingLoss = null;
                improvedParameters ??= new float[parameters.Length];
                parameters.CopyTo(improvedParameters, 0);
            }

            int segmentEpoch = epoch - firstEpoch;
            // 将帧均匀分配到本段，并确保末轮正好占用最后一帧。
            if (onFrame is not null && (long)(segmentEpoch + 1) * frameSlots / epochs >
                (long)segmentEpoch * frameSlots / epochs)
            {
                double frameTrainingLoss = Evaluate(parameters, _training, _maxInputSide, cancellationToken);
                if (improved)
                {
                    bestTrainingLoss = frameTrainingLoss;
                }

                ReportFrame(epoch + 1, frameTrainingLoss, validationLoss, batchLearningRate, batches, mixedBatches);
            }
        }

        var bestParameters = improvedParameters ?? committed.BestParameters
            ?? throw new InvalidOperationException("训练未产生有效的检查点。");
        var best = ContourModel.CreateConvolutional(bestParameters, _maxInputSide);
        double trainingLoss = bestTrainingLoss ?? Evaluate(bestParameters, _training, _maxInputSide, cancellationToken);
        var report = new TrainingReport(_training.Count, _validation.Count, _initialLoss, trainingLoss, bestLoss)
        {
            InitialTrainingLoss = _initialTrainingLoss,
            UsesIndependentValidation = _usesIndependentValidation
        };
        var next = new TrainingState(parameters, optimizer, random, indices, totalEpochs, bestParameters, bestLoss, trainingLoss);
        // 替换文件后不再检查取消，避免文件已提交而内存状态仍停在上一段。
        best.Save(modelPath, cancellationToken);
        Volatile.Write(ref _state, next);
        return report;

        IEnumerable<(float[] Input, float[] Label)> ReadCalibrationSamples()
        {
            foreach (var original in _training)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sample = original.Prepared ?? GetPrepared(original, LoadPixels(original, _maxInputSide));
                yield return (sample.Input, sample.Label);
            }
        }

        float GetLearningRate()
        {
            if (readLearningRate is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                float rate = readLearningRate();
                ValidateLearningRate(rate, nameof(readLearningRate));
                return rate;
            }

            return learningRate;
        }

        void ReportFrame(int epoch, double trainLoss, double validationLoss, float frameLearningRate, int batches = 0, int mixedBatches = 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onFrame?.Invoke(new TrainingFrame(epoch, totalEpochs, trainLoss, validationLoss, frameLearningRate,
                current.Predict(preview.Image), preview.Path)
            {
                Batches = batches,
                MixedBatches = mixedBatches,
                Snapshot = current.CreateSnapshot()
            });
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static void ValidateLearningRate(float learningRate, string paramName)
    {
        if (!float.IsFinite(learningRate) || learningRate <= 0f)
        {
            throw new ArgumentOutOfRangeException(paramName);
        }
    }

    private static Sample CreateSample(float[] pixels, int width, int height, float[] label) =>
        new(ConvEncoder.Prepare(pixels, width, height), label);

    private static Sample GetPrepared(DatasetImage original, NetworkImage image) => original.Prepared
        ?? CreateSample(image.Pixels, image.Width, image.Height, original.Label);

    private sealed class Augmentation
    {
        private int _left, _right, _top, _bottom;
        private float[] _buffer = [];
        private readonly float[] _label = new float[ContourModel.OutputCount];

        internal bool HasForeground => _right >= _left;

        internal void Reset(NetworkImage image, CancellationToken cancellationToken)
        {
            int width = image.Width, height = image.Height;
            _left = width;
            _right = 0;
            _top = height;
            _bottom = 0;
            for (int y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    if (image.Pixels[y * width + x] > 0)
                    {
                        _left = Math.Min(_left, x);
                        _right = Math.Max(_right, x);
                        _top = Math.Min(_top, y);
                        _bottom = Math.Max(_bottom, y);
                    }
                }
            }
        }

        internal Sample CreateVariant(NetworkImage image, float[] label, int variant, TrainingRandom random)
        {
            int width = image.Width, height = image.Height;
            // 各轴按自身长度限制位移，保留完整笔画；部分样本只改亮度。
            bool translate = variant % 3 != 2;
            int dx = translate ? random.Next(-Math.Min(width / 16, _left), Math.Min(width / 16, width - 1 - _right) + 1) : 0;
            int dy = translate ? random.Next(-Math.Min(height / 16, _top), Math.Min(height / 16, height - 1 - _bottom) + 1) : 0;
            float gain = 0.85f + 0.30f * random.NextSingle();
            if (_buffer.Length != image.Pixels.Length)
            {
                _buffer = new float[image.Pixels.Length];
            }
            else
            {
                Array.Clear(_buffer);
            }

            for (int y = _top; y <= _bottom; y++)
            {
                for (int x = _left; x <= _right; x++)
                {
                    _buffer[(y + dy) * width + x + dx] = Math.Min(1, gain * image.Pixels[y * width + x]);
                }
            }

            if (dx != 0 || dy != 0)
            {
                // 平移只改变归一化坐标的直流分量。
                label.CopyTo(_label, 0);
                _label[0] += (float)dx / width;
                _label[1] += (float)dy / height;
                label = _label;
            }

            return CreateSample(_buffer, width, height, label);
        }
    }

    private static double Evaluate(float[] parameters, IReadOnlyList<DatasetImage> originals,
        int maxInputSide, CancellationToken cancellationToken)
    {
        Span<float> output = stackalloc float[ContourModel.OutputCount];
        Span<float> whitenedTarget = stackalloc float[ContourModel.OutputCount];
        float[]? evaluationInput = null;
        double loss = 0;
        foreach (var original in originals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sample = original.Prepared ?? GetPrepared(original, LoadPixels(original, maxInputSide));
            var frame = ContourGeometryFrame.Read(sample.Input);
            if (frame.IsEmpty)
            {
                ConvEncoder.Forward(parameters, sample.Input, output);
                loss += ContourGeometryLoss.Compute(output, sample.Label, Span<float>.Empty);
                continue;
            }

            // 无平移的换轴坐标系可避免输出往返原图坐标时的舍入误差。
            evaluationInput ??= new float[sample.Input.Length];
            sample.Input.CopyTo(evaluationInput, 0);
            evaluationInput.AsSpan(0, 6).Clear();
            evaluationInput[3] = evaluationInput[4] = 1;
            ConvEncoder.Forward(parameters, evaluationInput, output);
            (output[0], output[1]) = (output[1], output[0]);
            for (int o = 2; o < output.Length; o += 4)
            {
                (output[o], output[o + 2]) = (output[o + 2], output[o]);
                (output[o + 1], output[o + 3]) = (output[o + 3], output[o + 1]);
            }

            frame.TransformCoefficients(sample.Label, whitenedTarget, whiten: true);
            loss += ContourGeometryLoss.Compute(output, whitenedTarget, Span<float>.Empty);
        }

        if (!double.IsFinite(loss))
        {
            throw new InvalidOperationException("模型训练产生了非有限误差。");
        }

        return loss / originals.Count;
    }

    private sealed record Original(string Path, NetworkImage Image);

    private sealed record Sample(float[] Input, float[] Label);

    private sealed class Adam(float[] parameters)
    {
        private const float Beta1 = 0.9f;
        private const float Beta2 = 0.999f;
        private const float Epsilon = 1e-8f;
        private readonly float[] _firstMoment = new float[parameters.Length];
        private readonly float[] _secondMoment = new float[parameters.Length];
        private float _beta1Power = 1f;
        private float _beta2Power = 1f;

        internal float[] Gradient { get; } = new float[parameters.Length];

        internal Adam Fork(float[] nextParameters)
        {
            // 轮次边界已清空梯度，只需保留一二阶矩和偏差校正状态。
            var copy = new Adam(nextParameters)
            {
                _beta1Power = _beta1Power,
                _beta2Power = _beta2Power
            };
            _firstMoment.CopyTo(copy._firstMoment, 0);
            _secondMoment.CopyTo(copy._secondMoment, 0);
            return copy;
        }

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
                float first = _firstMoment[i] = Beta1 * _firstMoment[i] + (1f - Beta1) * gradient;
                float second = _secondMoment[i] = Beta2 * _secondMoment[i] + (1f - Beta2) * gradient * gradient;
                parameters[i] -= learningRate * (first * inverseBias1) / (MathF.Sqrt(second * inverseBias2) + Epsilon);
                Gradient[i] = 0;
            }
        }
    }
}
