using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace FourierTokens;

internal sealed class TokenTrainingState(TokenContourModel model)
{
    private const int Magic = 0x53435446; // FTCS
    private const int Version = 2;
    internal const int MaxEpochs = 100_000;
    private const int MaxCheckpointBytes = 104 * 1024 * 1024;
    private const int ReadChunkSize = 64 * 1024;
    private byte[] _bestModel = [];
    internal TokenContourModel Model { get; } = model;
    internal List<TokenEpochMetrics> History { get; } = [];
    internal int BestEpoch { get; private set; }

    internal void SelectBest(int epoch, byte[] identity, float[] baseline, string[][] exclusions, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        Model.WriteInference(writer, identity, baseline, exclusions, cancellationToken);
        writer.Flush();
        _bestModel = stream.ToArray();
        BestEpoch = epoch;
    }

    internal static TokenTrainingState Load(string path, byte[] identity, int vocabularySize, TokenTrainingOptions options,
        byte[] trainFingerprint, byte[] validationFingerprint, string[][] exclusions, CancellationToken cancellationToken)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        var stream = reader.BaseStream;
        if (stream.Length > MaxCheckpointBytes || reader.ReadInt32() != Magic || reader.ReadInt32() != Version || !Matches(reader, identity)
            || !Matches(reader, trainFingerprint) || !Matches(reader, validationFingerprint))
        {
            throw new InvalidDataException("检查点格式、分词器或训练/验证数据指纹不匹配。");
        }

        if (reader.ReadInt32() != options.Seed || reader.ReadInt32() != options.BatchSize || reader.ReadSingle() != options.LearningRate)
        {
            throw new InvalidDataException("续训必须使用相同的种子、批大小和学习率。");
        }

        var model = TokenContourModel.ReadParameters(reader, trainingState: true);
        CheckDimensions(model, vocabularySize, options);
        var state = new TokenTrainingState(model);
        int epochCount = reader.ReadInt32();
        state.BestEpoch = reader.ReadInt32();
        if (epochCount is <= 0 or > MaxEpochs || state.BestEpoch <= 0 || state.BestEpoch > epochCount
            || stream.Length - stream.Position < (long)epochCount * 3 * sizeof(double) + sizeof(int))
        {
            throw new InvalidDataException("检查点轮次信息无效。");
        }

        int bestEpoch = 1;
        for (int i = 0; i < epochCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var epoch = new TokenEpochMetrics(i + 1, ReadLoss(reader), ReadLoss(reader), ReadLoss(reader));
            if (i > 0 && epoch.ValidationLoss < state.History[bestEpoch - 1].ValidationLoss)
            {
                bestEpoch = i + 1;
            }

            state.History.Add(epoch);
        }

        int bestLength = reader.ReadInt32();
        if (bestEpoch != state.BestEpoch || bestLength is <= 0 or > TokenContourModel.MaxInferenceBytes || stream.Length - stream.Position != bestLength)
        {
            throw new InvalidDataException("检查点最佳模型信息无效。");
        }

        long bestOffset = stream.Position;
        CheckDimensions(TokenContourModel.ReadInference(reader, identity, cancellationToken, exclusions), vocabularySize, options);
        cancellationToken.ThrowIfCancellationRequested();
        stream.Position = bestOffset;
        state._bestModel = new byte[bestLength];
        for (int offset = 0; offset < bestLength; offset += ReadChunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(state._bestModel.AsSpan(offset, Math.Min(ReadChunkSize, bestLength - offset)));
        }
        return state;
    }

    internal void Publish(TokenTrainingResult result, byte[] identity, TokenTrainingOptions options, byte[] trainFingerprint,
        byte[] validationFingerprint, bool saveCheckpoint, CancellationToken cancellationToken)
    {
        string modelTemporary = TemporaryPath(result.ModelPath);
        string metricsTemporary = TemporaryPath(result.MetricsPath);
        string? checkpointTemporary = saveCheckpoint ? TemporaryPath(result.CheckpointPath) : null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = CreateTemporary(modelTemporary))
            {
                stream.Write(_bestModel);
                stream.Flush(flushToDisk: true);
            }

            using (var stream = CreateTemporary(metricsTemporary))
            {
                JsonSerializer.Serialize(stream, new
                {
                    result.CompletedEpochs, result.BestEpoch, result.TrainSamples, result.ValidationSamples,
                    Model.VocabularySize, Options = options, TokenizerFingerprint = Convert.ToHexString(identity),
                    TrainFingerprint = Convert.ToHexString(trainFingerprint), ValidationFingerprint = Convert.ToHexString(validationFingerprint),
                    result.History
                }, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }

            if (checkpointTemporary is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SaveCheckpoint(checkpointTemporary, identity, options, trainFingerprint, validationFingerprint, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            // The checkpoint is authoritative; an interrupted publication can be repaired by resuming it.
            if (checkpointTemporary is not null)
            {
                File.Move(checkpointTemporary, result.CheckpointPath, overwrite: true);
            }

            File.Move(modelTemporary, result.ModelPath, overwrite: true);
            File.Move(metricsTemporary, result.MetricsPath, overwrite: true);
        }
        finally
        {
            File.Delete(modelTemporary);
            File.Delete(metricsTemporary);
            if (checkpointTemporary is not null)
            {
                File.Delete(checkpointTemporary);
            }
        }
    }

    private void SaveCheckpoint(string path, byte[] identity, TokenTrainingOptions options, byte[] trainFingerprint,
        byte[] validationFingerprint, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(identity);
        writer.Write(trainFingerprint);
        writer.Write(validationFingerprint);
        writer.Write(options.Seed);
        writer.Write(options.BatchSize);
        writer.Write(options.LearningRate);
        long parameterOffset = stream.Position;
        Model.WriteParameters(writer, trainingState: true);
        writer.Flush();
        long parameterEnd = stream.Position;
        // The training-state reader checks both backbone weights and optimizer moments for non-finite values.
        stream.Position = parameterOffset;
        using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
        {
            _ = TokenContourModel.ReadParameters(reader, trainingState: true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        stream.Position = parameterEnd;
        writer.Write(History.Count);
        writer.Write(BestEpoch);
        foreach (var epoch in History)
        {
            writer.Write(epoch.TrainLoss);
            writer.Write(epoch.ValidationLoss);
            writer.Write(epoch.BaselineValidationLoss);
        }

        writer.Write(_bestModel.Length);
        writer.Write(_bestModel);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private static FileStream CreateTemporary(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);

    private static string TemporaryPath(string target) => target + $".{Guid.NewGuid():N}.tmp";

    private static bool Matches(BinaryReader reader, byte[] expected) => reader.ReadBytes(expected.Length).AsSpan().SequenceEqual(expected);

    private static double ReadLoss(BinaryReader reader)
    {
        double loss = reader.ReadDouble();
        return double.IsFinite(loss) && loss >= 0 ? loss : throw new InvalidDataException("检查点损失无效。");
    }

    private static void CheckDimensions(TokenContourModel model, int vocabularySize, TokenTrainingOptions options)
    {
        if (model.VocabularySize != vocabularySize || model.HiddenSize != options.HiddenSize
            || model.Layers != options.Layers || model.MaxLength != options.MaxLength)
        {
            throw new InvalidDataException("检查点词表、模型或输入维度不匹配。");
        }
    }
}
