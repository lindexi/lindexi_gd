using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using FourierContour;

namespace FourierTokens;

internal record TokenTrainingOptions(int Epochs = 24, int HiddenSize = 32, int Layers = 1, int BatchSize = 8,
    int Seed = 42, float LearningRate = 0.001f, int MaxLength = 192);

internal sealed record TokenEpochMetrics(int Epoch, double TrainLoss, double ValidationLoss, double BaselineValidationLoss);

internal sealed record TokenTrainingResult(string ModelPath, string CheckpointPath, string MetricsPath,
    int CompletedEpochs, int BestEpoch, int TrainSamples, int ValidationSamples, IReadOnlyList<TokenEpochMetrics> History);

internal sealed record TokenEvaluationResult(int Samples, double Loss, double BaselineLoss, double BoundaryRms, double BaselineBoundaryRms);

internal static class TokenTraining
{
    /// <summary>用固定且互斥的训练/验证清单训练；Epochs 为目标累计轮数。</summary>
    public static TokenTrainingResult Train(string trainPath, string validationPath, string outputDirectory, string tokenizerIdentity,
        int vocabularySize, TokenTrainingOptions options, bool resume, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trainPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(validationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(vocabularySize, options);
        byte[] identity = TokenContourModel.GetIdentity(tokenizerIdentity);
        cancellationToken.ThrowIfCancellationRequested();
        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        string modelPath = Path.Combine(outputDirectory, "model.bin");
        string checkpointPath = Path.Combine(outputDirectory, "last.checkpoint");
        string metricsPath = Path.Combine(outputDirectory, "metrics.json");

        using var train = TokenTrainingSamples.Snapshot(trainPath, outputDirectory, vocabularySize, options.MaxLength,
            computeMean: true, cancellationToken);
        using var validation = TokenTrainingSamples.Snapshot(validationPath, outputDirectory, vocabularySize, options.MaxLength,
            computeMean: false, cancellationToken, train.Keys);
        string[][] exclusions = train.Keys.Combine(validation.Keys);
        var state = resume
            ? TokenTrainingState.Load(checkpointPath, identity, vocabularySize, options, train.Fingerprint, validation.Fingerprint, exclusions, cancellationToken)
            : new TokenTrainingState(TokenContourModel.Create(vocabularySize, options, train.Mean));
        if (options.Epochs < state.History.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "目标轮数少于检查点已完成轮数。");
        }

        double baselineValidation = state.History.Count == 0
            ? MeanLoss(validation, state.Model, train.Mean, cancellationToken)
            : state.History[0].BaselineValidationLoss;
        bool advanced = false;
        while (state.History.Count < options.Epochs)
        {
            int epoch = state.History.Count + 1;
            foreach (var batch in train.Batches(options.BatchSize, options.Seed, epoch, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                state.Model.BeginBatch();
                foreach (int index in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    state.Model.Accumulate(train.Read(index));
                }

                state.Model.ApplyBatch(batch.Count, options.LearningRate);
            }

            double trainLoss = MeanLoss(train, state.Model, null, cancellationToken);
            double validationLoss = MeanLoss(validation, state.Model, null, cancellationToken);
            if (state.BestEpoch == 0 || validationLoss < state.History[state.BestEpoch - 1].ValidationLoss)
            {
                state.SelectBest(epoch, identity, train.Mean, exclusions, cancellationToken);
            }

            state.History.Add(new TokenEpochMetrics(epoch, trainLoss, validationLoss, baselineValidation));
            state.Publish(GetResult(), identity, options, train.Fingerprint, validation.Fingerprint, saveCheckpoint: true, cancellationToken);
            advanced = true;
        }

        var result = GetResult();
        if (!advanced)
        {
            // A completed checkpoint can restore artifacts if publication was interrupted.
            state.Publish(result, identity, options, train.Fingerprint, validation.Fingerprint, saveCheckpoint: false, cancellationToken);
        }

        return result;

        TokenTrainingResult GetResult() => new(modelPath, checkpointPath, metricsPath, state.History.Count, state.BestEpoch,
            train.Count, validation.Count, state.History.ToArray());
    }

    /// <summary>对未参与训练或选模的分组计算原始坐标下的损失及闭合边界 RMS。</summary>
    public static TokenEvaluationResult Evaluate(string testPath, string modelPath, string tokenizerIdentity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(File.OpenRead(modelPath));
        var model = TokenContourModel.ReadInference(reader, TokenContourModel.GetIdentity(tokenizerIdentity), cancellationToken);
        var exclusions = model.Exclusions ?? throw new InvalidDataException("推理模型缺少排除指纹。");
        var testKeys = new TokenSplitKeys();
        var baselinePoints = ContourData.Decode(model.Baseline, BoundaryPointCount);
        int count = 0;
        double loss = 0, baselineLoss = 0, boundarySquared = 0, baselineBoundarySquared = 0;
        foreach (var sample in PairData.Read(testPath, model.VocabularySize, model.MaxLength))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = TokenSampleKey.From(sample);
            exclusions.RejectOverlap(key);
            testKeys.Add(key);

            float[] prediction = model.Predict(sample.TokenIds);
            loss += Loss(prediction, sample.Coefficients);
            baselineLoss += Loss(model.Baseline, sample.Coefficients);
            var target = ContourData.Decode(sample.Coefficients, BoundaryPointCount);
            boundarySquared += BoundarySquared(ContourData.Decode(prediction, BoundaryPointCount), target);
            baselineBoundarySquared += BoundarySquared(baselinePoints, target);
            count = checked(count + 1);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (count == 0)
        {
            throw new InvalidDataException("测试清单为空。");
        }

        return new TokenEvaluationResult(count, loss / count, baselineLoss / count,
            Math.Sqrt(boundarySquared / count), Math.Sqrt(baselineBoundarySquared / count));
    }

    private static void ValidateOptions(int vocabularySize, TokenTrainingOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(vocabularySize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Epochs);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Epochs, TokenTrainingState.MaxEpochs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.BatchSize);
        if (!float.IsFinite(options.LearningRate) || options.LearningRate is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "学习率必须为有限值，且位于 (0, 1]。");
        }

        if (options.MaxLength is < 1 or > TokenContourModel.MaxSupportedLength)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "序列长度上限超出模型支持范围。");
        }
    }

    private static double MeanLoss(TokenTrainingSamples samples, TokenContourModel model, float[]? constant,
        CancellationToken cancellationToken)
    {
        double sum = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PairSample sample = samples.Read(i);
            sum += Loss(constant ?? model.Predict(sample.TokenIds), sample.Coefficients);
        }

        return sum / samples.Count;
    }

    private static double Loss(float[] prediction, float[] target)
    {
        double value = ContourGeometryLoss.Compute(prediction, target, Span<float>.Empty);
        return double.IsFinite(value) ? value : throw new InvalidOperationException("轮廓损失不是有限值。");
    }

    private const int BoundaryPointCount = 128;

    private static double BoundarySquared((double X, double Y)[] first, (double X, double Y)[] second) =>
        (DirectedSquared(first, second) + DirectedSquared(second, first)) / (2 * BoundaryPointCount);

    // Nearest closed segments make the metric independent of the curve's starting point and direction.
    private static double DirectedSquared((double X, double Y)[] points, (double X, double Y)[] boundary)
    {
        double sum = 0;
        foreach (var point in points)
        {
            double best = double.PositiveInfinity;
            var from = boundary[^1];
            foreach (var to in boundary)
            {
                double dx = to.X - from.X, dy = to.Y - from.Y;
                double x = point.X - from.X, y = point.Y - from.Y;
                double lengthSquared = dx * dx + dy * dy;
                double t = lengthSquared == 0 ? 0 : Math.Clamp((x * dx + y * dy) / lengthSquared, 0, 1);
                x -= dx * t;
                y -= dy * t;
                best = Math.Min(best, x * x + y * y);
                from = to;
            }

            sum += best;
        }

        return sum;
    }
}
