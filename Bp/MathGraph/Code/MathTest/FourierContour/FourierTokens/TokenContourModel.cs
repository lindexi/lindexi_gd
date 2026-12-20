using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using FourierContour;
using MiniMind.Features;

namespace FourierTokens;

internal sealed class TokenContourModel
{
    internal const int CoefficientCount = 2 + 4 * ContourData.Order;
    internal const int MaxSupportedLength = 1024;
    private const int Magic = 0x4D435446; // FTCM
    private const int Version = 2;
    // Includes the supported backbone, head, baseline and four bounded fingerprint tables.
    internal const int MaxInferenceBytes = 50 * 1024 * 1024;
    private readonly TokenBackbone _backbone;
    private readonly float[] _head;
    private readonly float[] _first;
    private readonly float[] _second;
    private readonly double[] _gradient;
    private int _step;

    private TokenContourModel(TokenBackbone backbone, int maxLength, bool trainingState)
    {
        _backbone = backbone;
        MaxLength = maxLength;
        _head = new float[CoefficientCount * (HiddenSize + 1)];
        _first = trainingState ? new float[_head.Length] : [];
        _second = trainingState ? new float[_head.Length] : [];
        _gradient = trainingState ? new double[_head.Length] : [];
    }

    internal int MaxLength { get; }
    internal int VocabularySize => _backbone.VocabularySize;
    internal int HiddenSize => _backbone.HiddenSize;
    internal int Layers => _backbone.Layers;
    internal float[] Baseline { get; private set; } = new float[CoefficientCount];
    internal TokenSampleExclusions? Exclusions { get; private set; }

    /// <summary>加载独立推理文件，并校验分词器标识。</summary>
    public static TokenContourModel Load(string path, string tokenizerIdentity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] identity = GetIdentity(tokenizerIdentity);
        using var reader = new BinaryReader(File.OpenRead(path));
        return ReadInference(reader, identity, CancellationToken.None);
    }

    /// <summary>按模型的词表及长度限制预测原始尺度的轮廓系数。</summary>
    public float[] Predict(int[] tokenIds)
    {
        ArgumentNullException.ThrowIfNull(tokenIds);
        if (tokenIds.Length == 0 || tokenIds.Length > MaxLength)
        {
            throw new ArgumentOutOfRangeException(nameof(tokenIds));
        }

        return Forward(_backbone.Encode(tokenIds));
    }

    internal static TokenContourModel Create(int vocabularySize, TokenTrainingOptions options, float[] trainingMean)
    {
        var model = new TokenContourModel(new TokenBackbone(vocabularySize, options.HiddenSize, options.Layers, options.Seed),
            options.MaxLength, trainingState: true);
        var random = new Random(unchecked(options.Seed ^ 0x51415639));
        // Small nonzero weights let the first backward pass also update the backbone.
        float scale = 0.001f / MathF.Sqrt(options.HiddenSize);
        int index = 0;
        foreach (float mean in trainingMean)
        {
            for (int j = 0; j < options.HiddenSize; j++)
            {
                model._head[index++] = (2 * random.NextSingle() - 1) * scale;
            }

            model._head[index++] = mean;
        }

        return model;
    }

    internal void BeginBatch()
    {
        _backbone.BeginBatch();
        Array.Clear(_gradient);
    }

    internal void Accumulate(PairSample sample)
    {
        float[] hidden = _backbone.Encode(sample.TokenIds);
        float[] prediction = Forward(hidden);
        Span<float> outputGradient = stackalloc float[CoefficientCount];
        double loss = ContourGeometryLoss.Compute(prediction, sample.Coefficients, outputGradient);
        if (!double.IsFinite(loss))
        {
            throw new InvalidOperationException("轮廓损失不是有限值。");
        }

        Clip(outputGradient);
        var hiddenGradient = new float[HiddenSize];
        int index = 0;
        foreach (float g in outputGradient)
        {
            for (int j = 0; j < hidden.Length; j++, index++)
            {
                _gradient[index] += (double)g * hidden[j];
                hiddenGradient[j] += g * _head[index];
            }

            _gradient[index++] += g;
        }

        Clip(hiddenGradient);
        _backbone.Backpropagate(sample.TokenIds, hiddenGradient);
    }

    internal void ApplyBatch(int sampleCount, float learningRate)
    {
        _step = checked(_step + 1);
        double correction1 = 1 - Math.Pow(0.9, _step);
        double correction2 = 1 - Math.Pow(0.999, _step);
        double normSquared = 0;
        foreach (double gradient in _gradient)
        {
            double mean = gradient / sampleCount;
            normSquared += mean * mean;
        }

        if (!double.IsFinite(normSquared))
        {
            throw new InvalidOperationException("轮廓头梯度不是有限值。");
        }

        double scale = 1 / (sampleCount * Math.Max(1, Math.Sqrt(normSquared)));
        for (int i = 0; i < _head.Length; i++)
        {
            double g = _gradient[i] * scale;
            _first[i] = (float)(0.9 * _first[i] + 0.1 * g);
            _second[i] = (float)(0.999 * _second[i] + 0.001 * g * g);
            _head[i] -= (float)(learningRate * (_first[i] / correction1) / (Math.Sqrt(_second[i] / correction2) + 1e-8));
        }

        // The backbone normalizes its own accumulated gradients by its sample count.
        _backbone.ApplyBatch(learningRate);
    }

    private float[] Forward(float[] hidden)
    {
        var output = new float[CoefficientCount];
        int index = 0;
        for (int i = 0; i < output.Length; i++)
        {
            double value = 0;
            foreach (float activation in hidden)
            {
                value += (double)activation * _head[index++];
            }

            output[i] = (float)(value + _head[index++]);
            if (!float.IsFinite(output[i]))
            {
                throw new InvalidOperationException("轮廓预测不是有限值。");
            }
        }

        return output;
    }

    private static void Clip(Span<float> gradient)
    {
        double normSquared = 0;
        foreach (float g in gradient)
        {
            normSquared += (double)g * g;
        }

        if (!double.IsFinite(normSquared))
        {
            throw new InvalidOperationException("反向传播梯度不是有限值。");
        }

        if (normSquared > 1)
        {
            float scale = (float)(1 / Math.Sqrt(normSquared));
            for (int i = 0; i < gradient.Length; i++)
            {
                gradient[i] *= scale;
            }
        }
    }

    internal static byte[] GetIdentity(string tokenizerIdentity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenizerIdentity);
        return SHA256.HashData(new UTF8Encoding(false, true).GetBytes(tokenizerIdentity));
    }

    internal void WriteInference(BinaryWriter writer, byte[] identity, float[] baseline, string[][] exclusions, CancellationToken cancellationToken)
    {
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(identity);
        WriteParameters(writer, trainingState: false);
        WriteValues(writer, baseline);
        TokenSampleExclusions.Write(writer, exclusions, cancellationToken);
    }

    internal static TokenContourModel ReadInference(BinaryReader reader, byte[] identity, CancellationToken cancellationToken,
        string[][]? expectedExclusions = null)
    {
        if (reader.BaseStream.Length - reader.BaseStream.Position > MaxInferenceBytes || reader.ReadInt32() != Magic || reader.ReadInt32() != Version || !reader.ReadBytes(identity.Length).AsSpan().SequenceEqual(identity))
        {
            throw new InvalidDataException("轮廓模型格式、版本或分词器标识不匹配。");
        }

        var model = ReadParameters(reader, trainingState: false);
        ReadValues(reader, model.Baseline);
        model.Exclusions = TokenSampleExclusions.Read(reader, cancellationToken, expectedExclusions);
        return model;
    }

    internal void WriteParameters(BinaryWriter writer, bool trainingState)
    {
        writer.Write(MaxLength);
        writer.Write(CoefficientCount);
        _backbone.Write(writer, trainingState);
        WriteValues(writer, _head);
        if (trainingState)
        {
            writer.Write(_step);
            WriteValues(writer, _first);
            WriteValues(writer, _second);
        }
    }

    internal static TokenContourModel ReadParameters(BinaryReader reader, bool trainingState)
    {
        int maxLength = reader.ReadInt32();
        if (maxLength is < 1 or > MaxSupportedLength || reader.ReadInt32() != CoefficientCount)
        {
            throw new InvalidDataException("轮廓模型维度无效。");
        }

        var model = new TokenContourModel(TokenBackbone.Read(reader, trainingState), maxLength, trainingState);
        ReadValues(reader, model._head);
        if (trainingState)
        {
            model._step = reader.ReadInt32();
            if (model._step <= 0)
            {
                throw new InvalidDataException("轮廓头 Adam 步数无效。");
            }

            ReadValues(reader, model._first);
            ReadValues(reader, model._second, nonnegative: true);
        }

        return model;
    }

    private static void WriteValues(BinaryWriter writer, float[] values)
    {
        foreach (float value in values)
        {
            if (!float.IsFinite(value))
            {
                throw new InvalidOperationException("轮廓模型参数不是有限值。");
            }

            writer.Write(value);
        }
    }

    private static void ReadValues(BinaryReader reader, float[] values, bool nonnegative = false)
    {
        for (int i = 0; i < values.Length; i++)
        {
            float value = reader.ReadSingle();
            if (!float.IsFinite(value) || (nonnegative && value < 0))
            {
                throw new InvalidDataException("轮廓模型参数无效。");
            }

            values[i] = value;
        }
    }
}
