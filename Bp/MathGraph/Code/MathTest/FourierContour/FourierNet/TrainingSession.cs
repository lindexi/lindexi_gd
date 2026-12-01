using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace FourierContour;

/// <summary>固定训练数据，并在多段训练之间保留模型和优化器状态。</summary>
public sealed partial class TrainingSession
{
    private const int MaxFrames = 60;
    private readonly IReadOnlyList<DatasetImage> _training;
    private readonly IReadOnlyList<DatasetImage> _validation;
    private readonly bool _usesIndependentValidation;
    private readonly HashSet<string> _imagePaths;
    private readonly Original _defaultPreview;
    private readonly int _maxInputSide;
    private readonly double _initialTrainingLoss;
    private readonly double _initialLoss;
    private TrainingState _state;
    private int _trainingInProgress;

    private TrainingSession(IReadOnlyList<DatasetImage> training, IReadOnlyList<DatasetImage> validation,
        HashSet<string> imagePaths, Original defaultPreview, int maxInputSide, bool usesIndependentValidation,
        double initialTrainingLoss, double initialLoss, TrainingState state)
    {
        _training = training;
        _validation = validation;
        _usesIndependentValidation = usesIndependentValidation;
        _imagePaths = imagePaths;
        _defaultPreview = defaultPreview;
        _maxInputSide = maxInputSide;
        _initialTrainingLoss = initialTrainingLoss;
        _initialLoss = initialLoss;
        _state = state;
    }

    /// <summary>读取样本、固定数据划分并初始化模型，尚不执行训练轮次。</summary>
    public static TrainingSession Create(string assetsDirectory, TrainingSettings settings,
        CancellationToken cancellationToken = default) => CreateCore(assetsDirectory, settings, cancellationToken);

    /// <summary>已成功保存并提交的累计轮次，不含正在进行的训练段。</summary>
    public int CompletedEpochs => Volatile.Read(ref _state).Epochs;

    /// <summary>从末轮继续训练，保存会话中验证误差最低的模型。不能并行或重入调用。</summary>
    /// <remarks>保存前的失败或取消会丢弃整段状态；回调已收到的帧不会撤回。</remarks>
    public TrainingReport TrainMore(string modelPath, int epochs, int batchSize, float learningRate,
        Action<TrainingFrame>? onFrame = null, string? previewImage = null, Func<float>? readLearningRate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(epochs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ValidateLearningRate(learningRate, nameof(learningRate));
        cancellationToken.ThrowIfCancellationRequested();
        modelPath = ResolveParentPath(Path.GetFullPath(modelPath));
        if (_imagePaths.Contains(modelPath) || _imagePaths.Contains(ResolveImagePath(modelPath)))
        {
            throw new ArgumentException("模型路径不能覆盖输入图片。", nameof(modelPath));
        }

        if (Interlocked.Exchange(ref _trainingInProgress, 1) != 0)
        {
            throw new InvalidOperationException("同一会话不能同时执行多个训练段。");
        }

        try
        {
            return TrainSegment(modelPath, epochs, batchSize, learningRate, onFrame, previewImage,
                readLearningRate, cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _trainingInProgress, 0);
        }
    }

    private static void EnsureDistinctModelPath(string? modelPath, string imagePath)
    {
        if (string.Equals(modelPath, imagePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("模型路径不能覆盖输入图片。", nameof(modelPath));
        }
    }

    private sealed record TrainingState(float[] Parameters, Adam Optimizer, TrainingRandom Random, int[] Indices,
        int Epochs, float[]? BestParameters, double BestLoss, double? BestTrainingLoss);

    // 随机状态可复制，取消训练时可以从已提交的位置继续。
    private sealed class TrainingRandom
    {
        private const int Modulus = int.MaxValue;
        private const int StateLength = 55;
        private readonly int[] _values;
        private int _left;
        private int _right;

        internal TrainingRandom(int seed)
        {
            _values = new int[StateLength];
            _left = StateLength - 1;
            _right = 20;
            int previous = 161803398 - (seed == int.MinValue ? int.MaxValue : Math.Abs(seed));
            _values[^1] = previous;
            int next = 1;
            for (int i = 1; i < StateLength; i++)
            {
                int slot = 21 * i % StateLength - 1;
                _values[slot] = next;
                next = Subtract(previous, next);
                previous = _values[slot];
            }

            for (int pass = 0; pass < 4; pass++)
            {
                for (int i = 0; i < StateLength; i++)
                {
                    _values[i] = Subtract(_values[i], _values[(i + 31) % StateLength]);
                }
            }
        }

        private TrainingRandom(TrainingRandom source)
        {
            _values = (int[])source._values.Clone();
            _left = source._left;
            _right = source._right;
        }

        internal TrainingRandom Fork() => new(this);

        internal int Next(int minimum, int maximum) => (int)(Sample() * (maximum - minimum)) + minimum;

        internal float NextSingle()
        {
            float value;
            do
            {
                value = (float)Sample();
            }
            while (value >= 1f);
            return value;
        }

        internal void Shuffle<T>(Span<T> values)
        {
            for (int i = 0; i < values.Length - 1; i++)
            {
                int j = Next(i, values.Length);
                (values[i], values[j]) = (values[j], values[i]);
            }
        }

        private double Sample()
        {
            _left = (_left + 1) % StateLength;
            _right = (_right + 1) % StateLength;
            int value = unchecked(_values[_left] - _values[_right]);
            if (value == Modulus)
            {
                value--;
            }
            if (value < 0)
            {
                value += Modulus;
            }
            _values[_left] = value;
            return value * (1.0 / Modulus);
        }

        private static int Subtract(int left, int right)
        {
            int difference = unchecked(left - right);
            return difference < 0 ? difference + Modulus : difference;
        }
    }
}
